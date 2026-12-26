using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;
public sealed record LibraryQueueItem(string Source,string PersistentId,Track Track);
public sealed record LibraryProgress(int Total,int Cached,int Unavailable,int Errors,bool Running,string Message)
{
    public int Synced {get;init;}
    public int Instrumental {get;init;}
    public int Manual {get;init;}
    public int Pending=>Math.Max(0,Total-Cached-Unavailable-Errors-Manual);
    public override string ToString()=>$"资料库 {Total} 首 · 动态歌词 {Synced} · 纯音乐 {Instrumental} · 手动保留 {Manual}\n待处理 {Pending} · 待补齐 {Unavailable} · 网络待重试 {Errors}\n{Message}";
}
public sealed class LibraryPrefetcher(string databasePath,ILyricsProvider provider,Func<bool>? foregroundBusy=null,TimeSpan? pacing=null,AppLog? log=null,
    Func<Track,CancellationToken,Task<LyricsCandidate?>>? anchoredFallback=null,
    Func<Track,Func<bool>,CancellationToken,Task<bool>>? albumPreferenceLookup=null,
    Func<CancellationToken,Task>? waitForForeground=null)
{
    const int BatchConcurrency=3;
    public static string PausePath(string databasePath)=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!,"library-prefetch.pause");
    public static string ProgressPath(string databasePath)=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!,"library-prefetch-progress.json");
    public static bool IsRunning(string databasePath)=>LeaseHeld(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!,"library-prefetch.lock"));
    internal static bool LeaseHeld(string path)
    {
        if(!File.Exists(path))return false;
        try{using var lease=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);return false;}
        catch(IOException){return true;}
    }
    void Report(LibraryProgress progress)
    {
        PreparationProgressFile.Write(ProgressPath(databasePath),System.Text.Json.JsonSerializer.Serialize(progress));Progress?.Invoke(progress);
    }
    public event Action<LibraryProgress>? Progress;
    public event Action<Track>? Cached;
    public Task RunAsync(string libraryPath,CancellationToken token,int? maximum=null)
        =>RunCoreAsync(runToken=>Task.Run(()=>new AppleMusicLibraryReader().Read(libraryPath),runToken),token,maximum);

    public Task RunAsync(LibrarySnapshot snapshot,CancellationToken token,int? maximum=null)
        =>RunCoreAsync(_=>Task.FromResult(snapshot),token,maximum);

    private async Task RunCoreAsync(Func<CancellationToken,Task<LibrarySnapshot>> loadSnapshot,CancellationToken token,int? maximum)
    {
        long started=Environment.TickCount64;
        using var repository=new LyricsRepository(databasePath);
        FileStream lease;
        try{lease=new FileStream(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!,"library-prefetch.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException)
        {
            log?.Warn("Prefetch","Library prefetch lease is busy.");
            Progress?.Invoke(repository.GetLibraryProgress("其他实例正在后台预缓存，本实例避免重复请求",true));
            return;
        }
        using var heldLease=lease;
        using var pause=new LibraryPauseMonitor(databasePath,token);
        var runToken=pause.Token;
        string pausePath=PausePath(databasePath);
        int processed=0,synced=0,instrumental=0,unavailable=0,errors=0;
        string stopReason="failed";
        try
        {
            LibrarySnapshot snapshot;
            try{snapshot=await loadSnapshot(runToken);}
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                stopReason="scan-failed";
                log?.Warn("Prefetch",$"Library scan failed ({ex.GetType().Name}).");
                throw;
            }
            repository.SyncLibrary(snapshot,runToken);
            foreach(var item in repository.GetLibraryQueue(cachedOnly:true))
            {
                runToken.ThrowIfCancellationRequested();var binding=repository.FindReadOnly(item.Track);
                if(binding?.Manual==true)repository.SetLibraryState(item,"Manual","已保留手动锁定的歌词",binding.Instrumental?"Instrumental":"");
                else if(binding is null || !QualityOf(binding,item.Track))repository.SetLibraryState(item,"Pending","本地自动缓存需重新验证");
            }
            Report(repository.GetLibraryProgress("已读取完整资料库并复查自动缓存，后台开始预缓存",true));
            var eligible=new List<LibraryQueueItem>();
            foreach(var item in repository.GetLibraryQueue())
            {
                runToken.ThrowIfCancellationRequested();
                if(!KeepLocalBinding(item,repository.FindReadOnly(item.Track)))eligible.Add(item);
            }
            int consecutiveErrors=0;
            long lastProgress=Environment.TickCount64;
            // The fingerprint omits duration. Keep different lengths eligible for their own lookup.
            var recordings=eligible.GroupBy(item=>(TrackMetadata.FromAppleSession(item.Track).Fingerprint,item.Track.DurationMs)).ToArray();
            log?.Info("Prefetch",$"Run started: active={snapshot.Tracks.Count}, eligible={eligible.Count}, unique={recordings.Length}.");
            var exactMisses=new Dictionary<(string Fingerprint,double? DurationMs),LyricsLookupResult>();
            var resolved=new HashSet<(string Fingerprint,double? DurationMs)>();
            var staged=provider as ResilientLyricsProvider;
            var interval=pacing??(staged is null?TimeSpan.FromMilliseconds(200):TimeSpan.Zero);
            bool sweepRateLimited=false;
            if(albumPreferenceLookup is null && staged is {PreferredProvider:null} && recordings.Length>1 && (!maximum.HasValue || maximum.Value>1))
            {
                foreach(var recording in recordings)
                {
                    CheckRun();
                    if(maximum.HasValue && processed>=maximum.Value)break;
                    if(staged.IsPrimaryRateLimited){sweepRateLimited=true;break;}
                    await WaitForPlaybackAsync(runToken);
                    CheckRun();
                    if(staged.IsPrimaryRateLimited){sweepRateLimited=true;break;}
                    var track=recording.First().Track;
                    long lookupStarted=Environment.TickCount64;
                    var exact=await staged.LookupExactAsync(track,runToken);
                    CheckRun();
                    var match=exact is null?null:AutomaticLyricsMatcher.Select(track,exact);
                    if (log?.VerboseEnabled == true && exact is not null)
                        LyricsLookupDiagnosis.Trace(log,"Prefetch","LRCLIB exact sweep",lookupStarted,track,exact,
                            match is {Candidate.Instrumental:false}?match.Candidate:null);
                    if(exact is not null && match is {Candidate.Instrumental:false} best)
                    {
                        SaveResult(recording,exact,best);
                        resolved.Add(recording.Key);
                        processed++;
                        ReportProgress(fast:true);
                    }
                    else if(exact is not null)exactMisses.Add(recording.Key,exact);
                    if(staged.IsPrimaryRateLimited){sweepRateLimited=true;break;}
                    await Task.Delay(interval,runToken);
                }
            }
            log?.Info("Prefetch",$"Pass 1 fast sweep: resolved={resolved.Count}, stoppedByRateLimit={sweepRateLimited}.");

            var remaining=recordings.Where(recording=>!resolved.Contains(recording.Key)).ToArray();
            int slots=maximum is {} limit?Math.Min(remaining.Length,Math.Max(0,limit-processed)):remaining.Length;
            int workerCount=staged is null?Math.Min(1,slots):Math.Min(BatchConcurrency,slots);
            using var batchCts=CancellationTokenSource.CreateLinkedTokenSource(runToken);
            var batchToken=batchCts.Token;
            using var dbGate=new SemaphoreSlim(1,1);
            using var startGate=new SemaphoreSlim(1,1);
            int next=0;
            bool pausedByFile=false,tooManyErrors=false,rateLimitedAllSources=false;
            await Task.WhenAll(Enumerable.Range(0,workerCount).Select(_=>CompleteAsync()));
            token.ThrowIfCancellationRequested();
            bool paused=pausedByFile || runToken.IsCancellationRequested || File.Exists(pausePath);
            stopReason=paused?"paused":rateLimitedAllSources?"rate-limit":tooManyErrors?"consecutive-errors"
                :slots<remaining.Length?"maximum":"completed";
            if(rateLimitedAllSources)log?.Warn("Prefetch","All lyric sources are rate limited, stopping this run.");
            if(tooManyErrors)log?.Warn("Prefetch",$"Stopping after {consecutiveErrors} consecutive lookup errors.");
            Report(repository.GetLibraryProgress(paused
                ?"已暂停，下次从本地记录继续"
                :rateLimitedAllSources?"歌词来源均暂时限流，稍后自动重试"
                :tooManyErrors?"歌词服务连续失败，暂停本轮并稍后自动重试":"本轮完成；未找到及网络失败项目稍后自动重试",false));

            async Task CompleteAsync()
            {
                try
                {
                    while(true)
                    {
                        int slot;
                        // Admit work in queue order, with any explicit pacing shared across workers.
                        await startGate.WaitAsync(batchToken);
                        try
                        {
                            if(next==slots || StopForPause() || StopForRateLimits())return;
                            if(workerCount>1 && next>0)await Task.Delay(interval,batchToken);
                            await WaitForPlaybackAsync(batchToken);
                            if(StopForPause() || StopForRateLimits())return;
                            slot=next++;
                        }
                        finally{startGate.Release();}

                        var recording=remaining[slot];
                        var track=recording.First().Track;
                        long lookupStarted=Environment.TickCount64;
                        IReadOnlyList<LyricsCandidate> candidates=[];
                        Exception? error=null;
                        try
                        {
                            batchToken.ThrowIfCancellationRequested();
                            if (albumPreferenceLookup != null)
                            {
                                bool Current() => !batchToken.IsCancellationRequested && !File.Exists(pausePath);
                                if (await albumPreferenceLookup(track,Current,batchToken))
                                {
                                    await dbGate.WaitAsync(batchToken);
                                    try
                                    {
                                        if (!Current()) return;
                                        var binding = repository.FindReadOnly(track);
                                        foreach (var member in recording)
                                            if (repository.IsCurrentLibraryMember(member)) KeepLocalBinding(member,binding);
                                        consecutiveErrors = 0;
                                        processed++;
                                        ReportProgress();
                                    }
                                    finally { dbGate.Release(); }
                                    Cached?.Invoke(track);
                                    if (workerCount == 1) await Task.Delay(interval,batchToken);
                                    continue;
                                }
                            }
                            candidates=staged is not null
                                ?await staged.CompleteLookupAsync(track,exactMisses.GetValueOrDefault(recording.Key),batchToken,preferTranslation:false)
                                :await provider.LookupAsync(track,batchToken);
                        }
                        catch(Exception e) when(e is LyricsProviderException or HttpRequestException){error=e;}

                        LyricsCandidate? albumFallback=null;
                        if(error is null && anchoredFallback is not null &&
                            AutomaticLyricsMatcher.Select(track,candidates,staged?.PreferredProvider) is null &&
                            ExplicitInstrumentalMetadata.TryConfirm(track,candidates) is null &&
                            AutomaticLyricsMatcher.SelectStatic(track,candidates,staged?.PreferredProvider) is null)
                            albumFallback=await anchoredFallback(track,batchToken);
                        await dbGate.WaitAsync(batchToken);
                        try
                        {
                            if(StopForPause() || StopForRateLimits())return;
                            batchToken.ThrowIfCancellationRequested();
                            if(error is null)
                            {
                                var selected=AutomaticLyricsMatcher.Select(track,candidates,staged?.PreferredProvider) ?? ExplicitInstrumentalMetadata.TryConfirm(track,candidates);
                                if (log?.VerboseEnabled == true)
                                    LyricsLookupDiagnosis.Trace(log,"Prefetch","complete lookup",lookupStarted,track,candidates,
                                        selected?.Candidate??AutomaticLyricsMatcher.SelectStatic(track,candidates,staged?.PreferredProvider));
                                SaveResult(recording,candidates,selected,albumFallback);
                                consecutiveErrors=0;
                            }
                            else
                            {
                                if (log?.VerboseEnabled == true)
                                    log.Debug("Prefetch",$"route=complete lookup elapsedMs={Environment.TickCount64-lookupStarted} candidates=0 reason={error.GetType().Name} chosen=(none)");
                                foreach(var item in recording)
                                    if(repository.IsCurrentLibraryMember(item) && !KeepLocalBinding(item,repository.FindReadOnly(item.Track)))
                                        repository.SetLibraryState(item,"Error",error.Message);
                                consecutiveErrors++;
                                errors++;
                            }
                            processed++;
                            if(consecutiveErrors>=4)
                            {
                                tooManyErrors=true;
                                batchCts.Cancel();
                                return;
                            }
                            ReportProgress();
                        }
                        finally{dbGate.Release();}
                        if(workerCount==1)await Task.Delay(interval,batchToken);
                    }
                }
                catch(OperationCanceledException) when(batchToken.IsCancellationRequested){}
                catch{batchCts.Cancel();throw;}
            }

            bool StopForPause()
            {
                if(!File.Exists(pausePath))return false;
                Volatile.Write(ref pausedByFile,true);
                batchCts.Cancel();
                return true;
            }
            bool StopForRateLimits()
            {
                if(staged is not {IsPrimaryRateLimited:true,IsSecondaryRateLimited:true})return false;
                Volatile.Write(ref rateLimitedAllSources,true);
                batchCts.Cancel();
                return true;
            }
            void CheckRun()
            {
                runToken.ThrowIfCancellationRequested();
                if(File.Exists(pausePath))throw new OperationCanceledException();
            }
            async Task WaitForPlaybackAsync(CancellationToken checkToken)
            {
                if (waitForForeground is not null) await waitForForeground(checkToken);
                else while(foregroundBusy?.Invoke()==true)await Task.Delay(250,checkToken);
                checkToken.ThrowIfCancellationRequested();
            }
            void SaveResult(IEnumerable<LibraryQueueItem> recording,IReadOnlyList<LyricsCandidate> candidates,AutomaticLyricsChoice? selected,LyricsCandidate? albumFallback=null)
            {
                var representative=recording.First();
                if(!repository.IsCurrentLibraryMember(representative))return;
                var track=representative.Track;
                var saved=selected is {} best
                    ?repository.Save(track,best.Candidate.Content,best.Candidate.SourceLabel+" · 自动检查",false,best.Candidate.Instrumental,
                        providerJson:best.Candidate.RawJson,expectedLibrary:representative,preserveReliable:true)
                    :albumFallback is {} albumBest
                        ?repository.Save(track,albumBest.Content,albumBest.SourceLabel+" · 专辑位置核验",false,
                            providerJson:albumBest.RawJson,expectedLibrary:representative,onlyIfMissing:true)
                        :repository.SaveStaticFallback(track,candidates,representative,staged?.PreferredProvider);
                var binding=saved??repository.FindReadOnly(track);
                foreach(var item in recording)
                {
                    if(!repository.IsCurrentLibraryMember(item) || KeepLocalBinding(item,binding,selected?.Assessment.Reason))continue;
                    string reason=selected is null?LyricsLookupDiagnosis.Describe(item.Track,candidates)
                        :binding?.StaticFallback==true?"已保留静态歌词，可重新查找动态原词。":"本地自动缓存需重新验证";
                    repository.RecordLookupFailure(item.Track,reason,selected is null && LyricsLookupDiagnosis.Unavailable(candidates),
                        candidates.Count==0,expectedLibrary:item);
                }
                if(saved is {Manual:false} && (selected is not null || saved.StaticFallback || albumFallback is not null && QualityOf(saved,track)))Cached?.Invoke(track);
                if(selected?.Candidate.Instrumental==true)instrumental++;
                else if(selected is not null || albumFallback is not null && binding is {Manual:false} && QualityOf(binding,track))synced++;
                else if(LyricsLookupDiagnosis.Unavailable(candidates))errors++;
                else unavailable++;
            }
            bool KeepLocalBinding(LibraryQueueItem item,LyricsBinding? binding,string? detail=null)
            {
                if(binding?.Manual==true)
                    repository.SetLibraryState(item,"Manual","已保留手动锁定的歌词",binding.Instrumental?"Instrumental":"");
                else if(binding is not null && QualityOf(binding,item.Track))
                    repository.SetLibraryState(item,"Cached",detail??"已有通过检查的本地缓存",binding.Instrumental?"Instrumental":"Synced");
                else return false;
                return true;
            }
            void ReportProgress(bool fast=false)
            {
                if(Environment.TickCount64-lastProgress<500)return;
                Report(repository.GetLibraryProgress(fast?$"快速精确查词 · 本轮已处理 {processed} 首；播放查词优先"
                    :$"本轮已处理 {processed} 首；播放查词优先",true));
                lastProgress=Environment.TickCount64;
            }
        }
        catch(OperationCanceledException)
        {
            stopReason=token.IsCancellationRequested?"cancelled":"paused";
            Report(repository.GetLibraryProgress("已暂停，下次从本地记录继续",false));
        }
        finally
        {
            log?.Info("Prefetch",$"Run finished: processed={processed}, synced={synced}, instrumental={instrumental}, unavailable={unavailable}, errors={errors}, stopReason={stopReason}, elapsedMs={Environment.TickCount64-started}.");
        }
    }
    public static bool QualityOf(LyricsBinding binding,Track track)
    {
        if(binding.Plain && !binding.Instrumental)return false;
        if(!string.IsNullOrWhiteSpace(binding.ProviderJson))
        {
            try
            {
                using var json=System.Text.Json.JsonDocument.Parse(binding.ProviderJson);
                if(json.RootElement.TryGetProperty("provider",out var provider) && provider.GetString()=="Metadata")
                    return QualityOfMetadata(binding,TrackMetadata.FromAppleSession(track),json.RootElement);
                if(provider.ValueKind==System.Text.Json.JsonValueKind.String && provider.GetString()=="Apple Music")
                {
                    var saved=AppleOriginalProvenance.Validate(binding.ProviderJson,binding.Raw);
                    var expected=TrackMetadata.FromAppleSession(track);
                    return !binding.Instrumental && !binding.Plain && expected.Fingerprint==saved.Track.Fingerprint
                        && expected.DurationMs is { } duration && Math.Abs(duration-saved.Track.DurationMs!.Value)<=1000
                        && AutomaticLyricsMatcher.Assess(new(0,saved.Track,binding.Raw,null,false)).Accepted;
                }
                if(json.RootElement.TryGetProperty("Provider",out var community) &&
                    community.GetString() is "QqMusic" or "Kugou" or "Amll")
                    return System.Text.Json.JsonSerializer.Deserialize<CommunityOriginal>(binding.ProviderJson)
                        ?.Matches(binding,TrackMetadata.FromAppleSession(track))==true;
                var original=LrclibProvider.Parse(json.RootElement);
                if(json.RootElement.TryGetProperty("Provider",out var source) && source.GetString()=="NetEase")
                {
                    var saved=System.Text.Json.JsonSerializer.Deserialize<NetEaseOriginal>(binding.ProviderJson);
                    if(saved is null || saved.Track is not { Title: not null, Artist: not null, Album: not null }
                        || saved.Original!=binding.Raw || saved.Instrumental!=binding.Instrumental || binding.Plain)return false;
                    if(saved.Instrumental && !NetEaseRecording.IsConfirmedInstrumentalEvidence(saved.InstrumentalEvidence))return false;
                    var savedCandidate=NetEaseTranslationProvider.CatalogCandidate(saved.Id,saved.Track,saved.CatalogAlbumId,
                        saved.ReleaseEvidence,saved.SameAudioEvidence)
                        with{SyncedLyrics=saved.Instrumental?null:saved.Original,Instrumental=saved.Instrumental};
                if(saved.SameAudioEvidence?.Reference?.TrackAlias is not null)return false;
                if(saved.ReleaseEvidence?.TrackAlias is not null)
                    return !saved.Instrumental && saved.SameAudioEvidence is null && saved.ArtistAliasEvidence is null
                        && savedCandidate.CatalogMatch?.Confirms(track,savedCandidate)==true
                        && AutomaticLyricsMatcher.Assess(savedCandidate).Accepted;
                if(saved.SameAudioEvidence is not null && (savedCandidate.CatalogMatch is null || saved.Instrumental))return false;
                    if(saved.ReleaseEvidence?.PersonalLabel is not null &&
                        (savedCandidate.CatalogMatch is null || saved.Instrumental || saved.SameAudioEvidence is not null
                            || !PersonalLabelEvidence.Close(track,saved.Track) || !PersonalLabelEvidence.Close(track,saved.ReleaseEvidence.Published)))
                        return false;
                    if(saved.ReleaseEvidence is null && saved.SameAudioEvidence is null)
                        savedCandidate=LegacyNetEaseRelease.Attach(savedCandidate,saved.CatalogAlbumId);
                    return NetEaseTranslationProvider.RecordingMatches(track,savedCandidate,saved.ArtistAliasEvidence,saved.CatalogAlbumId)
                        && AutomaticLyricsMatcher.Assess(savedCandidate).Accepted;
                }
                if(original.Instrumental!=binding.Instrumental)return false;
                if(original.CatalogMatch is {} catalogMatch
                    && (!catalogMatch.Confirms(TrackMetadata.FromAppleSession(track),original) || original.Content!=binding.Raw))return false;
                if(!AutomaticLyricsMatcher.Assess(original).Accepted)return false;
                var candidate=original with{SyncedLyrics=binding.Plain?null:binding.Raw};
                return AutomaticLyricsMatcher.Select(track,[candidate]) is not null;
            }
            catch(Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException or InvalidDataException or System.Xml.XmlException){return false;}
        }
        return AutomaticLyricsMatcher.Assess(new(0,track,binding.Plain?null:binding.Raw,binding.Plain?binding.Raw:null,binding.Instrumental)).Accepted;
    }

    static bool QualityOfMetadata(LyricsBinding binding,Track track,System.Text.Json.JsonElement provenance)
    {
        if(!binding.Instrumental || binding.Plain || binding.Raw!=""
            || !provenance.TryGetProperty("kind",out var kind) || kind.GetString()!="ExplicitInstrumentalTitle"
            || !provenance.TryGetProperty("marker",out var markerValue) || markerValue.GetString() is not {} marker
            || !provenance.TryGetProperty("track",out var recording) || !recording.TryGetProperty("DurationMs",out _))
            return false;

        var saved=System.Text.Json.JsonSerializer.Deserialize<Track>(recording);
        return saved is { Title:not null, Artist:not null, Album:not null }
            && saved.Fingerprint==track.Fingerprint
            && (saved.DurationMs is null || track.DurationMs is {} duration && Math.Abs(duration-saved.DurationMs.Value)<=1000)
            && ExplicitInstrumentalMetadata.TryExtractExplicitMarker(saved.Title)==marker
            && ExplicitInstrumentalMetadata.TryExtractExplicitMarker(track.Title)==marker;
    }
}
