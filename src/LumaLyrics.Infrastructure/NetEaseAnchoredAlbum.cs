using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal sealed record AnchoredAlbumTrack(long Id, int Disc, int Number, Track Track);

// An explicit user choice identifies the candidate source album, not the rest of its tracks.
// The two complete directories must independently establish a one-to-one positional match.
internal static class AnchoredAlbumMatch
{
    internal static bool Matches(Track first, Track second)
        => CatalogRecordingMatch.SameName(first.Title, second.Title)
        && CatalogRecordingMatch.SameName(first.Artist, second.Artist)
        && MatchRules.SameRecordingVersion(first, second)
        && DurationDifference(first, second) <= 2000;

    internal static (int Disc, int Number)? Confirm(
        IReadOnlyList<AnchoredAlbumTrack> apple, IReadOnlyList<AnchoredAlbumTrack> source,
        IReadOnlyDictionary<(int Disc, int Number), long> anchors, (int Disc, int Number) target)
    {
        if (apple.Count is < 2 or > 200 || apple.Count != source.Count || anchors.Count == 0 ||
            !HasUniquePositions(apple) || !HasUniquePositions(source)) return null;
        if (!apple.Any(song => (song.Disc, song.Number) == target)) return null;

        var byPosition = source.ToDictionary(song => (song.Disc, song.Number));
        double difference = 0;
        foreach (var song in apple)
        {
            var position = (song.Disc, song.Number);
            if (!byPosition.TryGetValue(position, out var match) || !Matches(song.Track, match.Track) ||
                anchors.TryGetValue(position, out long anchorId) && anchorId != match.Id)
                return null;
            // Indistinguishable recordings (e.g. duplicate tracks) don't give reliable ordering evidence.
            if (source.Count(row => Matches(song.Track, row.Track)) != 1) return null;
            difference += DurationDifference(song.Track, match.Track);
        }
        return difference / apple.Count <= 1000 && anchors.Keys.All(position =>
            apple.Any(song => (song.Disc, song.Number) == position)) ? target : null;
    }

    static bool HasUniquePositions(IReadOnlyList<AnchoredAlbumTrack> rows)
        => rows.All(row => row.Id > 0 && row.Disc > 0 && row.Number > 0)
        && rows.Select(row => row.Id).Distinct().Count() == rows.Count
        && rows.Select(row => (row.Disc, row.Number)).Distinct().Count() == rows.Count;

    static double DurationDifference(Track first, Track second)
        => first.DurationMs is > 0 and double firstMs && double.IsFinite(firstMs)
        && second.DurationMs is > 0 and double secondMs && double.IsFinite(secondMs)
            ? Math.Abs(firstMs - secondMs) : double.PositiveInfinity;
}

public sealed partial class NetEaseTranslationProvider
{
    private sealed record AnchoredSourceAlbum(CatalogAlbum Album, IReadOnlyList<CatalogSong> Tracks, DateTimeOffset Expires);
    private readonly Dictionary<long, AnchoredSourceAlbum> anchoredAlbums = new();
    private readonly SemaphoreSlim anchoredAlbumGate = new(1, 1);

    /// <summary>Returns an unpersisted fallback, if the user's manual NetEase choice and both full album directories agree.</summary>
    public async Task<TranslationCandidate?> LookupAnchoredAlbumAsync(Track track,
        Func<Track, LyricsBinding?> readBinding, CancellationToken token)
        => (await LookupAnchoredAlbumDetailedAsync(track, readBinding, token)).Candidate;

    public async Task<(TranslationCandidate? Candidate, bool TransientError)> LookupAnchoredAlbumDetailedAsync(
        Track track, Func<Track, LyricsBinding?> readBinding, CancellationToken token,
        Func<TranslationCandidate, bool>? accept = null, bool allowOriginalOnly = false)
    {
        track = TrackMetadata.FromAppleSession(track);
        long started = Environment.TickCount64;
        int disc = 0, number = 0, anchorCount = 0, trackCount = 0;
        long sourceAlbum = 0, sourceSong = 0;
        (TranslationCandidate? Candidate, bool TransientError) Finish(string reason, bool transient = false, TranslationCandidate? candidate = null)
        {
            log?.Debug("NetEase", $"route=manual-anchor event=anchor-result reason={reason} transient={transient} selectedId={sourceSong} albumId={sourceAlbum} disc={disc} position={number} anchors={anchorCount} tracks={trackCount} elapsedMs={Environment.TickCount64-started}");
            return (candidate, transient);
        }
        if (appleCatalog is null || track.DurationMs is not > 0 || IsRateLimited)
            return Finish(IsRateLimited ? "rate-limited" : "catalog-or-duration-unavailable", IsRateLimited);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(32));
        var ct = budget.Token;
        try
        {
            var release = await appleCatalog.FindAsync(track, ct);
            if (release is null || release.VerifiedCompanionEp) return Finish("release-unconfirmed");
            var editions = new[] { release.Published, release.Localized }.Distinct().ToArray();
            var targetPositions = editions.SelectMany(a => a.Songs)
                .Where(song => AnchoredAlbumMatch.Matches(track, song.Track) &&
                    (CatalogRecordingMatch.SameName(track.Album, song.Track.Album) ||
                     editions.Any(edition => CatalogRecordingMatch.SameName(track.Album, edition.Name))))
                .Select(song => (song.Disc, song.Number)).Distinct().ToArray();
            if (targetPositions.Length != 1) return Finish("target-position-unconfirmed");
            var target = targetPositions[0];
            (disc, number) = target;

            var anchors = new Dictionary<(int Disc, int Number), NetEaseOriginal>();
            var anchorBindings = new Dictionary<Track, string>();
            foreach (var apple in editions)
            foreach (var song in apple.Songs)
            {
                ct.ThrowIfCancellationRequested();
                if (readBinding(song.Track) is not { Manual: true, Instrumental: false, ProviderJson: { } json } bound) continue;
                NetEaseOriginal? source;
                try { source = JsonSerializer.Deserialize<NetEaseOriginal>(json); }
                catch (JsonException) { continue; }
                if (source is not { Provider: "NetEase", Id: > 0, CatalogAlbumId: > 0, Instrumental: false }) continue;
                var pos = (song.Disc, song.Number);
                if (anchors.TryGetValue(pos, out var previous) &&
                    (previous.Id != source.Id || previous.CatalogAlbumId != source.CatalogAlbumId)) return Finish("conflicting-anchor");
                anchors[pos] = source;
                anchorBindings[song.Track] = bound.Id;
            }
            anchorCount = anchors.Count;
            // Different editions may have different coverage. Never borrow an anchor
            // from another edition, or use the target itself as independent evidence.
            var groups = anchors.GroupBy(pair => pair.Value.CatalogAlbumId!.Value)
                .Where(group => group.Any(pair => pair.Key != target))
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key).Take(4);
            bool unavailable = false;
            TranslationCandidate? originalOnly = null;
            foreach (var group in groups)
            {
                ct.ThrowIfCancellationRequested();
                sourceSong = 0;
                trackCount = 0;
                try
                {
                    var result = await CheckEdition(group.Key, group.ToDictionary(pair => pair.Key, pair => pair.Value.Id));
                    if (result.Candidate != null) return result;
                }
                catch (Exception ex) when (ex is LyricsProviderException or HttpRequestException or IOException or JsonException)
                {
                    ct.ThrowIfCancellationRequested();
                    unavailable = true;
                    Finish("edition-unavailable", true);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (!unavailable && originalOnly != null && anchorBindings.All(anchor => readBinding(anchor.Key)?.Id == anchor.Value))
            {
                sourceSong = originalOnly.Id;
                sourceAlbum = originalOnly.CatalogAlbumId!.Value;
                return Finish("original-only", candidate: originalOnly);
            }
            return Finish("no-verified-edition", unavailable);

            async Task<(TranslationCandidate? Candidate, bool TransientError)> CheckEdition(long sourceAlbumId,
                IReadOnlyDictionary<(int Disc, int Number), long> anchorIds)
            {
                sourceAlbum = sourceAlbumId;
                var directory = await ReadAnchoredSourceAlbumAsync(sourceAlbumId, ct);
                if (directory is null) return Finish("source-directory-unconfirmed");
                trackCount = directory.Tracks.Count;
                var sourceTracks = directory.Tracks.Select(song => new AnchoredAlbumTrack(
                    song.Candidate.Id, song.Disc, song.Number, song.Candidate.Track)).ToArray();

                var compatible = editions.FirstOrDefault(apple => apple.Count == apple.Songs.Count &&
                    CatalogRecordingMatch.SameName(apple.Name, directory.Album.Name) &&
                    CatalogRecordingMatch.SameName(apple.Artist, directory.Album.Artist) &&
                    AnchoredAlbumMatch.Confirm(apple.Songs.Select(song =>
                        new AnchoredAlbumTrack(song.Id, song.Disc, song.Number, song.Track)).ToArray(), sourceTracks,
                        anchorIds, target) != null);
                if (compatible is null) return Finish("full-directory-mismatch");
                var selected = directory.Tracks.Single(song => (song.Disc, song.Number) == target);
                sourceSong = selected.Candidate.Id;
                if (!RecordingMatches(track, selected.Candidate))
                {
                    var alias = compatible.Songs.Single(song => (song.Disc, song.Number) == target);
                    var display = editions.SelectMany(edition => edition.Songs)
                        .FirstOrDefault(song => (song.Disc, song.Number) == target && AnchoredAlbumMatch.Matches(track, song.Track));
                    if (display is null) return Finish("display-alias-unconfirmed");
                    var proof = new NetEaseReleaseEvidence(alias.AlbumId, alias.Id, sourceAlbumId, selected.Candidate.Id,
                        compatible.Count, display.Track, alias.Track, selected.Candidate.Track)
                    {
                        ApplePublished = display.AlbumId == alias.AlbumId ? null : new(display.AlbumId, display.Id)
                    };
                    if (proof.Confirm(selected.Candidate, selected.AlbumId) is not {} match ||
                        !match.Confirms(track, selected.Candidate)) return Finish("release-proof-invalid");
                    selected = selected with { Candidate = selected.Candidate with { CatalogMatch = match }, ReleaseEvidence = proof };
                }
                var lyric = await FetchLyricsAsync(selected, ct);
                if (lyric is null) return Finish("lyrics-not-returned");
                if (lyric.Instrumental) return Finish("instrumental");
                if (lyric.Uncollected) return Finish("uncollected");
                if (!RecordingMatches(track, lyric)) return Finish("recording-mismatch");
                if (!AutomaticLyricsMatcher.Assess(lyric.OriginalCandidate).Accepted) return Finish("quality-rejected");
                if (!new LrcParser().Parse(lyric.Original).IsSynced) return Finish("untimed-original");
                ct.ThrowIfCancellationRequested();
                if (!anchorBindings.All(anchor => readBinding(anchor.Key)?.Id == anchor.Value)) return Finish("anchor-changed");
                if (accept != null && !accept(lyric))
                {
                    if (allowOriginalOnly) originalOnly ??= lyric;
                    return Finish("candidate-not-applicable");
                }
                return Finish("accepted", candidate: lyric);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Finish("timeout", true); }
        catch (OperationCanceledException) { Finish("cancelled"); throw; }
        catch (Exception ex) when (ex is LyricsProviderException or HttpRequestException or JsonException or IOException or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            log?.Warn("NetEase", "Manual-anchor album fallback unavailable; no lyrics saved.", ex);
            return Finish("source-failed", true);
        }
    }

    private async Task<AnchoredSourceAlbum?> ReadAnchoredSourceAlbumAsync(long id, CancellationToken token)
    {
        await anchoredAlbumGate.WaitAsync(token);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (anchoredAlbums.TryGetValue(id, out var cached) && cached.Expires > now) return cached;
            // Prefer the directory carrying explicit disc and track numbers rather than guessing from array order.
            using var detail = await GetAlbumDetailAsync(id, token, requireTrackPositions: true);
            var root = detail.RootElement;
            if (!root.TryGetProperty("album", out var node) || ReadAlbum(node) is not { Count: >= 2 and <= 200 } album ||
                album.Id != id) return null;
            var parent = AlbumSongsParent(root, node);
            if (!parent.TryGetProperty("songs", out var rows) || rows.ValueKind != JsonValueKind.Array ||
                rows.GetArrayLength() != album.Count) return null;
            var tracks = ParseSongs(parent, album.Count, node);
            if (tracks.Count != album.Count || tracks.Any(song => song.AlbumId != id)) return null;
            if (anchoredAlbums.Count >= 32)
                anchoredAlbums.Remove(anchoredAlbums.MinBy(pair => pair.Value.Expires).Key);
            return anchoredAlbums[id] = new(album, tracks, now.AddMinutes(15));
        }
        finally { anchoredAlbumGate.Release(); }
    }
}
