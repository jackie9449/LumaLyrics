using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal sealed record AlbumWrite(Track Track, AlbumOriginalExpectation Expected, AlbumLyricSource Source,
    AlbumSourceApplyMode Mode, AlbumApplyOrigin Origin, LyricsCandidate? Original, ChineseTranslation? Translation,
    string? TargetRevision, AlbumCommitGuard? Guard = null, AlbumCatalogResult? Catalog = null, string? SourceLabel = null);

public sealed partial class TranslationRepository
{
    public AlbumOriginalExpectation CaptureAlbumExpectation(LyricsRepository lyrics, Track track) =>
        Expectation(track, lyrics.AlbumSnapshot(track));

    AlbumOriginalExpectation Expectation(Track track, AlbumBindingSnapshot snapshot)
    {
        var doc = snapshot.Binding is { Plain:false, Instrumental:false } b ? new LrcParser().Parse(b.Raw) : null;
        var active = doc == null ? null : FindActive(track,doc);
        return new(snapshot.Binding, active?.Revision, snapshot.Ambiguous, snapshot.Origin is "Seed" or "Batch",
            active?.Record.Manual == true && !IsAlbumAppliedTranslation(track,doc!,active.Revision));
    }

    internal bool GuardValid(AlbumCommitGuard guard, Track track, string? hash)
    {
        var p = guard.Preference;
        var live = GetAllPreferences().SingleOrDefault(x => x.AlbumKey == p.AlbumKey);
        if (live?.PreferenceId != p.PreferenceId || guard.IsCurrent?.Invoke() == false) return false;
        if (guard.Mode != AlbumSourceApplyMode.TranslationOnly &&
            (live.LyricsGeneration != p.LyricsGeneration || HasAttempt(p,track,null))) return false;
        return guard.Mode == AlbumSourceApplyMode.LyricsOnly || live.TranslationGeneration == p.TranslationGeneration &&
            (hash == null || !HasAttempt(p,track,hash));
    }

    internal static bool Reliable(Track t, LyricsBinding? b) => b is { Plain:false, Instrumental:false } &&
        new LrcParser().Parse(b.Raw).IsSynced && (b.Manual || LibraryPrefetcher.QualityOf(b,t));

    // Translation-only requests may acquire a reference, but never take manual ownership of it.
    internal bool FillAlbumReference(Track t, AlbumOriginalExpectation expected, AlbumCommitGuard guard,
        LyricsCandidate original, CancellationToken token)
    {
        if (expected.Ambiguous || guard.Mode != AlbumSourceApplyMode.TranslationOnly ||
            expected.Binding is {} existing && (!existing.StaticFallback || existing.OffsetMs != 0 ||
                existing.Source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal)) ||
            original.Instrumental || !new LrcParser().Parse(original.Content).IsSynced ||
            !LibraryPrefetcher.QualityOf(new("","",original.Content,original.SourceLabel,false,0,false,false,original.RawJson),t))
            return false;
        Execute("ATTACH DATABASE $path AS originals", ("$path",Path.Combine(Path.GetDirectoryName(db.DataSource)!,"lyrics.db")));
        try
        {
            using var tx = db.BeginTransaction(deferred:false);
            var snap = LyricsSchemaLookup.FindBindingSnapshot(db,"originals.",t);
            if (Expectation(t,snap) != expected || !GuardValid(guard,t,null)) return false;
            var trackId = snap.TrackId ?? Guid.NewGuid().ToString("N");
            var id = Guid.NewGuid().ToString("N");
            var docId = Guid.NewGuid().ToString("N");
            Execute("""
                INSERT INTO originals.Tracks VALUES($id,$f,$t,$a,$al,$d)
                ON CONFLICT(Id) DO UPDATE SET Duration=COALESCE(excluded.Duration,Duration);
                INSERT INTO originals.LyricsDocuments(Id,Raw,Source,Hash,FetchedUtc,Instrumental,Plain,ProviderJson)
                VALUES($doc,$raw,$source,$hash,$utc,0,0,$json);
                DELETE FROM originals.TrackLyricsBindings WHERE TrackId=$id;
                INSERT INTO originals.TrackLyricsBindings VALUES($binding,$id,$doc,0);
                UPDATE originals.LibraryTracks SET State='Cached',LyricsKind='Synced',RetryUtc=NULL,Detail=NULL
                WHERE Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR abs(Duration-$d)<=5000);
                DELETE FROM originals.LookupFailures WHERE Fingerprint=$f;
                DELETE FROM originals.LookupFailurePolicy WHERE Fingerprint=$f
                """, ("$id",trackId),("$f",t.Fingerprint),("$t",t.Title),("$a",t.Artist),("$al",t.Album),
                ("$d",t.DurationMs),("$binding",id),("$doc",docId),("$raw",original.Content),("$source",original.SourceLabel),
                ("$hash",TranslationAlignment.Hash(original.Content).ToUpperInvariant()),("$utc",DateTimeOffset.UtcNow.ToString("O")),
                ("$json",original.RawJson));
            if (guard.IsCurrent?.Invoke() == false) return false;
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return true;
        }
        finally { Execute("DETACH DATABASE originals"); }
    }

    internal AlbumSourceTrackResult CommitAlbumOriginalOnly(AlbumWrite write, CancellationToken token) =>
        CommitAlbum(write, false, false, token);
    internal AlbumSourceTrackResult CommitAlbumSameOriginal(AlbumWrite write, bool lockOriginal,
        CommunitySameOriginalSource? sameSourceMeta, CancellationToken token)
    {
        if (lockOriginal && sameSourceMeta != null)
            write = write with { Original = new LyricsCandidate(0,sameSourceMeta.Track,sameSourceMeta.OriginalRaw,
                null,false,sameSourceMeta.OriginalProviderJson) { ProviderName = sameSourceMeta.Source.ToString() } };
        return CommitAlbum(write, true, lockOriginal, token, sameSourceMeta?.OriginalSourceLabel);
    }
    internal AlbumSourceTrackResult CommitAlbumDifferentOriginalPair(AlbumWrite write, CancellationToken token) =>
        CommitAlbum(write, false, true, token);
    internal AlbumSourceTrackResult CommitAlbumNewPair(AlbumWrite write, CancellationToken token) =>
        CommitAlbum(write, false, true, token);

    bool CompatibleRow(Track t, string hash, ActiveTranslationRevision? active)
    {
        using var q = Command("SELECT COUNT(*) FROM Translations WHERE Fingerprint=$f AND SourceHash=$h",
            ("$f",t.Fingerprint),("$h",hash));
        return Convert.ToInt32(q.ExecuteScalar()) == (active == null ? 0 : 1);
    }

    // Resolve ownership, revisions and recording identity again under the write lock.
    AlbumSourceTrackResult CommitAlbum(AlbumWrite w, bool same, bool pair, CancellationToken token, string? label = null)
    {
        var t = TrackMetadata.FromAppleSession(w.Track);
        var denied = new AlbumSourceTrackResult(AlbumSourceLookupStatus.Mismatch, Protected:true);
        var rejected = new AlbumSourceTrackResult(AlbumSourceLookupStatus.QualityRejected);
        var seed = w.Origin == AlbumApplyOrigin.Seed;
        var change = !same || pair;
        var candidate = w.Original;
        var text = w.Translation;
        if (w.Expected.Ambiguous || change && candidate == null || !seed && w.Guard == null ||
            (same || pair) != (text != null) || change && candidate!.Instrumental) return denied;
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(Path.GetDirectoryName(db.DataSource)!, "lyrics.db");
        if (!File.Exists(path)) return denied;
        Execute("ATTACH DATABASE $path AS originals", ("$path",path));
        try
        {
            using var tx = db.BeginTransaction(deferred:false);
            var snap = LyricsSchemaLookup.FindBindingSnapshot(db,"originals.",t);
            var current = Expectation(t,snap);
            if (current != w.Expected) return denied;
            var old = current.Binding;
            var previous = old is { Plain:false,Instrumental:false } ? new LrcParser().Parse(old.Raw) : null;
            var oldHash = previous == null ? null : TranslationAlignment.Hash(previous.Raw);
            if (previous?.IsSynced == true && !CompatibleRow(t,oldHash!,FindActive(t,previous))) return denied;
            if (change && (old?.Source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal) == true ||
                old is { OffsetMs: not 0 } || !seed && (old?.Manual == true && !current.Applied || current.IndividualTranslation)))
                return denied;
            if (same && (!Reliable(t,old) || change && candidate!.Content != old!.Raw)) return denied;
            var raw = change ? candidate!.Content : old!.Raw;
            var hash = TranslationAlignment.Hash(raw);
            var doc = new LrcParser().Parse(raw);
            var plain = change && string.IsNullOrWhiteSpace(candidate!.SyncedLyrics);
            var json = candidate?.RawJson;
            var source = label ?? w.SourceLabel ?? candidate?.SourceLabel ?? old!.Source;
            if (w.Guard is {} guard)
            {
                if (guard.Mode != w.Mode || !GuardValid(guard,t,oldHash) || text != null && HasAttempt(guard.Preference,t,hash) ||
                    change && guard.Preference.LyricsSource != w.Source ||
                    text != null && guard.Preference.TranslationSource != w.Source) return denied;
            }
            if (change)
            {
                if (w.Source == AlbumLyricSource.Lrclib && candidate!.ProviderName != "LRCLIB") return rejected;
                if (string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(json) ||
                    json.Contains("accesskey",StringComparison.OrdinalIgnoreCase) ||
                    source.Contains("accesskey",StringComparison.OrdinalIgnoreCase)) return rejected;
                if (w.Source != AlbumLyricSource.Lrclib)
                {
                    using var metadata = JsonDocument.Parse(json);
                    if (!metadata.RootElement.TryGetProperty("Provider",out var provider) ||
                        provider.GetString() != w.Source.ToString()) return rejected;
                    json = w.Source == AlbumLyricSource.NetEase
                        ? JsonSerializer.Serialize(metadata.RootElement.Deserialize<NetEaseOriginal>())
                        : JsonSerializer.Serialize(metadata.RootElement.Deserialize<CommunityOriginal>());
                }
                if ((!seed || text != null) && (plain || !doc.IsSynced ||
                    !LibraryPrefetcher.QualityOf(new("", "", raw, source, true, 0, false, false, json),t))) return rejected;
                if (oldHash != hash && Reliable(t,old) && (!seed || text != null))
                {
                    var evidence = TranslationWorkflow.CompareBodies(t,previous!,doc,timed:w.Source == AlbumLyricSource.Amll);
                    if (!evidence.EnoughAnchors || !seed && evidence.Truncated) return rejected;
                }
            }
            if (text != null)
            {
                Validate(text);
                if (text.SourceHash != hash || !doc.IsSynced ||
                    text.Lines.Any(line => line.GroupIndex >= doc.Groups.Count ||
                        !TranslationAlignment.IsLyricText(doc.Groups[line.GroupIndex].Text)) ||
                    new[]{text.Source,text.SourceUrl,text.Review}.Any(s => s.Contains("accesskey",StringComparison.OrdinalIgnoreCase))) return rejected;
                var active = FindActive(t,doc);
                if (active?.Revision != w.TargetRevision || !CompatibleRow(t,hash,active) ||
                    active?.Record.Manual == true && (!seed || change) &&
                    !IsAlbumAppliedTranslation(t,doc,active.Revision)) return denied;
            }
            var pref = seed ? UpsertCore(t,w.Catalog,w.Source,w.Source,w.Mode != AlbumSourceApplyMode.TranslationOnly,
                w.Mode != AlbumSourceApplyMode.LyricsOnly) : w.Guard!.Preference;
            var now = DateTimeOffset.UtcNow.ToString("O");
            var bindingId = old?.Id;
            if (change)
            {
                var trackId = snap.TrackId ?? Guid.NewGuid().ToString("N");
                var docId = Guid.NewGuid().ToString("N");
                Execute("""
                    INSERT INTO originals.Tracks VALUES($id,$f,$t,$a,$al,$d)
                    ON CONFLICT(Id) DO UPDATE SET Duration=COALESCE(excluded.Duration,Duration);
                    INSERT INTO originals.LyricsDocuments(Id,Raw,Source,Hash,FetchedUtc,Instrumental,Plain,ProviderJson)
                    VALUES($doc,$raw,$source,$hash,$utc,0,$plain,$json)
                    """, ("$id",trackId),("$f",t.Fingerprint),("$t",t.Title),("$a",t.Artist),("$al",t.Album),
                    ("$d",t.DurationMs),("$doc",docId),("$raw",raw),("$source",source),("$hash",hash.ToUpperInvariant()),
                    ("$utc",now),("$plain",plain),("$json",json));
                if (same)
                    Execute("UPDATE originals.TrackLyricsBindings SET DocumentId=$doc,Manual=1 WHERE Id=$id",
                        ("$doc",docId),("$id",bindingId));
                else
                {
                    bindingId = Guid.NewGuid().ToString("N");
                    Execute("""
                        DELETE FROM originals.TrackLyricsBindings WHERE TrackId=$track;
                        INSERT INTO originals.TrackLyricsBindings VALUES($id,$track,$doc,1);
                        INSERT INTO originals.SyncOffsets VALUES($id,0)
                        """, ("$track",trackId),("$id",bindingId),("$doc",docId));
                }
                Execute("""
                    INSERT OR REPLACE INTO originals.AlbumAppliedBindings VALUES($id,$k,$s,$h,$o,$utc);
                    UPDATE originals.LibraryTracks SET State='Manual',LyricsKind=$kind,RetryUtc=NULL,Detail=NULL
                    WHERE Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR abs(Duration-$d)<=5000);
                    DELETE FROM originals.LookupFailures WHERE Fingerprint=$f;
                    DELETE FROM originals.LookupFailurePolicy WHERE Fingerprint=$f
                    """, ("$id",bindingId),("$k",pref.AlbumKey),("$s",w.Source.ToString()),("$h",hash),
                    ("$o",w.Origin.ToString()),("$utc",now),("$kind",plain ? "" : "Synced"),("$f",t.Fingerprint),("$d",t.DurationMs));
                var stored = LyricsSchemaLookup.FindBindingSnapshot(db,"originals.",t);
                if (stored.Binding?.Id != bindingId || stored.Binding?.Raw != raw || stored.Origin != w.Origin.ToString()) return denied;
                MarkAttempt(pref,t,null);
                if (!seed && text == null && w.Mode == AlbumSourceApplyMode.LyricsAndTranslation)
                    MarkAttempt(pref,t,hash);
            }
            string? revision = null;
            if (text != null)
            {
                SaveCore(t,text,true,true);
                using (var q = Command("SELECT Content,Manual,Revision FROM Translations WHERE Fingerprint=$f AND SourceHash=$h",
                    ("$f",t.Fingerprint),("$h",hash)))
                using (var r = q.ExecuteReader())
                {
                    if (!r.Read() || !r.GetBoolean(1) || r.GetString(0) != JsonSerializer.Serialize(text)) return denied;
                    revision = r.GetString(2);
                }
                if (FindActive(t,doc)?.Revision != revision) return denied;
                Execute("INSERT OR REPLACE INTO AlbumAppliedTranslations VALUES($f,$h,$r,$k,$s,$u)",
                    ("$f",t.Fingerprint),("$h",hash),("$r",revision),("$k",pref.AlbumKey),("$s",w.Source.ToString()),("$u",now));
                MarkAttempt(pref,t,hash);
            }
            if (w.Guard?.IsCurrent?.Invoke() == false) return denied;
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return new(AlbumSourceLookupStatus.Found,true,false,bindingId,hash,revision,pref,change);
        }
        finally { Execute("DETACH DATABASE originals"); }
    }
}
