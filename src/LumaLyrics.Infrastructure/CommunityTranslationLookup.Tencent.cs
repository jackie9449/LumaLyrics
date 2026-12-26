using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

using static LumaLyrics.Infrastructure.CommunityTranslationFailureReason;
namespace LumaLyrics.Infrastructure;

public sealed partial class CommunityTranslationLookup
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly byte[] KrcMask = [64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105];

    private sealed record QqEntry(string Id, string Mid, Track Track, long NumericId);

    private async Task<QqEntry[]> SearchQqAsync(Track query, HashSet<CommunityTranslationFailureReason> failures, CancellationToken token)
    {
        const CommunityTranslationSource source = CommunityTranslationSource.QqMusic;
        string keyword = Uri.EscapeDataString(SearchText(query));
        using var search = await GetAsync(source,
            $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?format=json&p=1&n={MaximumCatalogRows}&w={keyword}",
            token).ConfigureAwait(false);
        RequireStatus(search.RootElement, "code", 0);
        var catalog = Items(Field(Field(Field(search.RootElement, "data"), "song"), "list"));
        var result = new List<QqEntry>();
        foreach (var row in catalog)
        {
            string id = Id(row, "songid"), mid = String(row, "songmid");
            if (!Accept(long.TryParse(id, NumberStyles.None, Invariant, out long numeric) && numeric > 0
                && mid.Length is > 0 and <= 40 && mid.All(char.IsAsciiLetterOrDigit), failures, ParseFailed)) continue;
            string artist = string.Join("、", Items(Field(row, "singer")).Select(credit => String(credit, "name")));
            var track = new Track(String(row, "songname"), artist, String(row, "albumname"), Number(row, "interval") * 1000);
            result.Add(new(id, mid, track, numeric));
        }
        return result.ToArray();
    }

    private async Task<(string Original, string Translation)?> ReadQqLyricsAsync(QqEntry entry,
        HashSet<CommunityTranslationFailureReason> failures, CancellationToken token, bool translate)
    {
        const CommunityTranslationSource source = CommunityTranslationSource.QqMusic;
        if (entry.Track.DurationMs is not > 0) return null;
        var payload = JsonSerializer.Serialize(new
        {
            comm = new { ct = 24, cv = 0 },
            lyric = new
            {
                module = "music.musichallSong.PlayLyricInfo",
                method = "GetPlayLyricInfo",
                param = new { songID = entry.NumericId, interval = (int)(entry.Track.DurationMs!.Value / 1000), qrc = 0, trans = 1, crypt = 0, type = 0 }
            }
        });
        using var lyrics = await GetAsync(source,
            $"https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data={Uri.EscapeDataString(payload)}", token).ConfigureAwait(false);
        RequireStatus(lyrics.RootElement, "code", 0);
        var response = Field(lyrics.RootElement, "lyric");
        var pair = Field(response, "data");
        if (!Accept(Number(response, "code") == 0 && Number(pair, "crypt") == 0, failures, ParseFailed) ||
            !Accept(Id(pair, "songID") == entry.Id, failures, RecordingMismatch)) return null;
        try
        {
            string original = ReadQqLrc(String(pair, "lyric"));
            return (original, translate ? QqBlank().Replace(ReadQqLrc(String(pair, "trans")), "$1") : "");
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            failures.Add(ParseFailed);
            return null;
        }
    }

    private async IAsyncEnumerable<SourcePair> ReadQqAsync(Track target, Track query,
        HashSet<CommunityTranslationFailureReason> failures,
        [EnumeratorCancellation] CancellationToken token)
    {
        var rows = await SearchQqAsync(query, failures, token).ConfigureAwait(false);
        foreach (var entry in rows.Where(r => Accept(CatalogMatches(target, r.Track), failures, RecordingMismatch))
            .DistinctBy(r => r.NumericId).Take(MaximumLyricCandidates))
        {
            if (await ReadQqLyricsAsync(entry, failures, token, true).ConfigureAwait(false) is not { } lyrics) continue;
            if (FromLrc(entry.Track, entry.Id, $"https://y.qq.com/n/ryqq/songDetail/{entry.Mid}",
                lyrics.Original, lyrics.Translation) is { } candidate) yield return candidate;
            else failures.Add(ParseFailed);
        }
    }

    internal Task<CommunityOriginalSearchResult> LookupQqOriginalAsync(Track local, AppleLocalizedRelease? verifiedRelease,
        CancellationToken token) => SearchOriginalsAsync(TrackMetadata.FromAppleSession(local), CommunityTranslationSource.QqMusic,
            true, verifiedRelease, token);

    private async Task FindQqOriginalsAsync(Track local, AppleLocalizedRelease? release, bool automatic,
        List<LyricsCandidate> found, CancellationToken token)
    {
        if (automatic && (string.IsNullOrWhiteSpace(local.Title) || string.IsNullOrWhiteSpace(local.Artist)
            || string.IsNullOrWhiteSpace(local.Album) || local.DurationMs is not > 0 || !double.IsFinite(local.DurationMs.Value))) return;
        var failures = new HashSet<CommunityTranslationFailureReason>();
        if (release?.VerifiedTrackAlias(local) is { } pair)
        {
            await Search(pair.Alias.Track, new(pair.Display.AlbumId, pair.Display.Id, pair.Display.Track, pair.Alias.Track));
            if (found.Count > 0) return;
        }
        await Search(local, null);

        async Task Search(Track expected, AppleAliasEvidence? alias)
        {
            async Task<QqEntry[]> Matches(Track query) =>
                (await SearchQqAsync(query, failures, token)).Where(e => !automatic ||
                    CommunityOriginal.MatchesQqRecording(expected, e.Track)).DistinctBy(e => e.NumericId).ToArray();

            var matches = await Matches(expected);
            if (automatic && matches.Length == 0)
            {
                var simple = expected with { Title = ChineseScript.Convert(expected.Title, "simplified"),
                    Artist = ChineseScript.Convert(expected.Artist, "simplified") };
                if (simple != expected) matches = await Matches(simple);
            }
            if (automatic && matches.Length != 1) return;
            foreach (var entry in matches)
            {
                if (found.Count >= MaximumLyricCandidates) break;
                if (await ReadQqLyricsAsync(entry, failures, token, false) is not { } lyrics) continue;
                var raw = lyrics.Original;
                if (!UsableOriginal(raw)) continue;
                bool synced = new LrcParser().Parse(raw).IsSynced;
                string json = automatic
                    ? CommunityOriginal.CreateAutomaticQq(entry.NumericId, entry.Mid, entry.Track, raw, local.DurationMs, alias)
                    : JsonSerializer.Serialize(new CommunityOriginal("QqMusic", entry.Id, entry.Track,
                        TranslationAlignment.Hash(raw), local.DurationMs) { RecordingKey = entry.Mid });
                var candidate = new LyricsCandidate(entry.NumericId, entry.Track, synced ? raw : null, synced ? null : raw, false, json)
                {
                    ProviderName = "QqMusic",
                    VerifiedQqJson = automatic ? json : null,
                    CatalogMatch = alias is null ? null : new CatalogRecordingMatch("QqMusic", entry.NumericId,
                        entry.Track, alias.Published, alias.Localized)
                };
                if (automatic && synced && !LibraryPrefetcher.QualityOf(
                    new("probe", "probe", raw, candidate.SourceLabel, false, 0, false, false, json), local)) continue;
                found.Add(candidate);
            }
        }
    }

    private static string ReadQqLrc(string text)
    {
        text = text.TrimStart().TrimStart('\uFEFF').TrimStart();
        if (!text.StartsWith('[')) text = StrictUtf8.GetString(Convert.FromBase64String(text)).TrimStart('\uFEFF');
        return WebUtility.HtmlDecode(text);
    }

    [GeneratedRegex(@"(?m)^([ \t]*(?:\[\d+:\d+(?:[.:]\d+)?\])+)[ \t]*//[ \t]*(?=\r?$)")]
    private static partial Regex QqBlank();

    private async IAsyncEnumerable<SourcePair> ReadKugouAsync(Track target, Track query,
        HashSet<CommunityTranslationFailureReason> failures,
        [EnumeratorCancellation] CancellationToken token)
    {
        const CommunityTranslationSource source = CommunityTranslationSource.Kugou;
        string keyword = Uri.EscapeDataString(SearchText(query));
        using var search = await GetAsync(source,
            $"https://mobiles.kugou.com/api/v3/search/song?keyword={keyword}&page=1&pagesize={MaximumCatalogRows}",
            token).ConfigureAwait(false);
        RequireStatus(search.RootElement, "status", 1);
        var catalog = Items(Field(Field(search.RootElement, "data"), "info"));
        var recordings = catalog.Select(row => (Hash: String(row, "hash"),
            Track: new Track(String(row, "songname"), String(row, "singername"), String(row, "album_name"),
                Number(row, "duration") * 1000)))
            .Where(row => Accept(row.Hash.Length == 32 && row.Hash.All(char.IsAsciiHexDigit), failures, ParseFailed) &&
                Accept(CatalogMatches(target, row.Track), failures, RecordingMismatch))
            .DistinctBy(row => row.Hash, StringComparer.OrdinalIgnoreCase).Take(MaximumLyricCandidates);
        foreach (var recording in recordings)
        {
            string song = Uri.EscapeDataString($"{recording.Track.Artist} - {recording.Track.Title}");
            string duration = ((long)recording.Track.DurationMs!.Value).ToString(Invariant);
            using var list = await GetAsync(source,
                $"https://krcs.kugou.com/search?ver=1&man=yes&client=pc&keyword={song}&duration={duration}&hash={recording.Hash}",
                token).ConfigureAwait(false);
            RequireStatus(list.RootElement, "status", 200);
            foreach (var row in Items(Field(list.RootElement, "candidates")).Take(MaximumLyricCandidates))
            {
                string id = Id(row, "id"), key = String(row, "accesskey");
                var time = Number(row, "duration");
                if (!Accept(id.Length is > 0 and <= 30 && id.All(char.IsAsciiDigit) && key.Length is > 0 and <= 300, failures, ParseFailed) ||
                    !Accept(time is > 0 && Math.Abs(time.Value - recording.Track.DurationMs.Value) <= 1200 &&
                    CatalogMatches(target, recording.Track with { DurationMs = time }) &&
                    KugouCreditsMatch(row, recording.Track), failures, RecordingMismatch)) continue;
                JsonDocument details;
                try
                {
                    details = await GetAsync(source,
                        $"https://lyrics.kugou.com/download?ver=1&client=pc&id={id}&accesskey={Uri.EscapeDataString(key)}&fmt=krc&charset=utf8",
                        token).ConfigureAwait(false);
                }
                catch (LyricsProviderException error) when (error.StatusCode == 404) { failures.Add(SourceUnavailable); continue; }
                using (details)
                {
                    var result = details.RootElement;
                    if (!Accept(Number(result, "status") == 200 && String(result, "fmt") == "krc", failures, ParseFailed) ||
                        !Accept(Id(result, "id") == id && KugouCreditsMatch(result, recording.Track), failures, RecordingMismatch)) continue;
                    SourcePair? candidate;
                    try
                    {
                        candidate = ReadKrcPair(recording.Track with { DurationMs = time }, id,
                            $"https://www.kugou.com/song/#hash={recording.Hash}", String(result, "content"), token);
                    }
                    catch (Exception error) when (error is FormatException or DecoderFallbackException or InvalidDataException or JsonException)
                    {
                        candidate = null;
                    }
                    if (candidate is not null) yield return candidate;
                    else failures.Add(ParseFailed);
                }
            }
        }
    }

    private static bool KugouCreditsMatch(JsonElement row, Track recording)
    {
        foreach (string field in new[] { "song", "songname", "songName", "title" })
        {
            var title = String(row, field).Trim();
            if (title.Length > 0 && !CatalogRecordingMatch.SameName(recording.Title, title)) return false;
        }
        foreach (string field in new[] { "singer", "singername", "singerName", "artist" })
        {
            var artist = String(row, field).Trim();
            if (artist.Length > 0 && !MatchRules.ArtistCreditsCover(recording.Artist, artist, 0)) return false;
        }
        return true;
    }

    private static SourcePair? ReadKrcPair(Track track, string id, string url, string content, CancellationToken token)
    {
        var bytes = Convert.FromBase64String(content);
        if (bytes.Length <= 4 || !bytes.AsSpan(0, 4).SequenceEqual("krc1"u8)) return null;
        for (int index = 4; index < bytes.Length; index++) bytes[index] ^= KrcMask[(index - 4) % KrcMask.Length];
        using var payload = new MemoryStream(bytes, 4, bytes.Length - 4, writable: false);
        using var decoded = new ZLibStream(payload, CompressionMode.Decompress);
        using var reader = new StreamReader(decoded, StrictUtf8);
        var buffer = new char[8192];
        var text = new StringBuilder();
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (text.Length + count > MaximumDocumentSize) return null;
            text.Append(buffer, 0, count);
        }

        string[] lines = text.ToString().ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries);
        string? language = lines.FirstOrDefault(line => line.StartsWith("[language:", StringComparison.Ordinal) && line.EndsWith(']'));
        if (language is null) return null;
        using var metadata = JsonDocument.Parse(Convert.FromBase64String(language[10..^1]));
        var tracks = Items(Field(metadata.RootElement, "content")).Where(item => Number(item, "type") == 1).Take(2).ToArray();
        if (tracks.Length != 1) return null;
        var translations = Items(Field(tracks[0], "lyricContent")).ToArray();
        var original = new List<(double TimeMs, string Text)>();
        double offset = 0;
        foreach (string line in lines)
        {
            if (line.StartsWith("[offset:", StringComparison.Ordinal))
            {
                if (!line.EndsWith(']') || !double.TryParse(line[8..^1], NumberStyles.Integer, Invariant, out double value) ||
                    Math.Abs(value) > 3_600_000) return null;
                offset = -value;
            }
            var stamp = KrcLineStamp().Match(line);
            if (!stamp.Success) continue;
            if (original.Count == 2000 || !long.TryParse(stamp.Groups[1].Value, NumberStyles.None, Invariant, out long time) ||
                time > track.DurationMs + 1000) return null;
            string words = WebUtility.HtmlDecode(KrcWordStamp().Replace(line[stamp.Length..], "").Trim());
            original.Add((time, words));
        }
        // The provider's translation array follows physical KRC lines, including credits and blank lines.
        // Pair the rows before filtering, or a single missing credit could shift the entire translation.
        if (original.Count != translations.Length) return null;
        var rows = new List<SourceRow>(original.Count);
        for (int index = 0; index < original.Count; index++)
        {
            if (translations[index].ValueKind != JsonValueKind.Array ||
                translations[index].EnumerateArray().Any(word => word.ValueKind != JsonValueKind.String)) return null;
            string translation = WebUtility.HtmlDecode(string.Concat(translations[index].EnumerateArray().Select(word => word.GetString())).Trim());
            var line = original[index];
            if (line.TimeMs + offset < 0 || line.TimeMs + offset > track.DurationMs + 1000) return null;
            if (line.Text.Length > 4000 || translation.Length > 4000) return null;
            rows.Add(new(line.TimeMs, line.Text, translation));
        }
        return FromRows(track, id, url, rows, offset);
    }

    [GeneratedRegex(@"^\[(\d+),\d+\]", RegexOptions.CultureInvariant)]
    private static partial Regex KrcLineStamp();

    [GeneratedRegex(@"<\d+,\d+,\d+>", RegexOptions.CultureInvariant)]
    private static partial Regex KrcWordStamp();
}
