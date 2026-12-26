using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

public sealed class LyricsProviderException(string message,int? statusCode=null) : Exception(message){public int? StatusCode {get;}=statusCode;}
public sealed partial class LrclibProvider : ILyricsProvider, IManualLyricsSearch, IAutomaticLyricsSearch, IDisposable
{
    internal const string CatalogMatchProperty = "lumaCatalogMatch";
    static readonly JsonSerializerOptions CatalogJson = new() { IgnoreReadOnlyProperties = true };
    sealed record LocalizedCatalogEvidence(Track Published, Track Localized, string Sha256);
    readonly HttpClient client;
    readonly AppLog? log;
    readonly SemaphoreSlim gate = new(1);
    readonly bool searchOnly;readonly TimeSpan minimumInterval;
    long searchRetryTicks,rateRetryTicks;
    internal bool IsRateLimited => DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref rateRetryTicks);
    DateTimeOffset nextRequest;
    public LrclibProvider(HttpMessageHandler? handler = null,bool searchOnly=false,TimeSpan? minimumInterval=null,AppLog? log=null)
    {
        this.searchOnly=searchOnly;this.minimumInterval=minimumInterval??TimeSpan.FromSeconds(1);
        this.log=log;
        client = handler is null ? new() : new(handler);
        client.BaseAddress = new("https://lrclib.net/api/"); client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LumaLyrics/0.15.0 (https://github.com/jackie9449/LumaLyrics)");
    }
    async Task<string?> GetAsync(string url, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            bool search=url.StartsWith("search?",StringComparison.Ordinal);
            if(IsRateLimited)throw new LyricsProviderException("LRCLIB 仍处于来源要求的限流等待期，继续查询其他来源。",429);
            if(search && DateTimeOffset.UtcNow.UtcTicks<Interlocked.Read(ref searchRetryTicks))throw new LyricsProviderException("LRCLIB 搜索暂时繁忙，精确匹配和其他来源仍会继续查询。",503);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var delay = nextRequest - DateTimeOffset.UtcNow; if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
                try
                {
                    var started = DateTimeOffset.UtcNow;
                    nextRequest = started + minimumInterval;
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        log?.Warn("LRCLIB","HTTP 404, no match.");
                        return null;
                    }
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var retry = response.Headers.RetryAfter;
                        var now=DateTimeOffset.UtcNow;
                        var retryAt=retry?.Date??now+(retry?.Delta??TimeSpan.FromSeconds(30));
                        nextRequest=retryAt.AddMilliseconds(Random.Shared.Next(20,250));
                        Interlocked.Exchange(ref rateRetryTicks,nextRequest.UtcTicks);token.ThrowIfCancellationRequested();
                        log?.Warn("LRCLIB",$"HTTP 429 rate limit, retry in {Math.Max(0,Math.Ceiling((retryAt-now).TotalSeconds))} seconds.");
                        throw new LyricsProviderException("歌词服务暂时限流，请稍后重试。",429);
                    }
                    if ((int)response.StatusCode >= 500)
                    {
                        var retry=response.Headers.RetryAfter;nextRequest=retry?.Date??DateTimeOffset.UtcNow+(retry?.Delta??TimeSpan.FromSeconds(2));
                        if(search)
                        {
                            double backoff=Math.Max(30,(nextRequest-DateTimeOffset.UtcNow).TotalSeconds);
                            Interlocked.Exchange(ref searchRetryTicks,DateTimeOffset.UtcNow.AddSeconds(backoff).UtcTicks);
                            log?.Warn("LRCLIB",$"Search returned HTTP {(int)response.StatusCode}, backing off for {Math.Ceiling(backoff)} seconds.");
                            throw new LyricsProviderException("LRCLIB 搜索暂时繁忙，精确匹配和其他来源仍会继续查询。",(int)response.StatusCode);
                        }
                        if(attempt==0)
                        {
                            log?.Warn("LRCLIB",$"Exact lookup returned HTTP {(int)response.StatusCode}, retrying.");
                            continue;
                        }
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        log?.Warn("LRCLIB",$"Request returned HTTP {(int)response.StatusCode}.");
                        throw new LyricsProviderException($"歌词服务错误（{(int)response.StatusCode}）。",(int)response.StatusCode);
                    }
                    if (response.Content.Headers.ContentLength > 2 * 1024 * 1024) throw new LyricsProviderException("歌词响应超过 2 MB。");
                    using var stream = await response.Content.ReadAsStreamAsync(token);
                    using var output = new MemoryStream(); var buffer = new byte[8192]; int count;
                    while ((count = await stream.ReadAsync(buffer, token)) > 0) { if (output.Length + count > 2 * 1024 * 1024) throw new LyricsProviderException("歌词响应超过 2 MB。"); await output.WriteAsync(buffer.AsMemory(0, count), token); }
                    return System.Text.Encoding.UTF8.GetString(output.ToArray());
                }
                catch (HttpRequestException) when (attempt == 0)
                {
                    log?.Warn("LRCLIB","Network request failed, retrying in 2 seconds.");
                    nextRequest=DateTimeOffset.UtcNow.AddSeconds(2);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    log?.Warn("LRCLIB","Request timed out.");
                    throw new LyricsProviderException("歌词查询超时，可手动重试。");
                }
            }
            throw new LyricsProviderException("无法连接歌词服务，请检查网络。");
        }
        catch (HttpRequestException)
        {
            log?.Warn("LRCLIB","Network request failed after retry.");
            nextRequest=DateTimeOffset.UtcNow.AddSeconds(2);
            throw new LyricsProviderException("无法连接歌词服务，请检查网络。");
        }
        catch (IOException)
        {
            log?.Warn("LRCLIB","Failed to read the network response.");
            throw;
        }
        finally { gate.Release(); }
    }
    internal static LyricsCandidate Parse(JsonElement e)
    {
        var candidate = ParseFields(e, e.GetRawText());
        if (!e.TryGetProperty(CatalogMatchProperty, out var value)) return candidate;
        var evidence = value.Deserialize<LocalizedCatalogEvidence>();
        if (evidence?.Published is not { Title: not null, Artist: not null, Album: not null }
            || evidence.Localized is not { Title: not null, Artist: not null, Album: not null })
            throw new JsonException("Invalid LRCLIB catalog evidence.");
        var match = new CatalogRecordingMatch(candidate.ProviderName, candidate.Id, candidate.Track, evidence.Published, evidence.Localized);
        if (!string.Equals(EvidenceHash(match), evidence.Sha256, StringComparison.Ordinal))
            throw new JsonException("LRCLIB catalog evidence does not match the saved recording.");
        return candidate with { CatalogMatch = match };
    }

    static string EvidenceHash(CatalogRecordingMatch match)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(match, CatalogJson)));

    static LyricsCandidate ParseResponse(JsonElement e)
    {
        // The reserved property is written locally after Apple verification.
        string raw = e.GetRawText();
        if (e.TryGetProperty(CatalogMatchProperty, out _))
        {
            var response = JsonNode.Parse(raw)!.AsObject();
            response.Remove(CatalogMatchProperty);
            raw = response.ToJsonString();
        }
        return ParseFields(e, raw);
    }

    static LyricsCandidate ParseFields(JsonElement e, string raw)
    {
        string? S(string key) => e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        double? d = e.TryGetProperty("duration", out var dp) && dp.ValueKind==JsonValueKind.Number && dp.TryGetDouble(out var v) ? v * 1000 : null;
        long id = e.TryGetProperty("id", out var ip) && ip.ValueKind==JsonValueKind.Number && ip.TryGetInt64(out var n) ? n : 0;
        bool instrumental = e.TryGetProperty("instrumental", out var b) && b.ValueKind == JsonValueKind.True;
        return new(id, new(S("trackName") ?? "", S("artistName") ?? "", S("albumName") ?? "", d), S("syncedLyrics"), S("plainLyrics"), instrumental, raw);
    }

    internal async Task<LyricsLookupResult> LookupLocalizedAsync(Track track, Track published, Track localized, CancellationToken token)
    {
        var targets = new List<Track>(2);
        if (!SameQueryIdentity(track, localized)) targets.Add(localized);
        if (!SameQueryIdentity(track, published) && !SameQueryIdentity(published, localized)) targets.Add(published);

        List<LyricsCandidate> verified = [];
        List<string> unavailable = [];
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            LyricsLookupResult exact = new([]);
            try { exact = await LookupExactAsync(target, token); }
            catch (LyricsProviderException ex) { unavailable.Add(ManualLyricsSearch.Unavailable("LRCLIB", ex)); }
            unavailable.AddRange(exact.UnavailableSources);
            verified.AddRange(Confirm(exact));
            if (AutomaticLyricsMatcher.Select(track, verified) is { Candidate.Instrumental: false }) break;

            try
            {
                var search = await CompleteLookupAsync(target, new([], exact.UnavailableSources), token);
                if (search is LyricsLookupResult result) unavailable.AddRange(result.UnavailableSources);
                verified.AddRange(Confirm(search));
            }
            catch (LyricsProviderException ex) { unavailable.Add(ManualLyricsSearch.Unavailable("LRCLIB", ex)); }
            if (AutomaticLyricsMatcher.Select(track, verified) is { Candidate.Instrumental: false }) break;
        }
        token.ThrowIfCancellationRequested();
        return new(verified.OrderByDescending(candidate => AutomaticLyricsMatcher.Assess(candidate).Accepted)
            .DistinctBy(candidate => candidate.Id), unavailable.Distinct());

        IEnumerable<LyricsCandidate> Confirm(IReadOnlyList<LyricsCandidate> candidates)
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (!candidate.Instrumental && string.IsNullOrWhiteSpace(candidate.Content)) continue;
                var match = new CatalogRecordingMatch("LRCLIB", candidate.Id, candidate.Track, published, localized);
                if (!match.Confirms(track, candidate)) continue;
                var json = JsonNode.Parse(candidate.RawJson)!.AsObject();
                json[CatalogMatchProperty] = JsonSerializer.SerializeToNode(
                    new LocalizedCatalogEvidence(published, localized, EvidenceHash(match)), CatalogJson);
                yield return candidate with { CatalogMatch = match, RawJson = json.ToJsonString() };
            }
        }
    }

    private static bool SameQueryIdentity(Track a, Track b) => CatalogRecordingMatch.SameName(a.Title, b.Title) &&
        CatalogRecordingMatch.SameName(a.Artist, b.Artist) && CatalogRecordingMatch.SameName(a.Album, b.Album);
    // An artist search is a ranked page, never proof that another recording is absent.
    // Batch and foreground lookup therefore use the same exact recording signature.
    public Task<IReadOnlyList<LyricsCandidate>> LookupLibraryAsync(Track input,CancellationToken token)=>LookupAsync(input,token);
    static string Escape(string value)=>Uri.EscapeDataString(value);
    internal async Task<LyricsLookupResult> LookupExactAsync(Track track,CancellationToken token)
    {
        track=TrackMetadata.FromAppleSession(track);
        if(searchOnly || !track.DurationMs.HasValue)return new([]);
        long started=Environment.TickCount64;
        LyricsLookupResult? result=null;
        try
        {
            var raw=await GetAsync($"get?track_name={Escape(track.Title)}&artist_name={Escape(track.Artist)}&album_name={Escape(track.Album)}&duration={(track.DurationMs.Value/1000).ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)}",token);
            if(raw is null)return result=new([]);
            using var doc=JsonDocument.Parse(raw);
            return result=new([ParseResponse(doc.RootElement)]);
        }
        catch(LyricsProviderException e) when(e.StatusCode>=500){return result=new([],[$"LRCLIB 精确匹配（{e.StatusCode}）"]);}
        catch(JsonException){throw new LyricsProviderException("歌词服务返回了无法解析的内容。");}
        catch(InvalidOperationException){throw new LyricsProviderException("歌词服务返回的数据格式无效。");}

        finally{TraceOutcome("LRCLIB exact",started,track,result,token);}
    }
    public async Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token)
        =>await CompleteLookupAsync(track,await LookupExactAsync(track,token),token);

    internal async Task<IReadOnlyList<LyricsCandidate>> CompleteLookupAsync(Track track,LyricsLookupResult exact,CancellationToken token)
    {
        track=TrackMetadata.FromAppleSession(track);
        token.ThrowIfCancellationRequested();
        if(AutomaticLyricsMatcher.Select(track,exact) is {Candidate.Instrumental:false})return exact;
        var all=exact.ToList();var unavailable=exact.UnavailableSources;
        long started=Environment.TickCount64;
        IReadOnlyList<LyricsCandidate>? result=null;
        try
        {
            string? search;
            try{search=await GetAsync($"search?track_name={Escape(track.Title)}&artist_name={Escape(track.Artist)}", token);}
            catch(LyricsProviderException ex) when(ex.StatusCode>=500 && all.Count>0){return result=new LyricsLookupResult(all,unavailable.Append($"LRCLIB 搜索（{ex.StatusCode}）"));}
            if (search is not null) { using var doc = JsonDocument.Parse(search); foreach (var e in doc.RootElement.EnumerateArray()) all.Add(ParseResponse(e)); }
            // Observed Apple Music 1.1538: Artist="artist — album", AlbumTitle="".
            // Supplement search only. Scoring keeps the original metadata, requiring
            // manual confirmation rather than promoting an inferred artist to certainty.
            int separator=track.Artist.IndexOf(" — ",StringComparison.Ordinal);
            if(all.Count==0 && track.Album.Length==0 && separator>0)
            {
                var supplement=await GetAsync($"search?track_name={Escape(track.Title)}&artist_name={Escape(track.Artist[..separator])}",token);
                if(supplement is not null){using var doc=JsonDocument.Parse(supplement);foreach(var e in doc.RootElement.EnumerateArray())all.Add(ParseResponse(e));}
            }
            var filtered=all.Where(x => x.Instrumental || !string.IsNullOrWhiteSpace(x.Content)).DistinctBy(x => x.Id).Take(100).ToArray();
            return result=unavailable.Count>0?new LyricsLookupResult(filtered,unavailable):filtered;
        }
        catch (JsonException) { throw new LyricsProviderException("歌词服务返回了无法解析的内容。"); }
        catch (InvalidOperationException) { throw new LyricsProviderException("歌词服务返回的数据格式无效。"); }

        finally{TraceOutcome("LRCLIB search",started,track,result,token);}
    }

    void TraceOutcome(string route,long started,Track track,IReadOnlyList<LyricsCandidate>? result,CancellationToken token)
    {
        if (log?.VerboseEnabled == true)
        {
            if(result is null)
                log.Debug("LRCLIB",$"route={route} elapsedMs={Environment.TickCount64-started} candidates=0 reason={(token.IsCancellationRequested?"cancelled":"source failure")} chosen=(none)");
            else
                LyricsLookupDiagnosis.Trace(log,"LRCLIB",route,started,track,result,AutomaticLyricsMatcher.Select(track,result)?.Candidate);
        }
    }
    public void Dispose() { client.Dispose(); } // In-flight cancellation may still release the gate.
}

/// <summary>Compatibility adapter sharing the foreground limiter and exact recording lookup.</summary>
public sealed class LibraryLyricsProvider(LrclibProvider provider):ILyricsProvider
{public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token)=>provider.LookupLibraryAsync(track,token);}
