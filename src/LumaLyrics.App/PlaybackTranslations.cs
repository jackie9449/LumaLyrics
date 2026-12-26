using System.IO;
using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator
{
    readonly TranslationRepository translations;
    CancellationTokenSource? translationCancellation;volatile Task? translationTask;
    LyricsDocument? cachedHashDoc,cachedChineseDoc;
    string? cachedHash;
    bool cachedChinese;
    public ChineseTranslation? Translation {get;private set;}
    public string TranslationStatus {get;private set;}="播放有原词的歌曲后显示译文来源。";
    public TranslationProgress TranslationProgress {get;private set;}=new(0,0,0,0,0,0,0,0,0,false,"尚未准备中文译文。");
    string DocumentHash(LyricsDocument document)
    {
        if(ReferenceEquals(cachedHashDoc,document))return cachedHash!;
        cachedHash=TranslationAlignment.Hash(document.Raw);
        cachedHashDoc=document;
        return cachedHash;
    }
    bool IsDocumentChinese(LyricsDocument document)
    {
        if(ReferenceEquals(cachedChineseDoc,document))return cachedChinese;
        cachedChinese=TranslationAlignment.IsChinese(string.Join("\n",document.Groups.Select(g=>g.Text).Where(TranslationAlignment.IsLyricText)));
        cachedChineseDoc=document;
        return cachedChinese;
    }
    public void RefreshTranslation()
    {
        ChineseTranslation? next=null;
        try{if(ActiveTrack is { } track && Document is {IsSynced:true,Instrumental:false} doc)next=translations.Find(track,doc,DocumentHash(doc));}
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or Microsoft.Data.Sqlite.SqliteException){store.Logger.Warn("Translation","Could not read the saved translation",e);}
        if((next is null)!=(Translation is null) || next is not null && Translation is { } current &&
            (next.SourceHash!=current.SourceHash || next.Source!=current.Source || next.SourceUrl!=current.SourceUrl ||
             next.Review!=current.Review || next.Draft!=current.Draft || next.PreparedUtc!=current.PreparedUtc ||
             !next.Lines.SequenceEqual(current.Lines)))
        {
            Translation=next;
            InvalidateWorkspace();
        }
        TranslationStatus=Document?.Instrumental==true?"纯音乐，无需译文。":Translation is { } translation?$"{translation.Source}\n{(translation.Draft&&!OfflineTranslationWorkflow.IsMachine(translation)?$"AI 生成 · 已准备 {translation.Lines.Count} 行":translation.Review)}":Document is not {IsSynced:true} synced?"请先取得与歌曲版本一致的动态原词。":IsDocumentChinese(synced)?"原词以中文为主。":"暂无与当前原词完整对应的中文译文，保持留空。";
    }
    static TranslationProgress ReadTranslationSummary(string root,string message,bool running)
    {
        using var reader=new TranslationRepository(root,readOnly:true);
        return reader.Progress(message,running);
    }
    public void SetTranslationVisibility(bool enabled)
    {
        Settings.ShowChineseTranslation=enabled;
        SaveSettings();
        RefreshTranslation();
        if(enabled) ScheduleCurrentTranslation();
        else CancelPlaybackTranslation();
        Updated?.Invoke();
    }
    public void SetChineseScript(string mode)
    {Settings.ChineseScript=ChineseScriptDisplay.Normalize(mode);SaveSettings();Updated?.Invoke();}
    public async Task StartTranslationPreparationAsync(bool retry=false)
    {
        if(disposed)return;
        if(!Settings.OnlineLookup || isolated && !injectedService){TranslationProgress=TranslationProgress with{Message="请在常规设置中开启联网查词，已有译文可离线显示。"};Updated?.Invoke();return;}
        // Running workers publish their own updates; the monitor observes external workers.
        if(translationTask is {IsCompleted:false} || TranslationPreparation.IsRunning(store.Root))return;
        var sourcePath=Settings.LibraryPath;
        var path=Settings.LibraryPath??AppleMusicLibraryReader.Discover();
        if(path is null){TranslationProgress=TranslationProgress with{Message="未找到 Apple Music 资料库，请先在资料库窗口选择。"};Updated?.Invoke();return;}
        translationCancellation?.Dispose();translationCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=translationCancellation.Token;
        File.Delete(TranslationPreparation.PausePath(store.Root));
        TranslationProgress=TranslationProgress with{Running=true,Message="正在读取资料库，准备逐行中文译文…"};Updated?.Invoke();
        translationTask=Task.Run(async()=>
        {
            var worker=new TranslationPreparation(store.Root,provider,communityTranslation,
                (track,ct)=>TryPreferenceAsync(track,true,()=>Settings.LibraryPath==sourcePath,ct),albumOps.InnerDbGate);
            worker.Progress+=p=>{if(!disposed)_=dispatcher.BeginInvoke(()=>{TranslationProgress=p;RefreshCachedOriginal(false);RefreshTranslation();Updated?.Invoke();});};
            try{await worker.RunAsync(path,token,retry:retry);}
            catch(OperationCanceledException){}
            catch(Exception e){if(!disposed)_=dispatcher.BeginInvoke(()=>{TranslationProgress=TranslationProgress with{Running=false,Message="译文准备中断："+e.Message};Updated?.Invoke();});}
        },token);
        await Task.Yield();
    }
    public void PauseTranslationPreparation()
    {
        if(translationTask is not {IsCompleted:false} && !TranslationPreparation.IsRunning(store.Root))return;
        File.WriteAllText(TranslationPreparation.PausePath(store.Root),"");
        translationCancellation?.Cancel();TranslationProgress=TranslationProgress with{Message="正在暂停，已准备的译文保留在个人目录。"};Updated?.Invoke();
    }
    public void ImportChineseTranslation(string raw)
    {
        if(ActiveTrack is not { } track || Document is not {IsSynced:true,Instrumental:false} doc)throw new InvalidDataException("请先为当前歌曲准备动态原词。");
        var translated=parser.Parse(raw);var result=TranslationAlignment.Align(doc,doc,translated,"个人导入的中文译文","manual");
        if(result is null)throw new InvalidDataException("请导入与当前原词时间点逐行对应的中文 LRC。行数、对应或内容检查未通过，原有译文已保留。");
        var expected=translations.FindActive(track,doc)?.Revision;
        var bindingId=Binding?.Id ?? throw new InvalidDataException("当前原词已变化。");
        if(!albumOps.RunIndividualSync(()=>translations.SaveManualSelectionChecked(track,doc,
            result with{Review="个人导入 · 逐行对应已检查 · 语义由导入者确认"},expected,null,bindingId),
            saved=>saved ? [new(track,false,result.SourceHash)] : []))
            throw new InvalidDataException("原词或译文已变化，未导入。");
        RefreshAfterCommit(track);
    }

    long latestSerial;
    long NextRequest() => latestSerial=requests.Next();
    CancellationTokenSource? playbackTranslation;
    (string Fingerprint,string Hash,long Serial)? scheduled;
    bool IsVerificationSnapshot => Snapshot?.SessionId=="original-translation-fixture" ||
        Environment.GetCommandLineArgs().Contains("--verify-ui") && !injectedService;

    void CancelPlaybackTranslation()
    {
        scheduled=null;
        playbackTranslation?.Cancel();
        playbackTranslation=null;
    }

    void ScheduleCurrentTranslation()
    {
        if(ActiveTrack is {} track)
            _=SchedulePlaybackTranslationAsync(track,Document,latestSerial,null,lifetime.Token);
    }

    Task SchedulePlaybackTranslationAsync(Track track,LyricsDocument? doc,long serial,
        IReadOnlyList<TranslationCandidate>? previousLookup,CancellationToken token)
    {
        if(disposed || IsVerificationSnapshot || isolated && !injectedService || token.IsCancellationRequested ||
            !Settings.OnlineLookup || !Settings.ShowChineseTranslation || !requests.IsCurrent(serial) ||
            doc is not { IsSynced:true, Instrumental:false } || !CommunityTranslationLookup.CanTranslate(doc) ||
            Binding is not {} binding || ActiveTrack!=track) return Task.CompletedTask;
        var key=(track.Fingerprint,Hash:DocumentHash(doc),serial);
        if(scheduled==key)return Task.CompletedTask;
        try
        {
            if(IsUsableTranslation(translations.FindActive(track,doc)))return Task.CompletedTask;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn("DesktopLyrics","Could not check current translation",e);
            return Task.CompletedTask;
        }
        CancelPlaybackTranslation();
        scheduled=key;
        var cancellation=playbackTranslation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var expected=Snapshot;
        var ct=cancellation.Token;
        bool Current() => !disposed && !ct.IsCancellationRequested && Settings.OnlineLookup &&
            Settings.ShowChineseTranslation && requests.IsCurrent(serial) && Binding?.Id==binding.Id &&
            ActiveTrack==track && (expected==null || Source.Latest is {} latest && latest.SessionId==expected.SessionId &&
                latest.Generation==expected.Generation && latest.Revision==expected.Revision);
        return TrackWork(PrepareAsync());

        async Task PrepareAsync()
        {
            using var foreground=EnterForegroundLookup();
            try
            {
                var replaced=await Task.Run(async () =>
                {
                    if(!Current())return false;
                    if(await TryPreferenceAsync(track,true,Current,ct))return true;
                    if(!Current() || albumOps.HasPendingOverrideProtection)return false;
                    using var lyrics=new LyricsRepository(LyricsPath,true);
                    using var tr=new TranslationRepository(DataRoot);
                    if(lyrics.FindReadOnly(track)?.Id!=binding.Id)return false;
                    var result=await communityTranslation.PrepareAsync(lyrics,tr,track,doc,key.Hash,
                        previousLookup,true,ct,dbGate:albumOps.InnerDbGate);
                    return result.OriginalReplaced;
                },ct);
                if(!Current())return;
                if(replaced && repository.FindReadOnly(track) is {} fresh) Apply(fresh,false);
                RefreshTranslation();
                Updated?.Invoke();
            }
            catch(OperationCanceledException) { }
            catch(Exception ex)
            {
                if(playbackTranslation==cancellation)scheduled=null;
                Logger.Warn("DesktopLyrics","Playback translation lookup failed",ex);
            }
            finally
            {
                if(playbackTranslation==cancellation)playbackTranslation=null;
                cancellation.Dispose();
            }
        }
    }

    internal async Task<ManualTranslationSearch> SearchManualTranslationsAsync(Track track,string? queryOverride,
        CommunityTranslationSource? sourceFilter,CancellationToken token,LibraryPreparationTarget? target=null)
    {
        if(!Settings.OnlineLookup || isolated && !injectedService)throw new InvalidOperationException("请先开启联网查词。");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        using var foreground=EnterForegroundLookup();
        var doc=target==null && ActiveTrack==track ? Document : null;
        var hash=target?.SourceHash ?? (doc==null ? null : DocumentHash(doc));
        var search=await TrackWork(Task.Run(async () =>
        {
            if(target!=null) LibrarySongActions.Check(DataRoot,target);
            return await communityTranslation.SearchManualAsync(track,doc,hash,queryOverride,sourceFilter,linked.Token);
        },linked.Token));
        linked.Token.ThrowIfCancellationRequested();
        if(target!=null && (target.Track!=track || target.BindingId!=search.Binding.Id ||
            target.ExpectedTranslationRevision!=search.ExpectedRevision))throw new InvalidDataException("资料已变化，请刷新后重试。");
        return search;
    }

    internal Task ApplyManualTranslationAsync(ManualTranslationSearch search,CommunityTranslationCandidate candidate,
        CancellationToken token=default,LibraryPreparationTarget? target=null)
    {
        if(!search.Results.Candidates.Contains(candidate))throw new InvalidDataException("候选已失效，请重新搜索。");
        return CommitManualAsync(search,target,false,candidate.Translation.SourceHash,(repo,member)=>
            repo.SaveManualSelectionChecked(search.Track,search.Original,candidate.Translation,search.ExpectedRevision,
                member,search.Binding.Id),token);
    }

    internal Task ApplyManualPairedTranslationAsync(ManualTranslationSearch search,CommunityPairedTranslationCandidate candidate,
        CancellationToken token=default,LibraryPreparationTarget? target=null)
    {
        if(search.BlockReason(candidate) is {} reason)throw new InvalidDataException(reason);
        return CommitManualAsync(search,target,true,candidate.Translation.SourceHash,(repo,member)=>
            repo.SaveManualPair(search.Track,search.Snapshot,search.ExpectedRevision,candidate.OriginalRaw,
                candidate.OriginalSourceLabel,candidate.OriginalProviderJson,candidate.Translation,
                search.Targets[candidate].ExpectedRevision,token,member,search.Binding.Id),token);
    }

    async Task CommitManualAsync(ManualTranslationSearch search,LibraryPreparationTarget? target,bool paired,string hash,
        Func<TranslationRepository,LibraryQueueItem?,bool> commit,CancellationToken token)
    {
        if(target!=null && (target.Track!=search.Track || target.BindingId!=search.Binding.Id ||
            target.SourceHash!=search.Snapshot.RawHash || target.ExpectedTranslationRevision!=search.ExpectedRevision))
            throw new InvalidDataException("资料已变化，请刷新后重试。");
        if(target==null && (ActiveTrack!=search.Track || Binding?.Id!=search.Binding.Id))
            throw new InvalidDataException("当前曲目已变化，请重新搜索。");
        var saved=await TrackWork(albumOps.RunIndividualAsync(ct=>
        {
            ct.ThrowIfCancellationRequested();
            using var repo=new TranslationRepository(DataRoot);
            return Task.FromResult(commit(repo,target==null ? null : Member(target)));
        },ok=>ok ? [new(search.Track,paired,hash)] : [],token));
        if(!saved)throw new InvalidDataException("原词或译文已变化，请重新搜索。");
        RefreshAfterCommit(search.Track);
    }
}
