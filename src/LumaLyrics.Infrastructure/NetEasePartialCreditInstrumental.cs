using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed partial class NetEaseTranslationProvider
{
    internal async Task<(NetEaseReleaseEvidence? Evidence, bool Unavailable)> ConfirmPartialCreditInstrumentalAsync(
        Track local, TranslationCandidate candidate, CancellationToken token)
    {
        if (appleCatalog is null || !candidate.Instrumental || candidate.Uncollected
            || candidate.ReleaseEvidence is not null || candidate.CatalogAlbumId is not > 0
            || candidate.InstrumentalEvidence is not { } notice || !NetEaseRecording.IsExplicitInstrumental(notice)
            || !ExactRecording(local, candidate.Track) || !PrimaryCreditOnly(local.Artist, candidate.Track.Artist)
            || MatchRules.Score(local, candidate.Recording).Eligible) return default;

        long started = Environment.TickCount64;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var release = await appleCatalog.FindAsync(local, budget.Token);
            if (release is null || release.Published.Id != release.Localized.Id
                || release.Published.Count < 5 || !CatalogRecordingMatch.SameName(local.Album, release.Published.Name)
                || !CatalogRecordingMatch.SameName(local.Album, release.Localized.Name)) return default;

            // The v1 directory supplies disc and track numbers rather than flattened positions.
            using var document = await GetAsync($"api/v1/album/{candidate.CatalogAlbumId.Value}", budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            return (ConfirmPartialCreditInstrumentalRelease(local, candidate, release, document.RootElement), false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return (null, true);
        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or JsonException or IOException)
        {
            token.ThrowIfCancellationRequested();
            LyricsLookupDiagnosis.TraceFailure(log, "NetEase", "NetEase instrumental release", started, error);
            return (null, true);
        }
    }

    static NetEaseReleaseEvidence? ConfirmPartialCreditInstrumentalRelease(Track local, TranslationCandidate candidate,
        AppleLocalizedRelease release, JsonElement directory)
    {
        var published = release.Published;
        var localized = release.Localized;
        if (!directory.TryGetProperty("album", out var node) || ReadAlbum(node) is not { } album
            || album.Id != candidate.CatalogAlbumId || album.Count != published.Count
            || !CatalogRecordingMatch.SameName(local.Album, album.Name) || !CatalogRecordingMatch.SameName(candidate.Track.Artist, album.Artist)
            || !ReleaseDatesClose(published, album) || !ReleaseDatesClose(localized, album)
            || !node.TryGetProperty("artist", out var artist) || Id(artist) is not { } primaryId) return null;

        var parent = AlbumSongsParent(directory, node);
        if (!parent.TryGetProperty("songs", out var rows) || rows.ValueKind != JsonValueKind.Array
            || rows.GetArrayLength() != album.Count) return null;
        var ordered = ParseSongs(parent, album.Count, node).OrderBy(song => song.Disc).ThenBy(song => song.Number).ToArray();
        if (ordered.Length != album.Count || ordered.Select(song => song.Candidate.Id).Distinct().Count() != album.Count
            || ConfirmNumberedTimings(published, album, ordered, SameNamedVersion) is not { } timings) return null;

        var anchors = Enumerable.Range(0, album.Count).Where(i =>
        {
            var source = ordered[i];
            var us = published.Songs[i].Track;
            var jp = localized.Songs[i].Track;
            return source.Credits is [var credit] && credit.Id == primaryId
                && CatalogRecordingMatch.SameName(source.Candidate.Track.Artist, album.Artist)
                && CatalogRecordingMatch.SameName(us.Artist, local.Artist)
                && CatalogRecordingMatch.SameName(jp.Artist, local.Artist)
                && ExactRecording(us, source.Candidate.Track) && ExactRecording(jp, source.Candidate.Track)
                && !NetEaseAlbumTrackTiming.SimilarDurationPositions(timings, i).Any();
        }).ToArray();
        // Repeated identical credit differences on distinct tracks establish the display pattern.
        if (anchors.Length < 3 || ordered.Count(song => CatalogRecordingMatch.SameName(song.Candidate.Track.Title, local.Title)) != 1)
            return null;
        int index = Array.FindIndex(ordered, song => song.Candidate.Id == candidate.Id && song.Candidate.Track == candidate.Track);
        if (!anchors.Contains(index)) return null;
        var target = published.Songs[index];
        var native = localized.Songs[index];
        if (!ExactRecording(local, target.Track) || !ExactRecording(local, native.Track)
            || published.Songs.Count(song => CatalogRecordingMatch.SameName(song.Track.Title, local.Title)) != 1
            || localized.Songs.Count(song => CatalogRecordingMatch.SameName(song.Track.Title, local.Title)) != 1) return null;

        return new(localized.Id, native.Id, album.Id, candidate.Id, album.Count, target.Track, native.Track, candidate.Track);
    }

    static bool PrimaryCreditOnly(string local, string source)
        => MatchRules.SplitArtistCredits(local) is [var primary, var additional]
            && MatchRules.SplitArtistCredits(source) is [var sole]
            && CatalogRecordingMatch.SameName(primary, sole) && !CatalogRecordingMatch.SameName(primary, additional);

    static bool ExactRecording(Track first, Track second)
        => SameNamedVersion(first, second) && first.DurationMs is > 0 && second.DurationMs is > 0
            && Math.Abs(first.DurationMs.Value - second.DurationMs.Value) <= 1;

    static bool SameNamedVersion(Track first, Track second)
        => CatalogRecordingMatch.SameName(first.Title, second.Title)
            && CatalogRecordingMatch.SameName(first.Album, second.Album)
            && MatchRules.SameRecordingVersion(first, second);
}
