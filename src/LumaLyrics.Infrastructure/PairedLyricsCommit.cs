using System.Text.Json;
using System.Text.Json.Serialization;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record PairedOriginalSnapshot(string BindingId, string RawHash, double OffsetMs, bool Manual,
    string Source, bool Plain, bool Instrumental)
{
    public static PairedOriginalSnapshot Capture(LyricsBinding binding) => new(binding.Id,
        TranslationAlignment.Hash(binding.Raw), binding.OffsetMs, binding.Manual, binding.Source, binding.Plain, binding.Instrumental);
}

public sealed record AppleAliasEvidence(long AlbumId, long SongId, Track Published, Track Localized);

// Only stable catalog fields. Download URLs and temporary KRC credentials are not evidence.
public sealed record CommunityOriginal(string Provider, string Id, Track Track, string RawHash, double? CheckedDurationMs)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecordingKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Automatic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppleAliasEvidence? AppleAlias { get; init; }

    public static string CreateAutomaticQq(long songId, string songMid, Track recording, string raw,
        double? checkedDurationMs, AppleAliasEvidence? alias = null) =>
        JsonSerializer.Serialize(new CommunityOriginal("QqMusic", songId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            recording, TranslationAlignment.Hash(raw), checkedDurationMs)
            { Automatic = true, RecordingKey = songMid, AppleAlias = alias });

    internal static bool MatchesQqRecording(Track expected, Track candidate) =>
        CatalogRecordingMatch.MatchesQqEdition(expected, candidate);

    public static string Create(CommunityTranslationSource provider, string id, Track recording, string raw, double? checkedDurationMs = null) =>
        JsonSerializer.Serialize(new CommunityOriginal(provider.ToString(), id, recording, TranslationAlignment.Hash(raw), checkedDurationMs));

    internal bool Matches(LyricsBinding binding, Track target)
    {
        if (binding.Plain || binding.Instrumental || target.DurationMs is not > 0 ||
            Id is not { Length: > 0 and <= 30 } || !Id.All(char.IsAsciiDigit) || !long.TryParse(Id, out long numericId) || numericId <= 0 ||
            !Valid(Track) || RawHash != TranslationAlignment.Hash(binding.Raw) ||
            NetEaseRecording.IsExplicitInstrumental(binding.Raw) || NetEaseRecording.HasOnlyCredits(binding.Raw)) return false;
        if (RecordingKey is not null && (RecordingKey.Length is < 1 or > 40 || !RecordingKey.All(char.IsAsciiLetterOrDigit))) return false;
        if (!binding.Manual && (Provider != "QqMusic" || !Automatic || RecordingKey is null)) return false;
        if (AppleAlias is { } alias)
        {
            if (Provider != "QqMusic" || alias.AlbumId <= 0 || alias.SongId <= 0 ||
                !Valid(alias.Published) || !Valid(alias.Localized)) return false;
            var match = new CatalogRecordingMatch(Provider, numericId, Track, alias.Published, alias.Localized);
            if (!match.Confirms(target, new(numericId, Track, binding.Raw, null, false) { ProviderName = Provider })) return false;
        }
        else if (!binding.Manual)
        {
            if (!MatchesQqRecording(target, Track)) return false;
        }
        else if (Provider == nameof(CommunityTranslationSource.Amll))
        {
            // AMLL has no independent audio duration. The caller also checks local timed anchors.
            if (Track.DurationMs != null || CheckedDurationMs is not > 0 ||
                Math.Abs(target.DurationMs.Value - CheckedDurationMs.Value) > 1000 ||
                !MatchRules.CatalogAlbumMatches(target.Album, Track.Album) ||
                !CatalogRecordingMatch.SameName(target.Title, Track.Title) ||
                !MatchRules.ArtistCreditsCover(target.Artist, Track.Artist, 0) ||
                !MatchRules.SameRecordingVersion(target, Track)) return false;
        }
        else if (Provider is not ("QqMusic" or "Kugou") || !CommunityTranslationLookup.CatalogMatches(target, Track)) return false;
        var doc = new LrcParser().Parse(binding.Raw);
        return doc.IsSynced && doc.Groups.All(g => g.TimeMs + doc.FileOffsetMs >= 0 &&
            g.TimeMs + doc.FileOffsetMs <= target.DurationMs + 1000) &&
            AutomaticLyricsMatcher.Assess(new(0, target, binding.Raw, null, false)).Accepted;

        static bool Valid(Track? t) => t is not null && !string.IsNullOrWhiteSpace(t.Title)
            && !string.IsNullOrWhiteSpace(t.Artist) && !string.IsNullOrWhiteSpace(t.Album);
    }
}

public sealed partial class TranslationRepository
{
    private bool MatchesAttachedMember(Track track, LibraryQueueItem? member)
    {
        if (member == null) return true;
        using var check = Command("""
            SELECT 1 FROM originals.LibraryTracks l JOIN originals.LibraryMembership m
            ON l.Source=m.Source AND l.PersistentId=m.PersistentId
            WHERE l.Active=1 AND l.Source=$s AND l.PersistentId=$p AND l.Fingerprint=$f
            AND l.Title=$t AND l.Artist=$a AND l.Album=$al AND l.Duration IS $d
            """, ("$s", member.Source), ("$p", member.PersistentId), ("$f", track.Fingerprint),
            ("$t", member.Track.Title), ("$a", member.Track.Artist), ("$al", member.Track.Album), ("$d", member.Track.DurationMs));
        return TrackMetadata.FromAppleSession(member.Track) == track && check.ExecuteScalar() != null;
    }

    public bool SaveManualPair(Track track, PairedOriginalSnapshot expected, string? expectedOldTranslationRevision,
        string newRaw, string source, string providerJson, ChineseTranslation translation,
        string? expectedNewTranslationRevision, CancellationToken token,
        LibraryQueueItem? expectedLibrary = null, string? expectedBindingId = null) =>
        (expectedBindingId == null || expectedBindingId == expected.BindingId) &&
        CommitPair(track, expected, expectedOldTranslationRevision, newRaw, source, providerJson, translation,
            expectedNewTranslationRevision, true, expectedLibrary, token);

    internal bool CommitPair(Track input, PairedOriginalSnapshot expected, string? oldRevision,
        string newRaw, string source, string providerJson, ChineseTranslation translation, string? newRevision,
        bool manual, LibraryQueueItem? member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var track = TrackMetadata.FromAppleSession(input);
        if (expected.OffsetMs != 0 || expected.Plain || expected.Instrumental ||
            expected.Source.StartsWith("Apple Music · 本机 TTML", StringComparison.Ordinal) ||
            (!manual && (expected.Manual || OfflineTranslationWorkflow.IsMachine(translation))) ||
            string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(providerJson) ||
            new[] { source, providerJson, translation.SourceUrl, translation.Source, translation.Review }
                .Any(value => value.Contains("accesskey", StringComparison.OrdinalIgnoreCase))) return false;
        Validate(translation);
        var parser = new LrcParser();
        var document = parser.Parse(newRaw);
        bool Valid(LyricsDocument doc) => doc.IsSynced && !doc.Instrumental &&
            translation.SourceHash == TranslationAlignment.Hash(doc.Raw) &&
            translation.Lines.All(line => line.GroupIndex < doc.Groups.Count &&
                TranslationAlignment.IsLyricText(doc.Groups[line.GroupIndex].Text));
        if (!Valid(document) || expected.RawHash == translation.SourceHash) return false;
        using var metadata = JsonDocument.Parse(providerJson);
        if (!metadata.RootElement.TryGetProperty("Provider", out var name) ||
            name.GetString() is not ("QqMusic" or "Kugou" or "Amll" or "NetEase")) return false;
        if (name.GetString() != "NetEase")
        {
            if (!manual) return false;
            providerJson = JsonSerializer.Serialize(metadata.RootElement.Deserialize<CommunityOriginal>());
        }
        else
        {
            var netEase = metadata.RootElement.Deserialize<NetEaseOriginal>();
            if (netEase == null || netEase.Id <= 0) return false;
            providerJson = JsonSerializer.Serialize(netEase);
        }
        var bindingId = Guid.NewGuid().ToString("N");
        var proposed = new LyricsBinding(bindingId, "", newRaw, source, manual, 0, false, false, providerJson);
        if (!LibraryPrefetcher.QualityOf(proposed, track)) return false;

        var path = Path.Combine(Path.GetDirectoryName(db.DataSource)!, "lyrics.db");
        if (!File.Exists(path)) return false;
        Execute("PRAGMA foreign_keys=ON");
        Execute("ATTACH DATABASE $path AS originals", ("$path", path));
        try
        {
            using var tx = db.BeginTransaction(deferred: false);
            token.ThrowIfCancellationRequested();
            string trackId;
            LyricsDocument previous;
            using (var command = Command("""
                SELECT b.TrackId,d.Raw,b.Manual,d.Source,d.Plain,d.Instrumental,COALESCE(o.Offset,0)
                FROM originals.TrackLyricsBindings b JOIN originals.Tracks t ON t.Id=b.TrackId
                JOIN originals.LyricsDocuments d ON d.Id=b.DocumentId
                LEFT JOIN originals.SyncOffsets o ON o.BindingId=b.Id
                WHERE b.Id=$id AND t.Fingerprint=$f AND ($d IS NULL OR t.Duration IS NULL OR abs(t.Duration-$d)<=5000)
                """, ("$id", expected.BindingId), ("$f", track.Fingerprint), ("$d", track.DurationMs)))
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.GetBoolean(2) != expected.Manual || reader.GetString(3) != expected.Source ||
                    reader.GetBoolean(4) != expected.Plain || reader.GetBoolean(5) != expected.Instrumental ||
                    reader.GetDouble(6) != expected.OffsetMs || TranslationAlignment.Hash(reader.GetString(1)) != expected.RawHash) return false;
                trackId = reader.GetString(0);
                previous = parser.Parse(reader.GetString(1));
            }
            if (!MatchesAttachedMember(track, member)) return false;
            var evidence = TranslationWorkflow.CompareBodies(track, previous, document, name.GetString() == "Amll");
            if (!previous.IsSynced || !evidence.EnoughAnchors || !manual && evidence.Truncated) return false;
            var old = FindActive(track, previous);
            var next = FindActive(track, document);
            if (old?.Revision != oldRevision || next?.Revision != newRevision || next?.Record.Manual == true ||
                (!manual && old != null && (old.Record.Manual || !OfflineTranslationWorkflow.IsMachine(old.Record.Translation)))) return false;
            // An invalid or duration-incompatible row must not look like an empty revision.
            using (var check = Command("""
                SELECT COUNT(*) FROM Translations WHERE Fingerprint=$f AND SourceHash IN ($old,$new)
                """, ("$f", track.Fingerprint), ("$old", expected.RawHash), ("$new", translation.SourceHash)))
                if (Convert.ToInt32(check.ExecuteScalar()) != (old == null ? 0 : 1) + (next == null ? 0 : 1)) return false;

            token.ThrowIfCancellationRequested();
            string docId = Guid.NewGuid().ToString("N");
            Execute("""
                INSERT INTO originals.LyricsDocuments(Id,Raw,Source,Hash,FetchedUtc,Instrumental,Plain,ProviderJson)
                VALUES($id,$raw,$s,$h,$utc,0,0,$json);
                UPDATE originals.Tracks SET Duration=COALESCE($d,Duration) WHERE Id=$track;
                DELETE FROM originals.SyncOffsets WHERE BindingId=$old;
                DELETE FROM originals.TrackLyricsBindings WHERE Id=$old;
                INSERT INTO originals.TrackLyricsBindings(Id,TrackId,DocumentId,Manual) VALUES($binding,$track,$id,$manual);
                INSERT INTO originals.SyncOffsets(BindingId,Offset) VALUES($binding,0);
                UPDATE originals.LibraryTracks SET State=$state,LyricsKind='Synced',RetryUtc=NULL,Detail=NULL
                WHERE Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000);
                DELETE FROM originals.LookupFailures WHERE Fingerprint=$f;
                DELETE FROM originals.LookupFailurePolicy WHERE Fingerprint=$f;
                """, ("$id", docId), ("$raw", newRaw), ("$s", source), ("$h", translation.SourceHash.ToUpperInvariant()),
                ("$utc", DateTimeOffset.UtcNow.ToString("O")), ("$json", providerJson), ("$old", expected.BindingId),
                ("$binding", bindingId), ("$track", trackId), ("$manual", manual), ("$state", manual ? "Manual" : "Cached"),
                ("$f", track.Fingerprint), ("$d", track.DurationMs));
            using var read = Command("""
                SELECT d.Raw FROM originals.LyricsDocuments d JOIN originals.TrackLyricsBindings b ON b.DocumentId=d.Id
                WHERE b.Id=$id AND b.TrackId=$track AND b.Manual=$manual
                """, ("$id", bindingId), ("$track", trackId), ("$manual", manual));
            if (read.ExecuteScalar() is not string raw || raw != newRaw || !Valid(parser.Parse(raw))) return false;
            token.ThrowIfCancellationRequested();
            bool saved = manual ? SaveCore(track, translation, true, true) : SaveMissing(track, translation);
            var active = FindActive(track, document);
            if (active == null || manual && (!saved || !active.Record.Manual) ||
                !saved && OfflineTranslationWorkflow.IsMachine(active.Record.Translation)) return false;
            token.ThrowIfCancellationRequested();
            if (manual) RemoveAlbumTranslation(track,translation.SourceHash);
            tx.Commit();
            return true;
        }
        finally { Execute("DETACH DATABASE originals"); }
    }
}
