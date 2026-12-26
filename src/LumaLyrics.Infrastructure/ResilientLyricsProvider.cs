using System.Collections;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

public enum LyricsCatalogStatus { None, Unconfirmed, MatchedWithoutLyrics }

public sealed class LyricsLookupResult(IEnumerable<LyricsCandidate> candidates,IEnumerable<string>? unavailable=null,
    IReadOnlyList<TranslationCandidate>? translationCandidates=null,LyricsCatalogStatus catalogStatus=LyricsCatalogStatus.None):IReadOnlyList<LyricsCandidate>
{
    readonly LyricsCandidate[] entries=candidates.ToArray();
    public IReadOnlyList<string> UnavailableSources {get;}=(unavailable??[]).Distinct(StringComparer.Ordinal).ToArray();
    public IReadOnlyList<TranslationCandidate>? TranslationCandidates {get;}=translationCandidates;
    public LyricsCatalogStatus CatalogStatus {get;}=catalogStatus;
    public int Count=>entries.Length;
    public LyricsCandidate this[int index]=>entries[index];
    public IEnumerator<LyricsCandidate> GetEnumerator()=>((IEnumerable<LyricsCandidate>)entries).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
}

public sealed partial class ResilientLyricsProvider:ILyricsProvider,IManualLyricsSearch,ITranslationProvider,IDisposable
{
    const int EmptyCacheCapacity=2048;
    readonly record struct EmptySources(DateTimeOffset? PrimaryEmptyUntil,DateTimeOffset? SecondaryEmptyUntil);
    Dictionary<(string Fingerprint,long DurationBucket),EmptySources> emptyCache=new();
    readonly ILyricsProvider primary;
    readonly AsyncLookupFlight<(Track Track, LyricsLookupResult? Exact, bool PreferTranslation, long Epoch),LyricsLookupResult> flights=new();
    long lookupEpoch;
    readonly ITranslationProvider secondary;
    readonly AppLog? log;
    public string? PreferredProvider { get; }
    internal bool IsPrimaryRateLimited => primary is LrclibProvider lrclib && lrclib.IsRateLimited;
    internal bool IsSecondaryRateLimited => secondary is NetEaseTranslationProvider netease && netease.IsRateLimited;
    readonly CommunityTranslationLookup? community;
    public ResilientLyricsProvider(ILyricsProvider? primary=null,ITranslationProvider? secondary=null,AppLog? log=null,bool preferNetEase=false,
        CommunityTranslationLookup? community=null)
    {
        this.community=community;
        this.log=log;
        this.primary=primary??new LrclibProvider(log:log);
        this.secondary=secondary??new NetEaseTranslationProvider(log:log);
        PreferredProvider=preferNetEase?"NetEase":null;
    }
    public Task<LyricsLookupResult?> LookupExactAsync(Track track,CancellationToken token)=>primary is LrclibProvider lrclib?Probe(lrclib,track,token):Task.FromResult<LyricsLookupResult?>(null);
    static async Task<LyricsLookupResult?> Probe(LrclibProvider source,Track track,CancellationToken token)
    {
        try{return await source.LookupExactAsync(track,token);}
        catch(Exception e) when(e is LyricsProviderException or HttpRequestException or IOException){return null;}
    }
    Task<IReadOnlyList<TranslationCandidate>> ITranslationProvider.LookupAsync(Track track,CancellationToken token)=>secondary.LookupAsync(track,token);
    public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token)=>LookupAsync(track,token,preferTranslation:true);
    public async Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token,bool preferTranslation=true,bool bypassSessionCache=false)
        =>await CompleteLookupAsync(track,null,token,preferTranslation,bypassSessionCache);
    public Task<LyricsLookupResult> CompleteLookupAsync(Track track,LyricsLookupResult? exact,CancellationToken token,
        bool preferTranslation=true,bool bypassSessionCache=false)
        => bypassSessionCache ? CompleteLookupCoreAsync(track,exact,token,preferTranslation,true)
            : flights.RunAsync((track,exact,preferTranslation,Volatile.Read(ref lookupEpoch)),
                ct=>CompleteLookupCoreAsync(track,exact,ct,preferTranslation,false),token);

    private async Task<LyricsLookupResult> CompleteLookupCoreAsync(Track track,LyricsLookupResult? exact,CancellationToken token,
        bool preferTranslation,bool bypassSessionCache)
    {
        long started=Environment.TickCount64;
        track=TrackMetadata.FromAppleSession(track);
        token.ThrowIfCancellationRequested();
        var cache=Volatile.Read(ref emptyCache);
        var key=(track.Fingerprint,DurationBucket(track.DurationMs));
        EmptySources previous=default;
        if(!bypassSessionCache)
            lock(cache)cache.TryGetValue(key,out previous);
        var now=DateTimeOffset.UtcNow;
        bool skipPrimary=exact is null && previous.PrimaryEmptyUntil>now;
        bool skipSecondary=previous.SecondaryEmptyUntil>now;
        if (log?.VerboseEnabled == true)
        {
            if(skipPrimary || skipSecondary)
                log.Debug("Lookup",$"route=session empty-cache skip elapsedMs={Environment.TickCount64-started} candidates=0 reason=previously empty primary={skipPrimary} secondary={skipSecondary}");
        }

        var found=new List<LyricsCandidate>();var unavailable=new List<string>();int reachable=0;
        bool primaryUnavailable=false,secondaryUnavailable=false,secondaryReached=false;
        IReadOnlyList<TranslationCandidate>? translationCandidates=null;
        var catalogStatus=LyricsCatalogStatus.None;
        AppleLocalizedRelease? verifiedRelease=null;
        bool secondaryExpanded=false;
        bool preferNetEase=PreferredProvider is not null;
        if(!preferNetEase && await LookupPrimaryAsync() is {} primaryMatch)
        {
            LyricsLookupDiagnosis.Trace(log,"Lookup","primary",started,track,found,primaryMatch.Candidate);
            ForgetEmptySources();
            return new LyricsLookupResult(found,unavailable);
        }

        async Task<AutomaticLyricsChoice?> LookupPrimaryAsync()
        {
            if(skipPrimary)return null;
            try
            {
                var first=exact is not null && primary is LrclibProvider lrclib
                    ?await lrclib.CompleteLookupAsync(track,exact,token):await primary.LookupAsync(track,token);
                token.ThrowIfCancellationRequested();found.AddRange(first);reachable++;
                if(first is LyricsLookupResult{UnavailableSources.Count:>0} status)
                {
                    primaryUnavailable=true;
                    unavailable.AddRange(status.UnavailableSources);
                }
                return AutomaticLyricsMatcher.Select(track,found) is {Candidate.Instrumental:false} best?best:null;
            }
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException or IOException)
            {
                primaryUnavailable=true;
                unavailable.Add(Diagnostic("LRCLIB",ex));
                return null;
            }
        }
        token.ThrowIfCancellationRequested();
        if(!skipSecondary)
        {
            try
            {
                var lookup=secondary is NetEaseTranslationProvider netease
                    ?await netease.LookupRecordingsAsync(track,token,preferTranslation):null;
                translationCandidates=lookup?.Candidates??await secondary.LookupAsync(track,token);
                token.ThrowIfCancellationRequested();reachable++;
                secondaryReached=true;
                catalogStatus=lookup?.CatalogStatus??LyricsCatalogStatus.None;
                verifiedRelease=lookup?.VerifiedRelease;
                secondaryUnavailable=lookup?.CatalogUnavailable==true;
                if(secondaryUnavailable)unavailable.Add("Apple Music / NetEase");
                found.AddRange(translationCandidates.Where(c=>NetEaseTranslationProvider.RecordingMatches(track,c))
                    .Select(c=>c.OriginalCandidateFor(track)));
            }
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException or IOException)
            {
                secondaryUnavailable=true;
                unavailable.Add(Diagnostic("NetEase",ex));
            }
        }
        token.ThrowIfCancellationRequested();
        if(preferNetEase)
        {
            // A verified vocal NetEase result is definitive. Probe LRCLIB only when
            // the preferred source has no accepted timed original. Instrumentals still
            // require the usual cross-source vocal-evidence check.
            if(!HasPreferredVocal() && secondaryReached && AutomaticLyricsSearch.CanExpand(track)
                && secondary is IAutomaticLyricsSearch source)
            {
                ApplyExpansion(false,await ExpandAsync("NetEase",source,found.ToArray()));
                secondaryExpanded=true;
            }
            token.ThrowIfCancellationRequested();
            if(!HasPreferredVocal())await LookupPrimaryAsync();
        }
        if(community is null && reachable==0)throw SourcesUnavailable();
        if(primary is LrclibProvider localizedSource && verifiedRelease?.FindDistinctRecording(track) is {} recording
            && AutomaticLyricsMatcher.Select(track,found) is null)
        {
            try
            {
                var result=await localizedSource.LookupLocalizedAsync(track,recording.Published,recording.Localized,token);
                token.ThrowIfCancellationRequested();
                foreach(var candidate in result)
                {
                    int existing=found.FindIndex(current=>current.ProviderName==candidate.ProviderName && current.Id==candidate.Id);
                    if(existing<0)found.Add(candidate);
                    else if(AutomaticLyricsMatcher.Assess(candidate).Accepted)found[existing]=candidate;
                }
                primaryUnavailable|=result.UnavailableSources.Count>0;
                unavailable.AddRange(result.UnavailableSources);
            }
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException or IOException)
            {
                primaryUnavailable=true;
                unavailable.Add(Diagnostic("LRCLIB",ex));
            }
        }
        token.ThrowIfCancellationRequested();
        if(AutomaticLyricsMatcher.Select(track,found) is null && AutomaticLyricsSearch.CanExpand(track))
        {
            var known=found.ToArray();var expansions=new List<(bool Primary,Task<IReadOnlyList<LyricsCandidate>> Search)>();
            if(!skipPrimary && !primaryUnavailable && primary is IAutomaticLyricsSearch first)expansions.Add((true,ExpandAsync("LRCLIB",first,known)));
            if(!secondaryExpanded && secondaryReached && secondary is IAutomaticLyricsSearch second)expansions.Add((false,ExpandAsync("NetEase",second,known)));
            var expanded=await Task.WhenAll(expansions.Select(entry=>entry.Search));token.ThrowIfCancellationRequested();
            for(int i=0;i<expanded.Length;i++)ApplyExpansion(expansions[i].Primary,expanded[i]);
        }
        // Keep supplementary vocal candidates in scope before allowing a release-backed instrumental.
        if (!skipPrimary && !primaryUnavailable && !secondaryUnavailable && secondary is NetEaseTranslationProvider releaseSource
            && translationCandidates is [var instrumental] && instrumental.Instrumental
            && AutomaticLyricsMatcher.Select(track, found) is null)
        {
            int index = found.FindIndex(candidate => candidate.ProviderName == "NetEase" && candidate.Id == instrumental.Id
                && candidate.Instrumental);
            if (index >= 0)
            {
                var (evidence, releaseUnavailable) = await releaseSource.ConfirmPartialCreditInstrumentalAsync(track, instrumental, token);
                token.ThrowIfCancellationRequested();
                if (evidence is not null)
                {
                    var verified = instrumental with { ReleaseEvidence = evidence };
                    found[index] = verified.OriginalCandidateFor(track);
                    translationCandidates = [verified];
                }
                if (releaseUnavailable)
                {
                    secondaryUnavailable = true;
                    unavailable.Add("Apple Music / NetEase");
                }
            }
        }
        if (secondaryReached && secondary is NetEaseTranslationProvider { EnablePersonalLabelLookup: true } labelSource
            && AutomaticLyricsMatcher.Select(track, found) is null && ExplicitInstrumentalMetadata.TryConfirm(track, found) is null)
        {
            try
            {
                if (await labelSource.FindPersonalLabelAsync(track, token) is { } related)
                {
                    found.Insert(0, related.OriginalCandidate);
                    translationCandidates = [related, .. translationCandidates ?? []];
                    catalogStatus = LyricsCatalogStatus.None;
                }
            }
            catch (LyricsProviderException ex)
            {
                secondaryUnavailable = true;
                unavailable.Add(Diagnostic("NetEase", ex));
            }
            token.ThrowIfCancellationRequested();
        }
        bool qqUnavailable=false;
        if(community is not null && AutomaticLyricsMatcher.Select(track,found,PreferredProvider) is null
            && ExplicitInstrumentalMetadata.TryConfirm(track,found) is null)
        {
            verifiedRelease??=await OptionalReleaseAsync(track,token);
            var qq=await community.LookupQqOriginalAsync(track,verifiedRelease,token);
            token.ThrowIfCancellationRequested();
            qqUnavailable=qq.UnavailableSources.Count>0;
            if(qqUnavailable)unavailable.AddRange(qq.UnavailableSources);
            else reachable++;
            found.AddRange(qq.Candidates);
        }
        if(reachable==0)throw SourcesUnavailable();
        var lookupResult=new LyricsLookupResult(found.DistinctBy(c=>(c.ProviderName,c.Id)),unavailable,translationCandidates,catalogStatus);
        var selected=AutomaticLyricsMatcher.Select(track,lookupResult,PreferredProvider);
        if (log?.VerboseEnabled == true)
            LyricsLookupDiagnosis.Trace(log,"Lookup","complete",started,track,lookupResult,selected?.Candidate??AutomaticLyricsMatcher.SelectStatic(track,lookupResult,PreferredProvider));
        if(selected is not null)ForgetEmptySources();
        else
        {
            // Keep partial suggestions and their source diagnostics available for review.
            if((skipPrimary && secondaryUnavailable || skipSecondary && primaryUnavailable)
                && lookupResult.Count==0)throw SourcesUnavailable();
            if(!bypassSessionCache && !qqUnavailable)
            {
                bool primaryCleanEmpty=!skipPrimary && !primaryUnavailable;
                bool secondaryCleanEmpty=!skipSecondary && !secondaryUnavailable && verifiedRelease?.FindDistinctRecording(track) is null;
                var expires=DateTimeOffset.UtcNow.AddMinutes(30);
                if(primaryCleanEmpty && secondaryUnavailable)RememberEmptySource(new(expires,null));
                else if(secondaryCleanEmpty && primaryUnavailable)RememberEmptySource(new(null,expires));
            }
        }
        return lookupResult;

        bool HasPreferredVocal()=>AutomaticLyricsMatcher.Select(track,found,PreferredProvider)
            is {Candidate:{Instrumental:false,ProviderName:var name}} && name==PreferredProvider;

        async Task<IReadOnlyList<LyricsCandidate>> ExpandAsync(string name,IAutomaticLyricsSearch source,IReadOnlyList<LyricsCandidate> known)
        {
            try{return await source.SearchAutomaticAsync(track,known,token);}
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException)
            {return new LyricsLookupResult([],[Diagnostic(name,ex)]);}
        }
        void ApplyExpansion(bool fromPrimary,IReadOnlyList<LyricsCandidate> candidates)
        {
            found.AddRange(candidates);
            if(candidates is not LyricsLookupResult result)return;
            if(!fromPrimary && result.TranslationCandidates is {Count:>0} extra)
                translationCandidates=(translationCandidates??[]).Concat(extra).DistinctBy(candidate=>candidate.Id).ToArray();
            if(result.UnavailableSources.Count>0)
            {
                unavailable.AddRange(result.UnavailableSources);
                if(fromPrimary)primaryUnavailable=true;
                else secondaryUnavailable=true;
            }
            if(result.CatalogStatus>catalogStatus)catalogStatus=result.CatalogStatus;
        }
        void ForgetEmptySources(){lock(cache)cache.Remove(key);}
        void RememberEmptySource(EmptySources entry)
        {
            lock(cache)
            {
                if(cache.Count>=EmptyCacheCapacity && !cache.ContainsKey(key))
                    cache.Remove(cache.MinBy(pair=>pair.Value.PrimaryEmptyUntil??pair.Value.SecondaryEmptyUntil).Key);
                // The other source was unavailable and must remain eligible for retry.
                cache[key]=entry;
            }
        }
        LyricsProviderException SourcesUnavailable()=>new("歌词来源均暂不可用："+string.Join("、",unavailable)+"；已保留本地歌词，请稍后重试。");
    }
    static long DurationBucket(double? durationMs)=>durationMs is >0 && double.IsFinite(durationMs.Value)
        ?long.CreateSaturating(Math.Round(durationMs.Value/1000.0)):-1;

    public void ClearSessionCache()
    {
        Interlocked.Increment(ref lookupEpoch);
        Interlocked.Exchange(ref emptyCache,new());
        (secondary as NetEaseTranslationProvider)?.ClearSessionCache();
    }
    static string Diagnostic(string source,Exception error)=>error is LyricsProviderException{StatusCode:{ } code}?$"{source}（{code}）":source;
    async Task<AppleLocalizedRelease?> OptionalReleaseAsync(Track track,CancellationToken token,TimeSpan? budget=null)
    {
        if(secondary is not NetEaseTranslationProvider netease)return null;
        try{return await netease.TryFindVerifiedReleaseAsync(track,token,budget);}
        catch(Exception ex) when(ex is HttpRequestException or IOException or LyricsProviderException
            or System.Text.Json.JsonException or OperationCanceledException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    public Task<IReadOnlyList<LyricsCandidate>> SearchManualAsync(Track query,CancellationToken token)
        =>SearchManualAsync(query,null,null,token);

    public async Task<IReadOnlyList<LyricsCandidate>> SearchManualAsync(Track query,Track? currentTrack,string? sourceFilter,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(ManualLyricsSearch.Queries(query).Count==0)return [];
        async Task<IReadOnlyList<LyricsCandidate>> CaptureAsync(string source,Func<Task<IReadOnlyList<LyricsCandidate>>> search)
        {
            try{return await search();}
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException)
            {return new LyricsLookupResult([], [ManualLyricsSearch.Unavailable(source,ex)]);}
        }
        bool Include(string name)=>sourceFilter is null or "all" || sourceFilter==name;
        var tasks=new List<Task<IReadOnlyList<LyricsCandidate>>>();
        QueueSearch(query,null);
        if(currentTrack is not null)
        {
            var local=TrackMetadata.FromAppleSession(currentTrack);
            if(CatalogRecordingMatch.SameName(query.Title,local.Title) && CatalogRecordingMatch.SameName(query.Artist,local.Artist)
                && (await OptionalReleaseAsync(local,token,TimeSpan.FromSeconds(10)))?.VerifiedTrackAlias(local) is {} pair)
                QueueSearch(pair.Alias.Track,new(pair.Display.AlbumId,pair.Display.Id,pair.Display.Track,pair.Alias.Track));
        }
        var results=await Task.WhenAll(tasks);token.ThrowIfCancellationRequested();
        return new LyricsLookupResult(ManualLyricsSearch.Candidates(query,results.SelectMany(r=>r)
            .OrderByDescending(c=>c.ProviderName=="QqMusic" && c.CatalogMatch is not null)),
            results.OfType<LyricsLookupResult>().SelectMany(r=>r.UnavailableSources));

        void QueueSearch(Track input,AppleAliasEvidence? alias)
        {
            if(Include("LRCLIB"))tasks.Add(CaptureAsync("LRCLIB",()=>primary is IManualLyricsSearch search
                ?search.SearchManualAsync(input,token):primary.LookupAsync(input,token)));
            if(Include("NetEase"))tasks.Add(CaptureAsync("NetEase",async ()=>secondary is IManualLyricsSearch search
                ?await search.SearchManualAsync(input,token):(await secondary.LookupAsync(input,token)).Select(c=>c.OriginalCandidate).ToArray()));
            if(community is null)return;
            foreach(var source in new[]{CommunityTranslationSource.QqMusic,CommunityTranslationSource.Amll})
            {
                if(!Include(source.ToString()))continue;
                tasks.Add(CaptureAsync(source.ToString(),async ()=>
                {
                    var result=await community.SearchManualOriginalAsync(input,source,token);
                    return new LyricsLookupResult(result.Candidates.Select(AttachAlias),result.UnavailableSources);
                }));
            }

            LyricsCandidate AttachAlias(LyricsCandidate candidate)
            {
                if(alias is null || candidate.ProviderName!="QqMusic" ||
                    !CommunityOriginal.MatchesQqRecording(alias.Localized,candidate.Track))return candidate;
                var proof=System.Text.Json.JsonSerializer.Deserialize<CommunityOriginal>(candidate.RawJson)!;
                return candidate with { RawJson=System.Text.Json.JsonSerializer.Serialize(proof with { AppleAlias=alias }),
                    CatalogMatch=new("QqMusic",candidate.Id,candidate.Track,alias.Published,alias.Localized) };
            }
        }
    }
    public void Dispose(){(primary as IDisposable)?.Dispose();(secondary as IDisposable)?.Dispose();}
}
