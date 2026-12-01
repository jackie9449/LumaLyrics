using System.Windows.Threading;
using System.IO;
using System.Net.Http;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using LumaLyrics.Windows;
namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator : IAsyncDisposable
{
    readonly Dispatcher dispatcher; readonly SettingsStore store;
    readonly ResilientLyricsProvider provider; readonly LrcParser parser = new();
    readonly ILyricsProvider manualProvider;
    readonly AppleOriginalLyricsReader appleOriginals=new();
    readonly LyricsRepository repository; readonly PlaybackClock clock = new();
    CancellationTokenSource? lookup; readonly RequestVersion requests=new(); bool disposed;
    readonly CancellationTokenSource lifetime=new();CancellationTokenSource? libraryCancellation;Task? libraryTask,libraryMonitor;
    Task? workspaceSuspendedPrefetch;
    internal ILyricsProvider? LibraryPrefetchProvider {get;set;}
    CancellationTokenSource? artworkCancellation;Task? artworkTask;
    volatile bool foregroundLookupActive;
    DateTimeOffset nextLookupRetry;
    long artworkRequestVersion;
    public LibraryProgress LibraryStatus {get;private set;}=new(0,0,0,0,false,"等待扫描本机 Apple Music 资料库");
    public ArtworkProgress ArtworkStatus {get;private set;}=new(0,0,0,0,0,false,"等待扫描封面");
    public AppSettings Settings { get; }
    public string DataRoot=>store.Root;
    internal AppLog Logger=>store.Logger;
    public GsmtcPlaybackSource Source { get; }
    public PlaybackSnapshot? Snapshot { get; private set; }
    public Track? ManualTrack { get; private set; }
    public Track? ActiveTrack => Snapshot?.Track ?? ManualTrack;
    public LyricsDocument? Document { get; private set; }
    public LyricsBinding? Binding { get; private set; }
    public IReadOnlyList<LyricsCandidate> Candidates { get; private set; } = [];
    public string LyricsStatus { get; private set; } = "播放后会自动查找歌词";
    public string AppleOriginalStatus {get;private set;}="只读取已展开的 Apple Music 动态歌词；不会自动打开原生窗口或面板。";
    public event Action? Updated;
    public event Action<byte[]?>? ArtworkChanged;
    internal event Action<DecodedArtwork>? DecodedArtworkChanged;
    public PlaybackCoordinator(Dispatcher dispatcher, SettingsStore store, AppSettings settings)
        : this(dispatcher,store,settings,null) { }
    internal PlaybackCoordinator(Dispatcher dispatcher, SettingsStore store, AppSettings settings,ILyricsProvider? manualProvider)
    {
        this.dispatcher = dispatcher; this.store = store; Settings = settings;
        provider = new(log:store.Logger);
        this.manualProvider=manualProvider??provider;
        repository = new(Path.Combine(store.Root,"lyrics.db")); Source = new(settings.PreferredSession);
        translations=new(store.Root);TranslationProgress=translations.Progress();StartTranslationInbox();
        LibraryStatus=repository.GetLibraryProgress(settings.AutoPrefetchLibrary?"准备继续后台预缓存":"后台预缓存已关闭");
        using(var artwork=new ArtworkCache(store.Root))ArtworkStatus=artwork.GetProgress();
        Source.Changed += QueueSnapshot;
        Source.Error += e => dispatcher.BeginInvoke(() => { store.Logger.Warn("Playback","Media session read or control failed"); LyricsStatus = e; Updated?.Invoke(); });
    }
    public async Task StartAsync()
    {
        try{await Source.StartAsync();}catch(Exception e){store.Logger.Error("Playback","Could not connect to media sessions",e);LyricsStatus="播放连接暂不可用，资料库仍可后台预缓存";Updated?.Invoke();}
        if(Settings.OnlineLookup&&Settings.AutoPrefetchLibrary)File.Delete(LibraryPrefetcher.PausePath(Path.Combine(store.Root,"lyrics.db")));StartLibraryPrefetch();
        libraryMonitor=Task.Run(async()=>
        {
            try
            {
                var nextScan=DateTimeOffset.UtcNow.AddMinutes(5);using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
                while(await timer.WaitForNextTickAsync(lifetime.Token))await dispatcher.InvokeAsync(()=>
                {
                    RefreshExternalProgress();if(DateTimeOffset.UtcNow>=nextScan){nextScan=DateTimeOffset.UtcNow.AddMinutes(5);StartLibraryPrefetch();}
                });
            }
            catch(OperationCanceledException){}
        },lifetime.Token);
    }
    public void StartLibraryPrefetch()
    {
        if(disposed||!Settings.OnlineLookup||!Settings.AutoPrefetchLibrary)return;
        var path=Settings.LibraryPath??AppleMusicLibraryReader.Discover();
        if(path is null){LibraryStatus=new(0,0,0,0,false,"未找到本机资料库，可在资料库窗口选择 Library.musicdb");Updated?.Invoke();return;}
        if(!WorkspaceBusy && libraryTask is not {IsCompleted:false})StartLyricsPrefetch(path);
        if(artworkTask is not {IsCompleted:false})StartArtworkPrefetch(path);
    }
    void StartLyricsPrefetch(string path)
    {
        libraryCancellation?.Dispose();libraryCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=libraryCancellation.Token;
        var prefetcher=new LibraryPrefetcher(Path.Combine(store.Root,"lyrics.db"),LibraryPrefetchProvider??provider,()=>foregroundLookupActive,log:store.Logger);
        prefetcher.Progress+=progress=>{if(!disposed)dispatcher.BeginInvoke(()=>{LibraryStatus=progress;Updated?.Invoke();});};
        prefetcher.Cached+=track=>{if(!disposed)_=dispatcher.BeginInvoke(()=>{if(disposed)return;InvalidateWorkspace();if(Snapshot is { } s && TrackMetadata.FromAppleSession(s.Track).Fingerprint==track.Fingerprint && Binding?.Manual!=true){var b=repository.Find(s.Track);if(b is not null && b.Id!=Binding?.Id)Apply(b);}});};
        libraryTask=Task.Run(async()=>{try{await prefetcher.RunAsync(path,token);}catch(Exception e){if(!disposed)_=dispatcher.BeginInvoke(()=>{LibraryStatus=LibraryStatus with{Running=false,Message="资料库扫描失败："+e.Message};Updated?.Invoke();});}},token);
    }
    internal async Task<bool> SuspendLyricsPrefetchForWorkspaceAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(libraryTask is not {IsCompleted:false} running)return false;
        workspaceSuspendedPrefetch=running;
        libraryCancellation?.Cancel();
        try{await running.WaitAsync(token);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){}
        token.ThrowIfCancellationRequested();
        return true;
    }
    async Task ResumeLyricsPrefetchAfterWorkspaceAsync(Task workspace)
    {
        try{await workspace.ConfigureAwait(false);}
        finally
        {
            if(!disposed && workspaceSuspendedPrefetch is {} suspended)
            {
                // The workspace may have been canceled while the old worker was releasing its lease.
                try{await suspended.ConfigureAwait(false);}catch(OperationCanceledException){}
                if(!disposed)_=dispatcher.BeginInvoke(()=>
                {
                    if(disposed || WorkspaceBusy || workspaceSuspendedPrefetch!=suspended)return;
                    workspaceSuspendedPrefetch=null;
                    if(Settings.OnlineLookup && Settings.AutoPrefetchLibrary
                        && !File.Exists(LibraryPrefetcher.PausePath(Path.Combine(store.Root,"lyrics.db"))))StartLibraryPrefetch();
                });
            }
        }
    }
    void StartArtworkPrefetch(string path)
    {
        artworkCancellation?.Dispose();artworkCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=artworkCancellation.Token;
        artworkTask=Task.Run(async()=>
        {
            using var worker=new LibraryArtworkImporter(store.Root);
            worker.Progress+=progress=>{if(!disposed)_=dispatcher.BeginInvoke(()=>{ArtworkStatus=progress;Updated?.Invoke();});};
            worker.Cached+=track=>{if(!disposed)_=dispatcher.BeginInvoke(()=>
            {
                if(disposed || Snapshot is not { } s)return;var current=TrackMetadata.FromAppleSession(s.Track);
                if(current.Fingerprint==track.Fingerprint || current.Album.Length>0 && MatchRules.Normalize(current.Artist)==MatchRules.Normalize(track.Artist) && MatchRules.Normalize(current.Album)==MatchRules.Normalize(track.Album))_=LoadArtworkAsync(s);
            });};
            try{await worker.RunAsync(path,token);}
            catch(Exception e){if(!disposed)_=dispatcher.BeginInvoke(()=>{ArtworkStatus=ArtworkStatus with{Running=false,Message="封面扫描失败："+e.Message};Updated?.Invoke();});}
        },token);
    }
    void RefreshExternalProgress()
    {
        if(disposed)return;
        try
        {
            var path=LibraryPrefetcher.ProgressPath(Path.Combine(store.Root,"lyrics.db"));if(!WorkspaceBusy && libraryTask is not {IsCompleted:false} && File.Exists(path))LibraryStatus=(System.Text.Json.JsonSerializer.Deserialize<LibraryProgress>(File.ReadAllText(path))??LibraryStatus) with{Running=LibraryPrefetcher.IsRunning(Path.Combine(store.Root,"lyrics.db"))};
            path=LibraryArtworkImporter.ProgressPath(store.Root);if(artworkTask is not {IsCompleted:false} && File.Exists(path))ArtworkStatus=(System.Text.Json.JsonSerializer.Deserialize<ArtworkProgress>(File.ReadAllText(path))??ArtworkStatus) with{Running=LibraryArtworkImporter.IsRunning(store.Root)};
            RefreshTranslationProgress();
            RefreshCachedOriginal();
            RefreshTranslation();
            Updated?.Invoke();
        }
        catch(IOException){}catch(System.Text.Json.JsonException){}
    }
    void RefreshCachedOriginal()
    {
        if((Binding is null || Binding.StaticFallback) && ActiveTrack is {} active
            && repository.FindReadOnly(active) is {} imported && imported.Id!=Binding?.Id
            && (imported.Manual || imported.StaticFallback || LibraryPrefetcher.QualityOf(imported,active)))Apply(imported);
    }
    public void PauseLibraryPrefetch(){File.WriteAllText(LibraryPrefetcher.PausePath(Path.Combine(store.Root,"lyrics.db")),"");libraryCancellation?.Cancel();artworkCancellation?.Cancel();}
    public async Task ResumeLibraryPrefetchAsync(bool retryDeferred=false)
    {
        if(libraryCancellation?.IsCancellationRequested==true && libraryTask is not null){try{await libraryTask;}catch(OperationCanceledException){}}
        if(artworkCancellation?.IsCancellationRequested==true && artworkTask is not null){try{await artworkTask;}catch(OperationCanceledException){}}
        if(retryDeferred){repository.ResetLibraryRetries();using var artwork=new ArtworkCache(store.Root);artwork.ResetRetries();}
        File.Delete(LibraryPrefetcher.PausePath(Path.Combine(store.Root,"lyrics.db")));
        if(!disposed)StartLibraryPrefetch();
    }
    public double? Position => clock.PositionMs;
    public PositionQuality Quality => clock.Quality;
    void QueueSnapshot(PlaybackSnapshot? snapshot)=>dispatcher.BeginInvoke(()=>Receive(snapshot));
    void Receive(PlaybackSnapshot? s)
    {
        if (disposed) return;
        var old = Snapshot;
        bool changed = old?.SessionId != s?.SessionId || old?.Generation != s?.Generation || old?.Revision != s?.Revision;
        bool durationArrived = s?.Track.DurationMs is not null && (old?.Track.DurationMs is null || Math.Abs((old.Track.DurationMs ?? 0) - s.Track.DurationMs.Value) > 5000);
        Snapshot = s; clock.Update(s);
        if (changed)
        {
            foregroundLookupActive=false;
            lookup?.Cancel(); requests.Next(); Document = null; Binding = null; Candidates = [];Translation=null;
            LyricsStatus = s is null ? "等待 Apple Music；也可以手动查找和导入" : "正在查找歌词…";
            Interlocked.Increment(ref artworkRequestVersion);
            PublishArtwork(null,DecodedArtwork.Empty);
            if (s is not null) { _ = LookupAsync(false); _ = LoadArtworkAsync(s); }
        }
        else if (durationArrived && s is not null && Binding is null) _ = LookupAsync(false);
        else if(s is not null && (Binding is null || Binding.StaticFallback) && Settings.OnlineLookup && !foregroundLookupActive && DateTimeOffset.UtcNow>=nextLookupRetry)_=LookupAsync(false);
        Updated?.Invoke();
    }
    async Task LoadArtworkAsync(PlaybackSnapshot expected)
    {
        var serial=Interlocked.Increment(ref artworkRequestVersion);
        try
        {
            var token=lifetime.Token;
            var cached=await Task.Run(()=>{using var artwork=new ArtworkCache(store.Root);return artwork.Find(expected.Track);},token);
            byte[]? bytes=cached?.Bytes;
            if(cached?.HighResolution!=true)
            {
                var session=await Source.GetArtworkAsync();
                if(session is not null)
                {
                    try{var size=ImageDimensions.Read(session);if(cached is null || (long)size.Width*size.Height>(long)cached.Width*cached.Height)bytes=session;}
                    catch(InvalidDataException){if(cached is null)bytes=session;}
                }
            }
            var decoded=await DecodeArtworkAsync(bytes,token);
            await dispatcher.InvokeAsync(()=>
            {
                if(disposed || serial!=artworkRequestVersion || Snapshot?.SessionId!=expected.SessionId || Snapshot.Generation!=expected.Generation || Snapshot.Revision!=expected.Revision)return;
                PublishArtwork(bytes,decoded);
            });
        }
        catch(OperationCanceledException){}
        catch (Exception e) { store.Logger.Warn("Artwork","Could not load playback artwork",e); }
    }
    async Task LoadManualArtworkAsync(Track expected)
    {
        var serial=Interlocked.Increment(ref artworkRequestVersion);
        try
        {
            var token=lifetime.Token;
            var cached=await Task.Run(()=>{using var artwork=new ArtworkCache(store.Root);return artwork.Find(expected);},token);
            var bytes=cached?.Bytes;
            var decoded=await DecodeArtworkAsync(bytes,token);
            await dispatcher.InvokeAsync(()=>
            {
                if(disposed || serial!=artworkRequestVersion || Snapshot is not null || ManualTrack!=expected)return;
                PublishArtwork(bytes,decoded);
            });
        }
        catch(OperationCanceledException){}
        catch(Exception e){store.Logger.Warn("Artwork","Could not load artwork for manual selection",e);}
    }
    Task<DecodedArtwork> DecodeArtworkAsync(byte[]? bytes,CancellationToken token)=>
        Task.Run(()=>DecodedArtwork.Decode(bytes,(message,ex)=>store.Logger.Warn("Artwork",message,ex)),token);
    void PublishArtwork(byte[]? bytes,DecodedArtwork decoded)
    {
        DecodedArtworkChanged?.Invoke(decoded);
        ArtworkChanged?.Invoke(bytes);
    }
    public Task RefreshArtworkAsync()=>Snapshot is { } s?LoadArtworkAsync(s):ManualTrack is { } track?LoadManualArtworkAsync(track):Task.CompletedTask;
    void SetManualTrack(Track track)
    {
        ManualTrack=track;
        PublishArtwork(null,DecodedArtwork.Empty);
        _=LoadManualArtworkAsync(track);
    }
    public async Task LookupAsync(bool force)
    {
        nextLookupRetry=DateTimeOffset.UtcNow.AddMinutes(1);
        foregroundLookupActive=false;
        lookup?.Cancel(); lookup?.Dispose(); lookup = new(); var token = lookup.Token;
        var serial = requests.Next(); var s = Snapshot;
        if (s is null || string.IsNullOrWhiteSpace(s.Track.Title)) return;
        bool Current() => !disposed && !token.IsCancellationRequested && requests.IsCurrent(serial) && Snapshot?.SessionId==s.SessionId && Snapshot?.Generation == s.Generation && Snapshot?.Revision == s.Revision && Source.Latest is { } latest && latest.SessionId==s.SessionId && latest.Generation==s.Generation && latest.Revision==s.Revision;
        try
        {
            var cached=repository.Find(s.Track);
            if(cached is {Manual:true}){AppleOriginalStatus="已保留当前歌曲的手动歌词绑定。";Apply(cached);return;}
            if(!force && cached is not null && LibraryPrefetcher.QualityOf(cached,s.Track)){Apply(cached);return;}
            if(cached?.StaticFallback==true && cached.Id!=Binding?.Id)Apply(cached);
            foregroundLookupActive=true;
            if(Settings.AppleMusicOriginalLyrics)
            {
                AppleOriginalStatus="正在检查 Apple Music 已加载的原词…";Updated?.Invoke();
                var native=await appleOriginals.ReadAsync(s,()=>Source.Latest,token);
                if(!Current())return;
                if(native is not null)
                {
                    AppleOriginalStatus="已取得 Apple Music 原词，录音、文字及时间范围检查通过。";
                    Apply(repository.Save(s.Track,native.Lyrics.Lrc,"Apple Music · 本机 TTML · 自动检查",false,providerJson:native.Provenance));return;
                }
                AppleOriginalStatus="当前未取得可核对的 TTML。可在 Apple Music 展开动态歌词后重新查词；自动读取不会弹出窗口。";
            }
            if (!Settings.OnlineLookup) { if(Binding?.StaticFallback!=true)LyricsStatus = "未取得可核对的本机原词；联网查词已关闭，可导入本地歌词"; Updated?.Invoke(); return; }
            if (!force && repository.HasFailure(s.Track)) { if(Binding?.StaticFallback!=true)LyricsStatus = "暂未找到可靠歌词，后台稍后自动重试"; Updated?.Invoke(); return; }
            if(Binding?.StaticFallback!=true)LyricsStatus = "正在查找歌词…";
            Updated?.Invoke();
            foregroundLookupActive=true;
            await Task.Delay(300,token);
            var results = await provider.LookupAsync(s.Track,token,bypassSessionCache:force);
            if (!Current() || !Settings.OnlineLookup) return;
            ApplyAutomaticLookupResult(s.Track,results);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (Current()) { var reason=e is LyricsProviderException ? e.Message : "歌词加载失败，可重试或导入";if(Binding?.StaticFallback!=true)LyricsStatus=reason; if(e is LyricsProviderException or HttpRequestException)repository.RecordLookupFailure(s.Track,reason,true,false);store.Logger.Error("Lyrics","Foreground lyric lookup failed",e); Updated?.Invoke(); } }
        finally{if(requests.IsCurrent(serial))foregroundLookupActive=false;}
    }
    internal void ApplyAutomaticLookupResult(Track track,IReadOnlyList<LyricsCandidate> results)
    {
        Candidates = results.OrderByDescending(c => MatchRules.Score(track,c).Score).ToArray();
        var selection = AutomaticLyricsMatcher.Select(track,Candidates) ?? ExplicitInstrumentalMetadata.TryConfirm(track,Candidates);
        if (selection is not null)
        {
            var best=selection.Candidate;
            if(best.ProviderName!="Metadata")
            {
                // Preserve the complete provider response locally, separately from parsed lyrics.
                var dir = Path.Combine(store.Root,"cache","responses"); Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,(best.ProviderName=="NetEase"?"netease-":"lrclib-")+best.Id+".json"),best.RawJson);
            }
            Apply(repository.Save(track,best.Content,best.SourceLabel+" · 自动检查",false,best.Instrumental,providerJson:best.RawJson));
            return;
        }
        var fallback=repository.SaveStaticFallback(track,Candidates);
        bool partial=LyricsLookupDiagnosis.Unavailable(results);
        var reason=LyricsLookupDiagnosis.Describe(track,results);
        repository.RecordLookupFailure(track,reason,partial,results.Count==0,!partial);
        if(fallback is not null && fallback.Id!=Binding?.Id){Apply(fallback);return;}
        RefreshCachedOriginal();
        if(Binding?.StaticFallback!=true)LyricsStatus=reason;
        Updated?.Invoke();
    }
    void Apply(LyricsBinding binding)
    {
        InvalidateWorkspace();
        if((binding.StaticFallback || Binding?.StaticFallback==true) && binding.Id!=Binding?.Id)WorkspaceResultsRevision++;
        Binding = binding; Document = parser.Parse(binding.Raw,binding.Plain) with { Instrumental = binding.Instrumental };
        RefreshTranslation();
        LyricsStatus = binding.Instrumental ? "纯音乐" : $"{(Document.IsSynced ? "逐行歌词" : "静态歌词")} · {binding.DisplaySource}{(binding.Manual ? " · 已锁定绑定" : "")}";
        Updated?.Invoke();
    }
    public void Import(Track target, string raw, string source, bool plain)
    {
        lookup?.Cancel(); requests.Next();foregroundLookupActive=false;
        var b = repository.Save(target,raw,source,true,plain:plain);
        if (Snapshot is null) SetManualTrack(target);
        if (ActiveTrack?.Fingerprint == target.Fingerprint) Apply(b);
    }
    public void SelectCandidate(Track target,LyricsCandidate candidate)
    {
        lookup?.Cancel(); requests.Next();foregroundLookupActive=false;
        var dir = Path.Combine(store.Root,"cache","responses"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir,(candidate.ProviderName=="NetEase"?"netease-":"lrclib-")+candidate.Id+".json"),candidate.RawJson);
        var b = repository.Save(target,candidate.Content,candidate.SourceLabel,true,candidate.Instrumental,providerJson:candidate.RawJson);
        if (Snapshot is null) SetManualTrack(target);
        if (ActiveTrack?.Fingerprint == target.Fingerprint) Apply(b);
    }
    public void SetOffset(double ms)
    {
        if (Binding is null) return; ms = Math.Clamp(ms,-30000,30000); repository.SetOffset(Binding.Id,ms); Binding = Binding with { OffsetMs=ms }; Updated?.Invoke();
    }
    public async Task RestoreAutoAsync() { if (Snapshot is null) return; repository.RestoreAutomatic(Snapshot.Track); Binding=null; Document=null; await LookupAsync(true); }
    public async Task<IReadOnlyList<LyricsCandidate>?> LookupManualAsync(Track track,CancellationToken cancellationToken=default)
    {
        lookup?.Cancel();lookup?.Dispose();lookup=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,lifetime.Token);
        var token=lookup.Token;var serial=requests.Next();foregroundLookupActive=true;
        try
        {
            var results=await ReadManualCandidatesAsync(track,token);
            if(token.IsCancellationRequested || disposed || !requests.IsCurrent(serial))return null;
            if(Snapshot is null)SetManualTrack(track);
            Candidates=results;
            LyricsStatus=ManualCandidateStatus(results);
            Updated?.Invoke();return results;
        }
        catch(OperationCanceledException) { return null; }
        catch(Exception e) { if(!token.IsCancellationRequested && requests.IsCurrent(serial) && !disposed){LyricsStatus=e.Message;Updated?.Invoke();}return null; }
        finally{if(requests.IsCurrent(serial))foregroundLookupActive=false;}
    }
    public void ClearCache()
    {
        provider.ClearSessionCache();
        repository.ClearNetworkCache();var dir=Path.Combine(store.Root,"cache","responses");if(Directory.Exists(dir))foreach(var f in Directory.GetFiles(dir))File.Delete(f);
        LyricsStatus="查词响应缓存已清理，个人歌词与封面已保留";Updated?.Invoke();
    }
    public void SaveSettings() => store.Save(Settings);
    public void SetVerboseDiagnostics(bool enabled)
    {
        Settings.VerboseDiagnostics = enabled;
        store.Logger.VerboseEnabled = enabled;
        SaveSettings();
        store.Logger.Info("Diagnostics", $"Verbose diagnostics {(enabled ? "enabled" : "disabled")}");
    }
    public void SettingsChanged()
    {
        if(!Settings.OnlineLookup){lookup?.Cancel();requests.Next();foregroundLookupActive=false;if(Binding is null)LyricsStatus="联网查词已关闭，可导入本地歌词";}
        if(!Settings.OnlineLookup){PauseTranslationPreparation();PauseWorkspace();}
        if(!Settings.OnlineLookup||!Settings.AutoPrefetchLibrary)PauseLibraryPrefetch();else _=ResumeLibraryPrefetchAsync();
        Updated?.Invoke();
    }
    public async Task ReconnectAsync()
    {
        clock.Invalidate();
        try{await Source.ReconnectAsync();}
        catch(Exception e){store.Logger.Warn("Playback","Could not reconnect to the media session",e);LyricsStatus="重新连接失败，请确认 Apple Music 已打开";Updated?.Invoke();}
    }
    public void Resume() => _ = ReconnectAsync();
    public async ValueTask DisposeAsync()
    {
        disposed=true;lookup?.Cancel();PauseLibraryPrefetch();translationCancellation?.Cancel();lifetime.Cancel();await StopOfflineAsync();await Source.DisposeAsync();
        if(libraryTask is not null){try{await libraryTask;}catch(OperationCanceledException){}}
        if(artworkTask is not null){try{await artworkTask;}catch(OperationCanceledException){}}
        if(libraryMonitor is not null){try{await libraryMonitor;}catch(OperationCanceledException){}}
        if(translationTask is not null){try{await translationTask;}catch(OperationCanceledException){}}
        if(translationActivated is not null)System.Windows.Application.Current.Activated-=translationActivated;
        if(translationInbox is not null)await translationInbox.DisposeAsync();
        if(translationInboxTask is not null)await translationInboxTask;
        if(workspaceOperation is not null){try{await workspaceOperation;}catch(OperationCanceledException){}}
        workspaceCancellation?.Dispose();translations.Dispose();translationCancellation?.Dispose();
        // Let a canceled HTTP continuation finish before disposing its semaphore.
        provider.Dispose();repository.Dispose();libraryCancellation?.Dispose();artworkCancellation?.Dispose();lifetime.Dispose();store.Save(Settings);
    }
}
