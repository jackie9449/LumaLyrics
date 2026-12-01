using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseAudioFile(long SongId, string Md5, int Bitrate, long Size, int DurationMs)
{
    internal bool IsComplete(Track track) => SongId > 0 && Md5 is { Length: 32 } && Md5.All(Uri.IsHexDigit)
        && Md5.Any(c => c != '0') && Bitrate > 0 && Size > 0
        && CatalogRecordingMatch.PlausibleDuration(DurationMs, track.DurationMs);

    internal bool SameFile(NetEaseAudioFile other) => SongId != other.SongId
        && string.Equals(Md5, other.Md5, StringComparison.OrdinalIgnoreCase)
        && Bitrate == other.Bitrate && Size == other.Size && DurationMs == other.DurationMs;
}

public sealed partial record NetEaseSameAudioEvidence(long SourceAlbumId, Track Source, NetEaseReleaseEvidence Reference,
    NetEaseAudioFile ReferenceFile, NetEaseAudioFile SourceFile)
{
    [GeneratedRegex(@"(?:\s*\(\s*(?<artist>[^()]+?)\s+self[\s-]+cover\s+ver(?:sion)?\.?\s*\)|\s+(?<artist>[^\s()]+?)\s*self[\s-]+cover\s+ver(?:sion)?\.?)\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelfCoverSuffix();

    internal static string TitleForIdenticalFileLookup(Track track)
    {
        if (string.IsNullOrWhiteSpace(track.Title)) return track.Title ?? "";
        string title = track.Title.Normalize(NormalizationForm.FormKC);
        var label = SelfCoverSuffix().Match(title);
        return label.Success && label.Index > 0 && CatalogRecordingMatch.SameName(track.Artist, label.Groups["artist"].Value)
            ? title[..label.Index].TrimEnd() : track.Title;
    }

    internal static bool SameRecordingLabels(Track reference, Track source)
        => (CatalogRecordingMatch.SameName(reference.Title, source.Title)
            || CatalogRecordingMatch.SameName(TitleForIdenticalFileLookup(reference), source.Title))
            && MatchRules.ArtistCreditsCover(reference.Artist, source.Artist, 0)
            && MatchRules.SameRecordingVersion(reference, source)
            && CatalogRecordingMatch.PlausibleDuration(reference.DurationMs, source.DurationMs);

    internal CatalogRecordingMatch? Confirm(LyricsCandidate candidate, long? albumId)
    {
        if (SourceAlbumId <= 0 || SourceAlbumId != albumId || candidate.Track != Source
            || Reference is not { Source: { } referenceTrack } || ReferenceFile is null || SourceFile is null
            || ReferenceFile.SongId != Reference.SourceSongId || SourceFile.SongId != candidate.Id
            || !ReferenceFile.IsComplete(referenceTrack) || !SourceFile.IsComplete(Source)
            || !ReferenceFile.SameFile(SourceFile))
            return null;

        var reference = new LyricsCandidate(Reference.SourceSongId, referenceTrack, null, null, false)
            { ProviderName = candidate.ProviderName };
        if (Reference.Confirm(reference, Reference.SourceAlbumId) is not { } match
            || !SameRecordingLabels(referenceTrack, Source)) return null;
        return new(candidate.ProviderName, candidate.Id, Source, match.PublishedTrack, match.LocalizedTrack);
    }
}

public sealed partial class NetEaseTranslationProvider
{
    // The URL response describes the file. Compare its metadata without requesting the media.
    async Task<TranslationCandidate?> FindIdenticalAudioLyricsAsync(Track track, NetEaseReleaseEvidence reference,
        CancellationToken token)
    {
        var original = reference.Source;
        string search = NetEaseSameAudioEvidence.TitleForIdenticalFileLookup(original) + " " + ManualLyricsSearch.CleanArtist(original.Artist);
        var candidates = (await SearchSongsAsync(search, token))
            .Where(song => song.AlbumId is > 0 && song.Candidate.Id != reference.SourceSongId
                && NetEaseSameAudioEvidence.SameRecordingLabels(original, song.Candidate.Track))
            .DistinctBy(song => song.Candidate.Id).Take(3).ToArray();
        if (candidates.Length == 0) return null;

        var ids = candidates.Select(song => song.Candidate.Id).Prepend(reference.SourceSongId).ToArray();
        using var response = await GetAsync($"api/song/enhance/player/url?ids={Uri.EscapeDataString(JsonSerializer.Serialize(ids))}&br=320000", token);
        if (!response.RootElement.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
        var files = rows.EnumerateArray().Select(ReadAudioFile).OfType<NetEaseAudioFile>()
            .GroupBy(file => file.SongId).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
        if (!files.TryGetValue(reference.SourceSongId, out var referenceFile)) return null;

        foreach (var song in candidates)
        {
            token.ThrowIfCancellationRequested();
            var source = song.Candidate;
            if (!files.TryGetValue(source.Id, out var file)) continue;
            var evidence = new NetEaseSameAudioEvidence(song.AlbumId!.Value, source.Track, reference, referenceFile, file);
            if (evidence.Confirm(source, song.AlbumId)?.Confirms(track, source) != true) continue;
            if (await FetchLyricsAsync(song, token) is not { Instrumental: false } lyric) continue;
            var verified = lyric with { SameAudioEvidence = evidence };
            if (AutomaticLyricsMatcher.Decide(track, verified.Recording).Accepted) return verified;
        }
        return null;
    }

    static NetEaseAudioFile? ReadAudioFile(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || Id(row) is not { } id || Integer(row, "code") != 200
            || !string.Equals(Text(row, "type"), "mp3", StringComparison.OrdinalIgnoreCase)
            || !row.TryGetProperty("freeTrialInfo", out var trial) || trial.ValueKind != JsonValueKind.Null
            || !row.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt64(out long bytes)) return null;
        return new(id, Text(row, "md5"), Integer(row, "br"), bytes, Integer(row, "time"));
    }
}
