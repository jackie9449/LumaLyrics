using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Probe;

internal sealed record DiagnosisSample(string Title, string Artist, string Album, double? DurationMs,
    string Status, string CurrentDetail)
{
    public int CandidateCount { get; init; }
    public int SyncedCount { get; init; }
    public Dictionary<string, int> ProviderCounts { get; init; } = [];
    public string? CatalogStatus { get; init; }
    public IReadOnlyList<string>? UnavailableSources { get; init; }
    public long? AutomaticSelectedId { get; init; }
    public string? AutomaticRejectionReason { get; init; }
    public CandidateDiagnosis[] TopCandidates { get; init; } = [];
    public string? LookupError { get; init; }
}

internal sealed record CandidateTrack(string Title, string Artist, string Album, double? DurationMs);

internal sealed record CandidateDiagnosis(long Id, string ProviderName, CandidateTrack Track,
    double? DurationDeltaMs, double Score, bool Eligible, string ScoreReason, bool UsesJapaneseReading,
    bool DecideAccepted, string DecideReason, bool HasSyncedLyrics, bool HasPlainLyrics,
    bool Instrumental, bool HasCatalogMatch);

internal static class LyricsDiagnosisLookup
{
    public static async Task<DiagnosisSample> RunAsync(DiagnosisRecording recording, CancellationToken token)
    {
        var track = TrackMetadata.FromAppleSession(recording.Track);
        var sample = new DiagnosisSample(track.Title, track.Artist, track.Album, track.DurationMs,
            recording.Status, recording.CurrentDetail);
        using var provider = new ResilientLyricsProvider();
        LyricsLookupResult result;
        try
        {
            result = await provider.CompleteLookupAsync(track, null, token, preferTranslation: true, bypassSessionCache: true);
        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or IOException
            or JsonException or InvalidOperationException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return sample with { LookupError = error.Message };
        }

        return DescribeResult(track, sample, result);
    }

    internal static DiagnosisSample DescribeResult(Track track, DiagnosisSample sample, LyricsLookupResult result)
    {
        var providerCounts = result.GroupBy(candidate => candidate.ProviderName)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        providerCounts.TryAdd("LRCLIB", 0);
        var topCandidates = result.Select(candidate => MatchRules.Score(track, candidate))
            .OrderByDescending(match => match.Score).Take(8)
            .Select(match => DescribeCandidate(track, match, result)).ToArray();
        return sample with
        {
            CandidateCount = result.Count,
            SyncedCount = result.Count(candidate => !string.IsNullOrWhiteSpace(candidate.SyncedLyrics)),
            ProviderCounts = providerCounts,
            CatalogStatus = result.CatalogStatus.ToString(),
            UnavailableSources = result.UnavailableSources,
            AutomaticSelectedId = AutomaticLyricsMatcher.Select(track, result)?.Candidate.Id,
            AutomaticRejectionReason = LyricsLookupDiagnosis.Describe(track, result),
            TopCandidates = topCandidates
        };
    }

    static CandidateDiagnosis DescribeCandidate(Track track, ScoredCandidate match, LyricsLookupResult result)
    {
        var candidate = match.Candidate;
        var source = candidate.Track;
        var decision = AutomaticLyricsMatcher.Decide(track, candidate, result);
        double? delta = track.DurationMs.HasValue && source.DurationMs.HasValue
            ? Math.Abs(track.DurationMs.Value - source.DurationMs.Value) : null;
        return new CandidateDiagnosis(candidate.Id, candidate.ProviderName,
            new CandidateTrack(source.Title, source.Artist, source.Album, source.DurationMs), delta,
            match.Score, match.Eligible, match.Reason, match.UsesJapaneseReading, decision.Accepted, decision.Reason,
            !string.IsNullOrWhiteSpace(candidate.SyncedLyrics), !string.IsNullOrWhiteSpace(candidate.PlainLyrics),
            candidate.Instrumental, candidate.CatalogMatch is not null);
    }
}
