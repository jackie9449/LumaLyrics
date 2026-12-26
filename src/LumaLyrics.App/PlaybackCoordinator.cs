using System.Windows.Threading;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using LumaLyrics.Windows;
using Microsoft.Data.Sqlite;
namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator : IAsyncDisposable
{
    readonly Dispatcher dispatcher; readonly SettingsStore store;
    readonly ResilientLyricsProvider provider; readonly LrcParser parser = new();
    readonly ILyricsProvider manualProvider;
    readonly AppleOriginalLyricsReader appleOriginals=new();
    readonly LyricsRepository repository; readonly PlaybackClock clock = new();
    CancellationTokenSource? lookup; readonly RequestVersion requests=new(); bool disposed;
    readonly CancellationTokenSource lifetime=new();CancellationTokenSource? libraryCancellation;volatile Task? libraryTask;Task? libraryMonitor;
    Task? workspaceSuspendedPrefetch;
    internal ILyricsProvider? LibraryPrefetchProvider {get;set;}
    CancellationTokenSource? artworkCancellation;volatile Task? artworkTask;
    int foregroundLookupCount;
    internal bool IsForegroundLookupActive => Volatile.Read(ref foregroundLookupCount)>0;
    sealed class ForegroundLease(PlaybackCoordinator owner) : IDisposable
    {
        int released;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref released,1)==0) Interlocked.Decrement(ref owner.foregroundLookupCount);
        }
    }
    internal IDisposable EnterForegroundLookup()
    {
        Interlocked.Increment(ref foregroundLookupCount);
        return new ForegroundLease(this);
    }
    DateTimeOffset nextLookupRetry;
    readonly DispatcherTimer lookupRetry;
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
    // Injected test providers own their transports. Unstubbed sources must never use the network.
    sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    public PlaybackCoordinator(Dispatcher dispatcher, SettingsStore store, AppSettings settings)
        : this(dispatcher,store,settings,null) { }
    internal PlaybackCoordinator(Dispatcher dispatcher, SettingsStore store, AppSettings settings,ILyricsProvider? manualProvider,
        CommunityTranslationService? translationService=null, CommunityTranslationLookup? community=null,
        AppleAlbumCatalog? appleCatalog=null, AnchoredAlbumLookup? anchor=null, bool disableAlbumResume=false,
        ResilientLyricsProvider? albumProvider=null)
    {
        this.dispatcher = dispatcher; this.store = store; Settings = settings;
        lookupRetry=new(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromMinutes(1)};
        lookupRetry.Tick+=(_,_)=>RetryLookupIfDue();
        isolated = manualProvider != null || Environment.GetCommandLineArgs().Contains("--verify-ui");
        HttpMessageHandler? Transport() => isolated ? new OfflineTransport() : null;
        var netEase = new NetEaseTranslationProvider(Transport(),log:store.Logger) { EnablePersonalLabelLookup=true };
        var sources = community ?? (ownedCommunity = new CommunityTranslationLookup(netEase,Transport(),log:store.Logger));
        var catalog = appleCatalog ?? (ownedAppleAlbumCatalog = new AppleAlbumCatalog(Transport(),log:store.Logger));
        provider = new(primary:isolated ? new LrclibProvider(Transport()) : null,secondary:netEase,log:store.Logger,preferNetEase:true,community:sources);
        anchoredAlbum = anchor ?? new(netEase);
        communityTranslation = translationService ?? new(store.Root,new(store.Root,netEase),anchoredAlbum,sources,store.Logger,"DesktopLyrics");
        albumApplier = new(store.Root,albumProvider ?? provider,sources);
        albumOps = new(store.Root,albumApplier);
        albumRunner = new(store.Root,albumApplier,albumOps,catalog,()=>!disposed && Settings.OnlineLookup,
            ()=>IsForegroundLookupActive,store.Logger);
        albumRunner.Changed += AlbumProgressChanged;
        albumRunner.TrackUpdated += AlbumTrackUpdated;
        useAnchor = anchor != null || !isolated;
        injectedAnchor = anchor != null;
        injectedService = translationService != null || community != null;
        useAlbum = !isolated || community != null || albumProvider != null;
        allowBatch = useAlbum && (!isolated || appleCatalog != null);
        autoResume = !disableAlbumResume && !isolated;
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
        var token=lifetime.Token;
        ResumeAlbumIfEnabled();
        libraryMonitor=Task.Run(()=>MonitorLibraryAsync(token),token);
    }
    public void StartLibraryPrefetch()=>StartLibraryPrefetch(notify:true);
    void StartLibraryPrefetch(bool notify)
    {
        if(disposed||!Settings.OnlineLookup||!Settings.AutoPrefetchLibrary)return;
        var path=Settings.LibraryPath??AppleMusicLibraryReader.Discover();
        if(path is null)
        {
            var unavailable=new LibraryProgress(0,0,0,0,false,"未找到本机资料库，可在资料库窗口选择 Library.musicdb");
            if(LibraryStatus!=unavailable){LibraryStatus=unavailable;if(notify)Updated?.Invoke();}
            return;
        }
        if(!WorkspaceBusy && libraryTask is not {IsCompleted:false})StartLyricsPrefetch(path);
        if(artworkTask is not {IsCompleted:false})StartArtworkPrefetch(path);
    }
    void StartLyricsPrefetch(string path)
    {
        libraryCancellation?.Dispose();libraryCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=libraryCancellation.Token;
        var prefetcher=new LibraryPrefetcher(Path.Combine(store.Root,"lyrics.db"),LibraryPrefetchProvider??provider,()=>IsForegroundLookupActive,log:store.Logger,
            anchoredFallback:LibraryPrefetchProvider==null && useAnchor ? FindAnchorAsync : null,
            albumPreferenceLookup:LibraryPrefetchProvider==null && useAlbum ?
                (track,current,ct)=>TryPreferenceAsync(track,false,current,ct) : null);
        prefetcher.Progress+=progress=>{if(!disposed)dispatcher.BeginInvoke(()=>{LibraryStatus=progress;Updated?.Invoke();});};
        prefetcher.Cached+=track=>{if(!disposed)_=dispatcher.BeginInvoke(()=>
        {
            if(disposed)return;
            InvalidateWorkspace();
            if(ActiveTrack is {} active && TrackMetadata.FromAppleSession(active).Fingerprint==track.Fingerprint)
                RefreshCachedOriginal();
        });};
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
    readonly record struct FileStamp(bool Exists,long Length,long LastWriteUtcTicks)
    {
        internal static FileStamp Read(string path)
        {
            var info=new FileInfo(path);
            return info.Exists?new(true,info.Length,info.LastWriteTimeUtc.Ticks):default;
        }
    }
    readonly record struct DatabaseStamp(FileStamp Main,FileStamp Wal)
    {
        internal static DatabaseStamp Read(string path,string wal)=>new(FileStamp.Read(path),FileStamp.Read(wal));
    }
    sealed class ProgressFile<T>(string path,Func<bool> isRunning,Func<T,bool,T> setRunning) where T:class
    {
        (FileStamp File,bool Running)? observed;
        internal T? Value {get;private set;}
        internal bool Running {get;private set;}

        internal bool Poll()
        {
            try
            {
                var stamp=(File:FileStamp.Read(path),Running:isRunning());
                if(observed==stamp)return false;
                T? value=null;
                if(stamp.File.Exists)
                {
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    try{value=JsonSerializer.Deserialize<T>(stream);}
                    catch(JsonException){value=Value;}
                }
                if(value is not null)value=setRunning(value,stamp.Running);
                bool changed=!EqualityComparer<T>.Default.Equals(Value,value) || Running!=stamp.Running;
                observed=stamp;
                Value=value;
                Running=stamp.Running;
                return changed;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
        }
    }
    async Task MonitorLibraryAsync(CancellationToken token)
    {
        string root=store.Root;
        string lyricsPath=Path.Combine(root,"lyrics.db"), lyricsWal=lyricsPath+"-wal";
        string translationsPath=Path.Combine(root,"translations.db"), translationsWal=translationsPath+"-wal";
        var library=new ProgressFile<LibraryProgress>(LibraryPrefetcher.ProgressPath(lyricsPath),
            ()=>LibraryPrefetcher.IsRunning(lyricsPath),(value,running)=>value with{Running=running});
        var artwork=new ProgressFile<ArtworkProgress>(LibraryArtworkImporter.ProgressPath(root),
            ()=>LibraryArtworkImporter.IsRunning(root),(value,running)=>value with{Running=running});
        var translation=new ProgressFile<TranslationProgress>(TranslationPreparation.ProgressPath(root),
            ()=>TranslationPreparation.IsRunning(root),(value,running)=>value with{Running=running});
        DatabaseStamp? lastLyrics=null,lastTranslations=null,lastTranslationSummary=null;
        TranslationProgress? lastSummary=null;
        bool summaryDirty=false;
        long nextScan=Environment.TickCount64+(long)TimeSpan.FromMinutes(5).TotalMilliseconds;
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while(await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var libraryWorker=libraryTask;
                var artworkWorker=artworkTask;
                var translationWorker=translationTask;
                var workspaceWorker=workspaceOperation;
                bool workspaceIdle=workspaceWorker is not {IsCompleted:false};
                bool libraryChanged=workspaceIdle && libraryWorker is not {IsCompleted:false} && library.Poll();
                bool artworkChanged=workspaceIdle && artworkWorker is not {IsCompleted:false} && artwork.Poll();
                var lyricsStamp=DatabaseStamp.Read(lyricsPath,lyricsWal);
                var translationsStamp=DatabaseStamp.Read(translationsPath,translationsWal);
                bool lyricsChanged=lastLyrics!=lyricsStamp,translationsChanged=lastTranslations!=translationsStamp;
                TranslationProgress? summary=null;
                if(translationWorker is not {IsCompleted:false})
                {
                    summaryDirty|=translation.Poll();
                    if(summaryDirty || lastTranslationSummary!=translationsStamp)
                    {
                        try
                        {
                            var current=ReadTranslationSummary(root,translation.Value?.Message??"",translation.Running);
                            if(current!=lastSummary)summary=current;
                            lastSummary=current;
                            lastTranslationSummary=translationsStamp;
                            summaryDirty=false;
                        }
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException)
                        {
                            // Keep the previous summary and retry after a transient read failure.
                        }
                    }
                }
                long now=Environment.TickCount64;
                bool scan=now>=nextScan;
                if(!libraryChanged && !artworkChanged && summary is null && !lyricsChanged && !translationsChanged && !scan)continue;
                bool lyricsRead=await dispatcher.InvokeAsync(()=>disposed ||
                    RefreshExternalProgress(
                        libraryChanged && workspaceOperation==workspaceWorker && libraryTask==libraryWorker
                            ?(library.Value,library.Running):null,
                        artworkChanged && workspaceOperation==workspaceWorker && artworkTask==artworkWorker
                            ?(artwork.Value,artwork.Running):null,
                        translationTask==translationWorker?summary:null,
                        lyricsChanged,translationsChanged,scan),
                    DispatcherPriority.Background,token).Task.ConfigureAwait(false);
                if(lyricsRead)lastLyrics=lyricsStamp;
                lastTranslations=translationsStamp;
                if(scan)nextScan=now+(long)TimeSpan.FromMinutes(5).TotalMilliseconds;
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested || dispatcher.HasShutdownStarted){}
    }
    bool RefreshExternalProgress((LibraryProgress? Value,bool Running)? library,
        (ArtworkProgress? Value,bool Running)? artwork,TranslationProgress? progress,
        bool lyricsChanged,bool translationsChanged,bool scan)
    {
        var before=(LibraryStatus,ArtworkStatus,TranslationProgress,Binding,Translation);
        if(library is {} lyrics)LibraryStatus=lyrics.Value??LibraryStatus with{Running=lyrics.Running};
        if(artwork is {} images)ArtworkStatus=images.Value??ArtworkStatus with{Running=images.Running};
        if(progress is not null)TranslationProgress=progress;
        bool lyricsRead=true;
        if(lyricsChanged)
        {
            try{RefreshCachedOriginal(notify:false);}
            catch(Exception e) when(e is IOException or SqliteException){lyricsRead=false;}
        }
        if(translationsChanged && ReferenceEquals(before.Binding,Binding))RefreshTranslation();
        if(scan)StartLibraryPrefetch(notify:false);
        if(before!=(LibraryStatus,ArtworkStatus,TranslationProgress,Binding,Translation))Updated?.Invoke();
        return lyricsRead;
    }
    void RefreshCachedOriginal(bool notify=true)
    {
        if(ActiveTrack is {} active
            && repository.FindReadOnly(active) is {} imported && imported.Id!=Binding?.Id
            && (imported.Manual || imported.StaticFallback || LibraryPrefetcher.QualityOf(imported,active)))
        {
            Apply(imported,notify);
            ScheduleCurrentTranslation();
        }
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
    void QueueSnapshot(PlaybackSnapshot? snapshot)
    {
        long preference=Source.PreferenceRevision;
        dispatcher.BeginInvoke(()=>
        {
            // Dispatcher work queued before a player change is not authority
            // to restore the old recording or restart its provider lookups.
            if(disposed || Source.PreferenceRevision!=preference)return;
            var latest=Source.Latest;
            if(latest is null){if(snapshot is null)Receive(null);return;}
            if(Source.SelectedId!=latest.SessionId || snapshot is null || !PlaybackSeeking.SameRecording(snapshot,latest))return;
            Receive(latest);
        });
    }
    void Receive(PlaybackSnapshot? s)
    {
        if (disposed) return;
        var old = Snapshot;
        bool changed = old?.SessionId != s?.SessionId || old?.Generation != s?.Generation || old?.Revision != s?.Revision;
        bool durationArrived = s?.Track.DurationMs is not null && (old?.Track.DurationMs is null || Math.Abs((old.Track.DurationMs ?? 0) - s.Track.DurationMs.Value) > 5000);
        Snapshot = s; clock.Update(s);
        if (changed)
        {
            CancelPlaybackTranslation();
            pendingTrackPreference=null;
            lookup?.Cancel(); NextRequest(); Document = null; Binding = null; Candidates = [];Translation=null;
            LyricsStatus = s is null ? "等待播放器；也可以手动查找和导入" : "正在查找歌词…";
            AppleOriginalStatus=PlaybackSessions.IsApple(s?.SessionId)?"只读取已展开的 Apple Music 动态歌词；不会自动打开原生窗口或面板。":"原词校对与原生歌词读取仅支持已连接的 Apple Music。";
            Interlocked.Increment(ref artworkRequestVersion);
            PublishArtwork(null,DecodedArtwork.Empty);
            if (s is not null) { _ = LookupAsync(false); _ = LoadArtworkAsync(s); }
        }
        else if (durationArrived && s is not null && Binding is null) _ = LookupAsync(false);
        else RetryLookupIfDue();
        Updated?.Invoke();
    }
    void RetryLookupIfDue()
    {
        if(disposed || Snapshot is null || Binding is {StaticFallback:false} || !Settings.OnlineLookup)
        {
            lookupRetry.Stop();
            return;
        }
        if(!IsForegroundLookupActive && DateTimeOffset.UtcNow>=nextLookupRetry)_=LookupAsync(false);
        else lookupRetry.Start();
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
    public Task LookupAsync(bool force) => TrackWork(LookupCoreAsync(force));
    async Task LookupCoreAsync(bool force)
    {
        nextLookupRetry=DateTimeOffset.UtcNow.AddMinutes(1);
        lookupRetry.Stop();
        if(!disposed && Settings.OnlineLookup && Snapshot is not null)lookupRetry.Start();
        CancelPlaybackTranslation();
        lookup?.Cancel(); lookup?.Dispose(); lookup = new(); var token = lookup.Token;
        var serial = NextRequest(); var s = Snapshot;
        if (s is null || string.IsNullOrWhiteSpace(s.Track.Title)) return;
        bool Current() => !disposed && !token.IsCancellationRequested && requests.IsCurrent(serial) && Snapshot?.SessionId==s.SessionId && Snapshot?.Generation == s.Generation && Snapshot?.Revision == s.Revision && Source.Latest is { } latest && latest.SessionId==s.SessionId && latest.Generation==s.Generation && latest.Revision==s.Revision;
        using var foreground=EnterForegroundLookup();
        IReadOnlyList<TranslationCandidate>? previous=null;
        try
        {
            if(Settings.OnlineLookup && useAlbum)
            {
                var applied=await Task.Run(()=>TryPreferenceAsync(s.Track,false,Current,token),token);
                if(!Current())return;
                if(applied && repository.FindReadOnly(s.Track) is {} preferred){Apply(preferred);return;}
            }
            var cached=repository.Find(s.Track);
            if(cached is {Manual:true}){AppleOriginalStatus="已保留当前歌曲的手动歌词绑定。";Apply(cached);return;}
            if(!force && cached is not null && LibraryPrefetcher.QualityOf(cached,s.Track)){Apply(cached);return;}
            if(cached?.StaticFallback==true && cached.Id!=Binding?.Id)Apply(cached);
            if(Settings.AppleMusicOriginalLyrics && PlaybackSessions.IsApple(s.SessionId))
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
            await Task.Delay(300,token);
            var results = await provider.LookupAsync(s.Track,token,bypassSessionCache:force);
            if (!Current() || !Settings.OnlineLookup) return;
            previous=(results as LyricsLookupResult)?.TranslationCandidates;
            if(useAnchor && MissingOriginal(s.Track,results,provider.PreferredProvider))
            {
                var anchor=await FindAnchorAsync(s.Track,token);
                if(!Current() || !Settings.OnlineLookup)return;
                if(anchor!=null)
                {
                    Apply(repository.Save(s.Track,anchor.Content,anchor.SourceLabel+" · 专辑位置核验",false,
                        providerJson:anchor.RawJson,onlyIfMissing:true));
                    return;
                }
            }
            ApplyAutomaticLookupResult(s.Track,results);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (Current()) { var reason=e is LyricsProviderException ? e.Message : "歌词加载失败，可重试或导入";if(Binding?.StaticFallback!=true)LyricsStatus=reason; if(e is LyricsProviderException or HttpRequestException)repository.RecordLookupFailure(s.Track,reason,true,false);store.Logger.Error("Lyrics","Foreground lyric lookup failed",e); Updated?.Invoke(); } }

        finally
        {
            if(Current()) _=SchedulePlaybackTranslationAsync(s.Track,Document,serial,previous,token);
        }
    }
    static bool MissingOriginal(Track track,IReadOnlyList<LyricsCandidate> results,string? preferred) =>
        AutomaticLyricsMatcher.Select(track,results,preferred)==null &&
        ExplicitInstrumentalMetadata.TryConfirm(track,results)==null &&
        AutomaticLyricsMatcher.SelectStatic(track,results,preferred)==null;

    static string ResponseFile(LyricsCandidate candidate)
    {
        var slug=candidate.ProviderName switch
        {
            "NetEase"=>"netease", "QqMusic"=>"qq", "Amll"=>"amll", "LRCLIB"=>"lrclib",
            "Kugou"=>"kugou", _=>"other"
        };
        return $"{slug}-{candidate.Id}.json";
    }

    internal void ApplyAutomaticLookupResult(Track track,IReadOnlyList<LyricsCandidate> results)
    {
        Candidates = results.OrderByDescending(c => MatchRules.Score(track,c).Score).ToArray();
        var selection = AutomaticLyricsMatcher.Select(track,Candidates,provider.PreferredProvider) ?? ExplicitInstrumentalMetadata.TryConfirm(track,Candidates);
        if (selection is not null)
        {
            var best=selection.Candidate;
            if(best.ProviderName!="Metadata")
            {
                // Preserve the complete provider response locally, separately from parsed lyrics.
                var dir = Path.Combine(store.Root,"cache","responses"); Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,ResponseFile(best)),best.RawJson);
            }
            Apply(repository.Save(track,best.Content,best.SourceLabel+" · 自动检查",false,best.Instrumental,providerJson:best.RawJson));
            return;
        }
        var fallback=repository.SaveStaticFallback(track,Candidates,preferredProvider:provider.PreferredProvider);
        bool partial=LyricsLookupDiagnosis.Unavailable(results);
        var reason=LyricsLookupDiagnosis.Describe(track,results);
        repository.RecordLookupFailure(track,reason,partial,results.Count==0,!partial);
        if(fallback is not null && fallback.Id!=Binding?.Id){Apply(fallback);return;}
        RefreshCachedOriginal();
        if(Binding?.StaticFallback!=true)LyricsStatus=reason;
        Updated?.Invoke();
    }
    void Apply(LyricsBinding binding,bool notify=true)
    {
        InvalidateWorkspace();
        if((binding.StaticFallback || Binding?.StaticFallback==true) && binding.Id!=Binding?.Id)WorkspaceResultsRevision++;
        Binding = binding; Document = parser.Parse(binding.Raw,binding.Plain) with { Instrumental = binding.Instrumental };
        RefreshTranslation();
        LyricsStatus = binding.Instrumental ? "纯音乐" : $"{(Document.IsSynced ? "逐行歌词" : "静态歌词")} · {binding.DisplaySource}{(binding.Manual ? " · 已锁定绑定" : "")}";
        if(notify)Updated?.Invoke();
    }
    public void Import(Track target, string raw, string source, bool plain)
    {
        lookup?.Cancel(); NextRequest();CancelPlaybackTranslation();
        var b = SaveIndividual(target,()=>repository.Save(target,raw,source,true,plain:plain));
        if (Snapshot is null) SetManualTrack(target);
        if (ActiveTrack?.Fingerprint == target.Fingerprint) { Apply(b); ScheduleCurrentTranslation(); }
    }
    public void SelectCandidate(Track target,LyricsCandidate candidate)
    {
        lookup?.Cancel(); NextRequest();CancelPlaybackTranslation();
        var dir = Path.Combine(store.Root,"cache","responses"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir,ResponseFile(candidate)),candidate.RawJson);
        var b = SaveIndividual(target,()=>repository.Save(target,candidate.Content,candidate.SourceLabel,true,candidate.Instrumental,
            plain:!candidate.Instrumental && string.IsNullOrWhiteSpace(candidate.SyncedLyrics),providerJson:candidate.RawJson));
        if (Snapshot is null) SetManualTrack(target);
        if (ActiveTrack?.Fingerprint == target.Fingerprint) { Apply(b); ScheduleCurrentTranslation(); }
    }
    public void SetOffset(double ms)
    {
        if (Binding is null) return; ms = Math.Clamp(ms,-30000,30000); repository.SetOffset(Binding.Id,ms); Binding = Binding with { OffsetMs=ms }; Updated?.Invoke();
    }
    public async Task RestoreAutoAsync() { if (Snapshot is null) return; var track=Snapshot.Track; SaveIndividual(track,()=>{repository.RestoreAutomatic(track);return true;}); Binding=null; Document=null; await LookupAsync(true); }
    public Task<IReadOnlyList<LyricsCandidate>?> LookupManualAsync(Track track,CancellationToken cancellationToken=default)
        =>LookupManualAsync(track,ActiveTrack,null,cancellationToken);

    internal async Task<IReadOnlyList<LyricsCandidate>?> LookupManualAsync(Track track,Track? currentTrack,string? sourceFilter,CancellationToken cancellationToken=default)
    {
        CancelPlaybackTranslation();
        lookup?.Cancel();lookup?.Dispose();lookup=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,lifetime.Token);
        var token=lookup.Token;var serial=NextRequest();using var foreground=EnterForegroundLookup();
        try
        {
            var results=await TrackWork(ReadManualCandidatesAsync(manualProvider,track,currentTrack,sourceFilter,token));
            if(token.IsCancellationRequested || disposed || !requests.IsCurrent(serial))return null;
            if(Snapshot is null)SetManualTrack(track);
            Candidates=results;
            LyricsStatus=ManualCandidateStatus(results);
            Updated?.Invoke();return results;
        }
        catch(OperationCanceledException) { return null; }
        catch(Exception e) { if(!token.IsCancellationRequested && requests.IsCurrent(serial) && !disposed){LyricsStatus=e.Message;Updated?.Invoke();}return null; }

    }
    public void ClearCache()
    {
        provider.ClearSessionCache();
        repository.ClearNetworkCache();var dir=Path.Combine(store.Root,"cache","responses");if(Directory.Exists(dir))foreach(var f in Directory.GetFiles(dir))File.Delete(f);
        LyricsStatus="查词响应缓存已清理，个人歌词与封面已保留";Updated?.Invoke();
    }
    public void SaveSettings() => store.Save(Settings);
    internal void SaveDesktopLyricTypography(){SaveSettings();Updated?.Invoke();}
    public void SetVerboseDiagnostics(bool enabled)
    {
        Settings.VerboseDiagnostics = enabled;
        store.Logger.VerboseEnabled = enabled;
        SaveSettings();
        store.Logger.Info("Diagnostics", $"Verbose diagnostics {(enabled ? "enabled" : "disabled")}");
    }
    public void SetOnlineLookup(bool enabled)
    {
        Settings.OnlineLookup=enabled;
        SaveSettings();
        SettingsChanged();
    }

    public void SettingsChanged()
    {
        if(!Settings.OnlineLookup)
        {
            lookup?.Cancel();
            NextRequest();
            CancelPlaybackTranslation();
            albumRunner.SuspendForShutdown();
            PauseTranslationPreparation();
            PauseWorkspace();
            if(Binding is null)LyricsStatus="联网查词已关闭，可导入本地歌词";
        }
        else {ResumeAlbumIfEnabled();ScheduleCurrentTranslation();}
        if(!Settings.OnlineLookup||!Settings.AutoPrefetchLibrary)PauseLibraryPrefetch();else _=ResumeLibraryPrefetchAsync();
        RetryLookupIfDue();
        Updated?.Invoke();
    }
    public async Task ReconnectAsync()
    {
        clock.Invalidate();
        try{await Source.ReconnectAsync();}
        catch(Exception e){store.Logger.Warn("Playback","Could not reconnect to the media session",e);LyricsStatus="重新连接失败，请确认播放器已打开";Updated?.Invoke();}
    }
    public void Resume() => _ = ReconnectAsync();
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;
        disposed=true;
        playerPreferenceCancellation.Cancel();playerPreferenceCancellation.Dispose();
        albumRunner.SuspendForShutdown();
        CancelPlaybackTranslation();
        lookupRetry.Stop();lookup?.Cancel();PauseLibraryPrefetch();translationCancellation?.Cancel();lifetime.Cancel();await StopOfflineAsync();await Source.DisposeAsync();
        if(libraryTask is not null){try{await libraryTask;}catch(OperationCanceledException){}}
        if(artworkTask is not null){try{await artworkTask;}catch(OperationCanceledException){}}
        if(libraryMonitor is not null){try{await libraryMonitor;}catch(OperationCanceledException){}}
        if(translationTask is not null){try{await translationTask;}catch(OperationCanceledException){}}
        if(translationActivated is not null)System.Windows.Application.Current.Activated-=translationActivated;
        if(translationInbox is not null)await translationInbox.DisposeAsync();
        if(translationInboxTask is not null)await translationInboxTask;
        if(workspaceOperation is not null){try{await workspaceOperation;}catch(OperationCanceledException){}}
        await DrainWorkAsync();
        await albumRunner.Completion;
        albumRunner.Changed-=AlbumProgressChanged;
        albumRunner.TrackUpdated-=AlbumTrackUpdated;
        lookup?.Dispose();
        ownedCommunity?.Dispose();
        ownedAppleAlbumCatalog?.Dispose();
        workspaceCancellation?.Dispose();translations.Dispose();translationCancellation?.Dispose();
        // Let a canceled HTTP continuation finish before disposing its semaphore.
        provider.Dispose();repository.Dispose();libraryCancellation?.Dispose();artworkCancellation?.Dispose();lifetime.Dispose();store.Save(Settings);
    }
}
