using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

// A personal label is not a general artist alias. This proof applies to one single
// and one uniquely matching track in the same named series.
public sealed partial record PersonalLabelEvidence(long SingleId, long SingleAlbumId, Track Single,
    long LabelArtistId, string Attribution)
{
    internal static bool Close(Track a, Track b) => a.DurationMs is > 0 && b.DurationMs is > 0
        && Math.Abs(a.DurationMs.Value - b.DurationMs.Value) <= 50;

    internal static bool IsSingle(Track track) => track.Album.EndsWith(" - Single", StringComparison.OrdinalIgnoreCase)
        && CatalogRecordingMatch.SameName(track.Title, AppleReleaseCatalog.AlbumSearchName(track.Album));

    internal static bool CanSearch(Track track) => track.DurationMs is > 0 && double.IsFinite(track.DurationMs.Value)
        && track.Title.Length is > 0 and <= 200 && track.Artist.Length is > 0 and <= 150 && IsSingle(track)
        && (track.Title.IndexOfAny([':', '：']) >= 0 || track.Title.Contains(" - ", StringComparison.Ordinal)
            || track.Title.Contains(" – ", StringComparison.Ordinal) || track.Title.Contains(" — ", StringComparison.Ordinal));

    internal static bool AnchorMatches(Track native, Track single) =>
        CatalogRecordingMatch.SameName(native.Artist, single.Artist)
        && CatalogRecordingMatch.SameName(native.Title, single.Title)
        && CatalogRecordingMatch.SameName(native.Title, single.Album)
        && MatchRules.SameRecordingVersion(native, single) && Close(native, single);

    static (string Prefix, string Subtitle)? Parts(string title)
    {
        var parts = title.Normalize(NormalizationForm.FormKC).Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return null;
        var prefix = MatchRules.Normalize(parts[0]);
        var subtitle = MatchRules.Normalize(parts[1]);
        return prefix.Length >= 2 && subtitle.Length >= 2 ? (prefix, subtitle) : null;
    }

    [GeneratedRegex(@"[0-9IVXLCDM]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Volume();

    internal static bool Related(Track single, Track source)
    {
        if (!Close(single, source) || !MatchRules.SameRecordingVersion(single, source)
            || Parts(single.Title) is not { } series || Parts(source.Title) is not { } song
            || series.Subtitle != song.Subtitle || !MatchRules.Normalize(source.Album).StartsWith(series.Prefix, StringComparison.Ordinal))
            return false;
        var stem = Volume().Replace(song.Prefix, "");
        return stem.Length >= 2 && series.Prefix.Contains(stem, StringComparison.Ordinal);
    }

    // Accept explicit ownership statements only, never a co-mention in a biography.
    [GeneratedRegex(@"\A(?<label>[^。\r\n]{2,80}?)是(?:日本)?(?:女歌手|男歌手|歌手|声优|作曲家|音乐人|、)*(?<owner>[^（）()，。、\s]{2,40})\s*(?:[（(](?<latin>[^（）()。]{1,80})[）)])?的个人(?:厂牌|社团|音乐社团|音乐企划)\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Ownership();

    internal static bool Owns(string statement, Track published, Track native, Track source)
    {
        if (string.IsNullOrWhiteSpace(statement) || statement.Length > 220) return false;
        var match = Ownership().Match(statement);
        return match.Success && CatalogRecordingMatch.SameName(match.Groups["label"].Value, source.Artist)
            && CatalogRecordingMatch.SameName(match.Groups["owner"].Value, native.Artist)
            && (!match.Groups["latin"].Success || CatalogRecordingMatch.SameName(match.Groups["latin"].Value, published.Artist));
    }

    internal bool Confirms(NetEaseReleaseEvidence e) =>
        SingleId > 0 && SingleAlbumId > 0 && LabelArtistId > 0 && SingleId != e.SourceSongId && SingleAlbumId != e.SourceAlbumId
        && Single is { Title: not null, Artist: not null, Album: not null }
        && e.TrackCount == 1 && IsSingle(e.Published) && IsSingle(e.Japanese)
        && Close(e.Published, e.Japanese) && MatchRules.SameRecordingVersion(e.Published, e.Japanese)
        && AnchorMatches(e.Japanese, Single) && Related(Single, e.Source) && Close(e.Published, e.Source)
        && Owns(Attribution, e.Published, e.Japanese, e.Source);
}

public sealed partial record NetEaseReleaseEvidence
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PersonalLabelEvidence? PersonalLabel { get; init; }
}

public sealed partial class NetEaseTranslationProvider
{
    public bool EnablePersonalLabelLookup { get; init; }

    internal async Task<TranslationCandidate?> FindPersonalLabelAsync(Track track, CancellationToken token)
    {
        if (!EnablePersonalLabelLookup || appleCatalog is null || !PersonalLabelEvidence.CanSearch(track)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(24));
        try
        {
            var release = await appleCatalog.FindAsync(track, budget.Token);
            if (release?.Published.Songs is not [var published] || release.Localized.Songs is not [var native]
                || published.Id != native.Id || published.AlbumId != native.AlbumId
                || !PersonalLabelEvidence.Close(track, published.Track) || !PersonalLabelEvidence.IsSingle(native.Track)
                || native.Track.Title.IndexOfAny([':', '：']) < 0) return null;

            var catalog = (await SearchSongsAsync(native.Track.Title + " " + native.Track.Artist, budget.Token))
                .DistinctBy(s => s.Candidate.Id).ToArray();
            if (catalog.Where(s => PersonalLabelEvidence.AnchorMatches(native.Track, s.Candidate.Track)).Take(2).ToArray()
                is not [var anchor] || anchor.AlbumId is not > 0) return null;
            var directProof = new NetEaseReleaseEvidence(native.AlbumId, native.Id, anchor.AlbumId.Value,
                anchor.Candidate.Id, 1, published.Track, native.Track, anchor.Candidate.Track);
            var direct = await FetchLyricsAsync(anchor with { ReleaseEvidence = directProof }, budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            if (direct is not null && !NetEaseRecording.HasOnlyCredits(direct.Original))
                return Usable(direct) ? direct : null;
            if (direct?.Instrumental == true) return null;

            var matches = catalog.Where(s => s.Candidate.Id != anchor.Candidate.Id
                && PersonalLabelEvidence.Related(anchor.Candidate.Track, s.Candidate.Track)).Take(2).ToArray();
            if (matches is not [var song] || song.AlbumId is not > 0 || song.Credits is not [{ Id: > 0 } artist]
                || !PersonalLabelEvidence.Close(track, song.Candidate.Track)) return null;

            using var intro = await GetAsync($"api/artist/introduction?id={artist.Id}", budget.Token);
            var statement = Text(intro.RootElement, "briefDesc").Split('。', 2)[0].Trim();
            var evidence = new NetEaseReleaseEvidence(native.AlbumId, native.Id, song.AlbumId.Value, song.Candidate.Id,
                1, published.Track, native.Track, song.Candidate.Track)
            {
                PersonalLabel = new(anchor.Candidate.Id, anchor.AlbumId.Value, anchor.Candidate.Track, artist.Id, statement)
            };
            if (evidence.Confirm(song.Candidate, song.AlbumId)?.Confirms(track, song.Candidate) != true) return null;
            var result = await FetchLyricsAsync(song with { ReleaseEvidence = evidence }, budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            return Usable(result) ? result : null;

            bool Usable(TranslationCandidate? candidate) => candidate is { Instrumental: false, Uncollected: false }
                && new LrcParser().Parse(candidate.Original).Groups.Count(g => TranslationAlignment.IsLyricText(g.Text)) >= 3
                && AutomaticLyricsMatcher.Select(track, [candidate.OriginalCandidate]) is not null;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is OperationCanceledException
            or LyricsProviderException or HttpRequestException or IOException or JsonException or InvalidDataException)
        {
            throw new LyricsProviderException("关联发行信息暂不可用。");
        }
    }
}
