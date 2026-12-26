using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public enum CommunityTranslationSource { NetEase, Amll, QqMusic, Kugou }

public enum CommunityTranslationFailureReason
{
    RecordingMismatch, ParseFailed, SourceTimingMismatch, InsufficientTranslationCoverage,
    TextMismatch, AmbiguousRepetition, TruncatedOriginal, SourceUnavailable
}

public sealed record CommunityTranslationCandidate(
    CommunityTranslationSource Source, Track Track, ChineseTranslation Translation)
{
    public CommunityPairedTranslationCandidate? Paired { get; init; }
    public CommunitySameOriginalSource? SameOriginalSource { get; init; }
    public string? MachineEngine { get; init; }
    public bool IsPlatformMachine => MachineEngine is not null;
    public int? MatchedLineCount { get; init; }
    public int? TotalLineCount { get; init; }
}

public sealed record CommunityPairedTranslationCandidate(
    CommunityTranslationSource Source, Track Track, string OriginalRaw, LyricsDocument OriginalDocument,
    string OriginalSourceLabel, string OriginalProviderJson, ChineseTranslation Translation,
    int LocalLineCount, int CandidateLineCount, int MatchedAnchorCount, bool HasSignificantTruncation)
{
    public bool IsPlatformMachine => Translation.PlatformMachine;
}

public sealed record CommunityTranslationSearchResult(
    IReadOnlyList<CommunityTranslationCandidate> Candidates,
    IReadOnlyList<CommunityTranslationSource> UnavailableSources,
    bool HasUnalignedCandidates,
    IReadOnlyList<CommunityTranslationFailureReason>? FailureReasons = null,
    IReadOnlyList<CommunityPairedTranslationCandidate>? PairedCandidates = null)
{
    public IReadOnlyList<CommunityPairedTranslationCandidate> PairedCandidates { get; init; } = PairedCandidates ?? [];
}

internal sealed record CommunityOriginalSearchResult(IReadOnlyList<LyricsCandidate> Candidates, IReadOnlyList<string> UnavailableSources);

public sealed partial class CommunityTranslationLookup : IDisposable
{
    private const int MaximumCatalogRows = 12, MaximumLyricCandidates = 4, MaximumDocumentSize = 2 * 1024 * 1024;
    private static readonly CommunityTranslationSource[] AlternateSources =
        [CommunityTranslationSource.Amll, CommunityTranslationSource.QqMusic, CommunityTranslationSource.Kugou];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Uri QqReferer = new("https://y.qq.com/");
    private readonly ITranslationProvider netEase;
    private readonly HttpClient http;
    private readonly AppLog? log;
    private readonly long[] retryAfter = new long[4];

    public CommunityTranslationLookup(ITranslationProvider netEase, HttpMessageHandler? handler = null, AppLog? log = null)
    {
        this.netEase = netEase;
        this.log = log;
        http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LumaLyrics/1.3");
    }

    public static string SourceName(CommunityTranslationSource source) => source switch
    {
        CommunityTranslationSource.NetEase => "网易云音乐",
        CommunityTranslationSource.Amll => "AMLL TTML",
        CommunityTranslationSource.QqMusic => "QQ 音乐",
        CommunityTranslationSource.Kugou => "酷狗音乐",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    public static bool CanTranslate(LyricsDocument original) => original.IsSynced && !original.Instrumental &&
        !TranslationAlignment.IsChinese(string.Join("\n", original.Groups.Select(group => group.Text))) &&
        original.Groups.Any(group => TranslationAlignment.NeedsChineseTranslation(original, group.Text));

    private readonly AsyncLookupFlight<(Track Track, string Original), CommunityTranslationSearchResult> alternateFlights = new();
    public Task<CommunityTranslationSearchResult> FindAlternateAsync(Track target, LyricsDocument original,
        CancellationToken token) => alternateFlights.RunAsync((target, original.Raw),
            ct => FindAlternateCoreAsync(target, original, ct), token);

    private async Task<CommunityTranslationSearchResult> FindAlternateCoreAsync(Track target, LyricsDocument original,
        CancellationToken token)
    {
        var results = new List<CommunityTranslationSearchResult>();
        if (CanTranslate(original))
        {
            var query = TrackMetadata.FromAppleSession(target);
            foreach (var source in AlternateSources)
            {
                var result = await SearchSourceAsync(query, original, query, source, manual: false, token).ConfigureAwait(false);
                results.Add(result);
                if (result.Candidates.Any(item => !item.IsPlatformMachine)) break;
            }
        }
        var combined = Combine(results);
        return combined with { Candidates = combined.Candidates.OrderBy(item => item.IsPlatformMachine).Take(1).ToArray() };
    }

    public async Task<CommunityTranslationSearchResult> SearchAsync(Track target, LyricsDocument original, Track query,
        CommunityTranslationSource? source, CancellationToken token)
    {
        if (!CanTranslate(original)) return Combine([]);
        CommunityTranslationSource[] sources = source is { } selected ? [selected] : [CommunityTranslationSource.NetEase, .. AlternateSources];
        target = TrackMetadata.FromAppleSession(target);
        var results = await Task.WhenAll(sources.Select(option =>
            SearchSourceAsync(target, original, query, option, manual: true, token))).ConfigureAwait(false);
        return Combine(results);
    }

    private static CommunityTranslationSearchResult Combine(IEnumerable<CommunityTranslationSearchResult> results)
    {
        var batch = results.ToArray();
        return new(batch.SelectMany(result => result.Candidates).ToArray(),
            batch.SelectMany(result => result.UnavailableSources).ToArray(),
            batch.Any(result => result.HasUnalignedCandidates),
            batch.SelectMany(result => result.FailureReasons ?? []).Distinct().ToArray(),
            batch.SelectMany(result => result.PairedCandidates).ToArray());
    }

    private async Task<CommunityTranslationSearchResult> SearchSourceAsync(Track target, LyricsDocument original, Track query,
        CommunityTranslationSource source, bool manual, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var matches = new List<CommunityTranslationCandidate>();
        var paired = new List<CommunityPairedTranslationCandidate>();
        bool unaligned = false, unavailable = false;
        var failures = new HashSet<CommunityTranslationFailureReason>();
        LyricsDocument? local = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var sourceToken = budget.Token;
        try
        {
            var results = source switch
            {
                CommunityTranslationSource.NetEase => ReadNetEaseAsync(target, query, failures, sourceToken),
                CommunityTranslationSource.Amll => ReadAmllAsync(target, query, failures, sourceToken),
                CommunityTranslationSource.QqMusic => ReadQqAsync(target, query, failures, sourceToken),
                CommunityTranslationSource.Kugou => ReadKugouAsync(target, query, failures, sourceToken),
                _ => throw new ArgumentOutOfRangeException(nameof(source))
            };
            await foreach (var pair in results.ConfigureAwait(false))
            {
                sourceToken.ThrowIfCancellationRequested();
                local ??= CommunityTranslationPreprocessing.Local(original, target);
                var prepared = CommunityTranslationPreprocessing.Prepare(pair.Track, pair.Original, pair.Translation);
                bool qq = source == CommunityTranslationSource.QqMusic;
                string label = $"{SourceName(source)}社区译文 #{pair.Id}";
                double? timeLimit = source == CommunityTranslationSource.Amll ? 2000 : null;
                var aligned = TranslationAlignment.Align(local, prepared.Original, prepared.Translation,
                    label, pair.Url, out var failure, pair.ExactTimes || qq, timeLimit, qq);
                PartialTranslationAlignment? partial = null;
                if (aligned is null && failure is TranslationAlignmentFailure.Text or TranslationAlignmentFailure.TruncatedOriginal)
                {
                    sourceToken.ThrowIfCancellationRequested();
                    string partialLabel = prepared.IsPlatformMachine
                        ? $"{SourceName(source)}机翻（{prepared.Engine}） #{pair.Id}" : label;
                    partial = TranslationAlignment.AlignPartial(local, prepared.Original, prepared.Translation,
                        partialLabel, pair.Url, pair.ExactTimes || qq, timeLimit, qq);
                    aligned = partial?.Translation;
                }
                log?.Debug("CommunityTranslations",$"event=translation-alignment source={source} songId={(source==CommunityTranslationSource.NetEase && long.TryParse(pair.Id,out var publicId)?publicId.ToString(Invariant):"n/a")} outcome={(aligned is null?"rejected":partial is null?"aligned":"partial")} failure={(aligned is null?failure.ToString():"none")}");
                if (aligned is null)
                {
                    unaligned = true;
                    failures.Add(failure switch
                    {
                        TranslationAlignmentFailure.Timing => CommunityTranslationFailureReason.SourceTimingMismatch,
                        TranslationAlignmentFailure.Coverage => CommunityTranslationFailureReason.InsufficientTranslationCoverage,
                        TranslationAlignmentFailure.Text => CommunityTranslationFailureReason.TextMismatch,
                        TranslationAlignmentFailure.AmbiguousRepetition => CommunityTranslationFailureReason.AmbiguousRepetition,
                        TranslationAlignmentFailure.TruncatedOriginal => CommunityTranslationFailureReason.TruncatedOriginal,
                        _ => CommunityTranslationFailureReason.ParseFailed
                    });
                    if (manual && paired.Count < MaximumLyricCandidates &&
                        CreatePaired(target, original, source, pair, prepared) is { } replacement)
                    {
                        paired.Add(replacement);
                        if (replacement.HasSignificantTruncation)
                            failures.Add(CommunityTranslationFailureReason.TruncatedOriginal);
                    }
                    continue;
                }
                aligned = prepared.MarkOrigin(aligned, source, partial is not null);
                matches.Add(new(source, pair.Track, aligned)
                {
                    Paired = manual && pair.Original.Raw != original.Raw ? CreatePaired(target, original, source, pair, prepared) : null,
                    SameOriginalSource = manual && pair.Original.Raw == original.Raw ? CheckedSource(target,source,pair) : null,
                    MachineEngine = prepared.Engine, MatchedLineCount = partial?.MatchedLineCount,
                    TotalLineCount = partial?.TotalLineCount
                });
                if (manual ? matches.Count == MaximumLyricCandidates : !prepared.IsPlatformMachine) break;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is LyricsProviderException or HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            unavailable = true;
            failures.Add(error is JsonException or InvalidDataException
                ? CommunityTranslationFailureReason.ParseFailed : CommunityTranslationFailureReason.SourceUnavailable);
            // Provider requests may contain catalog search text or a temporary lyric download key.
            log?.Warn("CommunityTranslations", $"{SourceName(source)} lookup unavailable ({error.GetType().Name}).");
        }
        token.ThrowIfCancellationRequested();
        return new(matches, unavailable ? [source] : [], unaligned, failures.ToArray(), paired);
    }

    private static CommunityPairedTranslationCandidate? CreatePaired(Track target, LyricsDocument local,
        CommunityTranslationSource source, SourcePair pair, CommunityTranslationPreprocessing prepared)
    {
        // FromLrc and FromRows both return a parsed view of the exact persistable original.
        var document = pair.Original;
        if (string.IsNullOrWhiteSpace(document.Raw) || document.Raw == local.Raw ||
            !CanTranslate(prepared.Original) || pair.Url.Contains("accesskey", StringComparison.OrdinalIgnoreCase)) return null;
        var evidence = TranslationWorkflow.CompareBodies(target, local, document, source == CommunityTranslationSource.Amll);
        if (!evidence.EnoughAnchors) return null;
        string label = $"{SourceName(source)} #{pair.Id}";
        string? json = source == CommunityTranslationSource.NetEase ? pair.ProviderJson :
            CommunityOriginal.Create(source, pair.Id, pair.Track, document.Raw, target.DurationMs);
        if (string.IsNullOrWhiteSpace(json) || json.Contains("accesskey", StringComparison.OrdinalIgnoreCase) ||
            !LibraryPrefetcher.QualityOf(new LyricsBinding("", "", document.Raw, label, true, 0, false, false, json), target))
            return null;
        var aligned = TranslationAlignment.Align(prepared.Original, prepared.Original, prepared.Translation,
            $"{SourceName(source)}社区译文 #{pair.Id}", pair.Url,
            exactSourceTimes: pair.ExactTimes || source == CommunityTranslationSource.QqMusic);
        if (aligned is null) return null;
        return new(source, pair.Track, document.Raw, document, label, json, prepared.MarkOrigin(aligned, source),
            evidence.LocalCount, evidence.SourceCount, evidence.Anchors, evidence.Truncated);
    }

    private async IAsyncEnumerable<SourcePair> ReadNetEaseAsync(Track target, Track query,
        HashSet<CommunityTranslationFailureReason> failures,
        [EnumeratorCancellation] CancellationToken token)
    {
        var manual = netEase is NetEaseTranslationProvider provider
            ? await provider.SearchManualTranslationsAsync(query, token).ConfigureAwait(false) as LyricsLookupResult : null;
        var candidates = manual is null ? await netEase.LookupAsync(query, token).ConfigureAwait(false)
            : manual.TranslationCandidates ?? [];
        foreach (var candidate in candidates)
        {
            if (!NetEaseTranslationProvider.RecordingMatches(target, candidate))
            {
                failures.Add(CommunityTranslationFailureReason.RecordingMismatch);
                continue;
            }
            if (string.IsNullOrWhiteSpace(candidate.Translated) || !AutomaticLyricsMatcher.Assess(candidate.OriginalCandidate).Accepted)
            {
                failures.Add(CommunityTranslationFailureReason.ParseFailed);
                continue;
            }
            if (FromLrc(candidate.Track, candidate.Id.ToString(Invariant), candidate.SourceUrl,
                candidate.Original, candidate.Translated) is { } pair)
                yield return pair with { ProviderJson = candidate.OriginalCandidate.RawJson };
            else failures.Add(CommunityTranslationFailureReason.ParseFailed);
        }
        if (manual?.UnavailableSources.Count > 0) throw new LyricsProviderException("网易云译文查询未完整完成。");
    }

    private static string SearchText(Track query) => $"{query.Title.Trim()} {query.Artist.Trim()}".Trim();

    internal static bool CatalogMatches(Track target, Track candidate)
    {
        if (target.DurationMs is not > 0 || candidate.DurationMs is not > 0) return false;
        var difference = Math.Abs(target.DurationMs.Value - candidate.DurationMs.Value);
        var score = MatchRules.Score(target, new(0, candidate, null, null, false));
        return score.Eligible && score.Score >= .80 && difference <= 2000 &&
            (difference <= 1000 || MatchRules.AlbumMatches(target.Album, candidate.Album));
    }

    private async Task<JsonDocument> GetAsync(CommunityTranslationSource source, string url, CancellationToken token)
    {
        if (Interlocked.Read(ref retryAfter[(int)source]) > DateTimeOffset.UtcNow.UtcTicks)
            throw new LyricsProviderException("译文来源暂时限流。", 429);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (source == CommunityTranslationSource.QqMusic) request.Headers.Referrer = QqReferer;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            Interlocked.Exchange(ref retryAfter[(int)source],
                (retry?.Date ?? DateTimeOffset.UtcNow + (retry?.Delta ?? TimeSpan.FromMinutes(1))).UtcTicks);
        }
        if (!response.IsSuccessStatusCode)
            throw new LyricsProviderException("译文接口暂不可用。", (int)response.StatusCode);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(bytes, token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + count > MaximumDocumentSize) throw new InvalidDataException("译文来源响应过大。");
            buffer.Write(bytes, 0, count);
        }
        return JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
    }

    private static JsonElement Field(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) ? value : default;

    private static IEnumerable<JsonElement> Items(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];

    private static string String(JsonElement row, string name)
    {
        var field = Field(row, name);
        return field.ValueKind == JsonValueKind.String ? field.GetString() ?? "" : "";
    }

    private static string Id(JsonElement row, string name)
    {
        var field = Field(row, name);
        return field.ValueKind == JsonValueKind.Number ? field.GetRawText() : String(row, name);
    }

    private static double? Number(JsonElement row, string name) =>
        double.TryParse(Id(row, name), NumberStyles.Float, Invariant, out double value) && double.IsFinite(value) ? value : null;

    private static void RequireStatus(JsonElement row, string name, int status)
    {
        if (Number(row, name) != status) throw new LyricsProviderException("译文来源返回了不可用状态。");
    }

    private static SourcePair? FromLrc(Track track, string id, string url, string original, string translation)
    {
        var parser = new LrcParser();
        var source = parser.Parse(original);
        var translated = parser.Parse(translation);
        return source.IsSynced && translated.IsSynced ? new(track, id, url, source, translated) : null;
    }

    private static bool Accept(bool valid, HashSet<CommunityTranslationFailureReason> failures,
        CommunityTranslationFailureReason reason)
    {
        if (!valid) failures.Add(reason);
        return valid;
    }

    internal Task<CommunityOriginalSearchResult> SearchManualOriginalAsync(Track query, CommunityTranslationSource source,
        CancellationToken token) => SearchOriginalsAsync(query, source, false, null, token);

    private static bool UsableOriginal(string raw) => !string.IsNullOrWhiteSpace(raw)
        && !NetEaseRecording.IsExplicitInstrumental(raw) && !NetEaseRecording.HasOnlyCredits(raw);

    private async Task<CommunityOriginalSearchResult> SearchOriginalsAsync(Track query, CommunityTranslationSource source,
        bool automatic, AppleLocalizedRelease? release, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var found = new List<LyricsCandidate>();
        try
        {
            if (source == CommunityTranslationSource.QqMusic)
                await FindQqOriginalsAsync(query, release, automatic, found, budget.Token).ConfigureAwait(false);
            else if (source == CommunityTranslationSource.Amll && !automatic)
            {
                await foreach (var pair in ReadAmllAsync(query, query, [], budget.Token, allowMissingTranslation: true))
                {
                    var raw = pair.Original.Raw;
                    if (!UsableOriginal(raw)) continue;
                    found.Add(new(long.Parse(pair.Id, Invariant), pair.Track, raw, null, false,
                        CommunityOriginal.Create(source, pair.Id, pair.Track, raw, query.DurationMs)) { ProviderName = "Amll" });
                }
            }
            budget.Token.ThrowIfCancellationRequested();
            return new(found, []);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException
            or LyricsProviderException or JsonException or InvalidDataException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return new(found, [SourceName(source)]);
        }
    }

    internal static SourcePair? FromRows(Track track, string id, string url, List<SourceRow> rows, double offset = 0,
        bool allowMissingTranslation = false)
    {
        if (rows.Count < 3) return null;
        var groups = rows.GroupBy(row => row.TimeMs).OrderBy(group => group.Key).ToArray();
        var source = groups.Select(g => new TimedLineGroup(g.Key, g.Select(row => row.Original).ToArray())).ToArray();
        var translated = groups.Select(g => new TimedLineGroup(g.Key,
            g.Select(row => row.Translation).Where(text => text.Length > 0).ToArray())).ToArray();
        if (!allowMissingTranslation && translated.All(line => line.Lines.Length == 0)) return null;
        var raw = new System.Text.StringBuilder();
        if (offset != 0) raw.AppendLine(FormattableString.Invariant($"[offset:{-offset}]"));
        foreach (var group in source)
        {
            if (!double.IsFinite(group.TimeMs) || group.TimeMs is < 0 or > 86400000 || group.TimeMs % 1 != 0) return null;
            int ms = (int)group.TimeMs;
            string stamp = FormattableString.Invariant($"[{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}]");
            foreach (string line in group.Lines)
            {
                if (line.Contains('\r') || line.Contains('\n')) return null;
                raw.Append(stamp).Append(line).Append('\n');
            }
        }
        if (raw.Length > MaximumDocumentSize) return null;
        var parsed = new LrcParser().Parse(raw.ToString());
        if (parsed.FileOffsetMs != offset || parsed.Groups.Count != source.Length ||
            source.Where((group, i) => group.TimeMs != parsed.Groups[i].TimeMs ||
                !group.Lines.SequenceEqual(parsed.Groups[i].Lines)).Any()) return null;
        return new(track, id, url, parsed,
            new(string.Join("\n", translated.Select(g => g.Text)), translated, offset, []), ExactTimes: true);
    }

    public void Dispose() => http.Dispose();

    internal sealed record SourcePair(Track Track, string Id, string Url, LyricsDocument Original, LyricsDocument Translation,
        bool ExactTimes = false, string? ProviderJson = null);
    internal sealed record SourceRow(double TimeMs, string Original, string Translation);
}
