using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Forms=System.Windows.Forms;
namespace LumaLyrics.App;

public partial class MainWindow : Window
{
    readonly PlayerViewModel vm = new(); readonly SettingsStore store;
    readonly PlaybackCoordinator coordinator; readonly AppSettings settings;
    readonly AppleMusicPlaybackBridge playbackBridge;
    readonly PlaybackQueueSidebar playbackSidebar;
    readonly OverlayWindow overlay; readonly DispatcherTimer timer;
    Forms.NotifyIcon? tray; Hotkeys? hotkeys; bool quitting, scrollProgrammatically;AppearanceEditor? appearanceWindow;
    System.Drawing.Icon? trayIcon;
    SettingsWindow? settingsWindow;
    LyricsDocument? displayed; int currentIndex=-2; DateTime manualUntil, pausedSince; string? hotkeyError;
    readonly OverlayBlankHideTracker blankHideTracker=new();
    long lastDisplayedPosSec=long.MinValue,lastDisplayedDurSec=long.MinValue;
    int lastQualityKind=-1;
    bool lastMainVisible=true;
    readonly List<TextBlock> lyricBlocks=[];
    readonly List<TextBlock> translationBlocks=[];ChineseTranslation? displayedTranslation;bool displayedTranslationEnabled;
    string displayedChineseScript="original";string[] displayOriginalLines=[],displayTranslationLines=[];
    ArtworkPalette? artworkPalette;
    int artworkFadeVersion, scrollAnimationVersion;
    public bool CanRecoverOverlay => tray?.Visible == true;
    internal static string AppVersion { get; } = ReadAppVersion();
    static string ReadAppVersion()
    {
        var assembly = typeof(MainWindow).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? assembly.GetName().Version?.ToString() ?? "unknown";
    }

    public MainWindow(string? dataDirectory=null) : this(new SettingsStore(dataDirectory)) { }
    internal MainWindow(SettingsStore store, AppSettings? loadedSettings = null)
    {
        this.store=store;
        settings = loadedSettings ?? store.Load();
        store.Logger.VerboseEnabled = settings.VerboseDiagnostics;
        UiText.SetLanguage(settings.UiLanguage);AppMotion.SetEnabled(this,true);AppMotion.Configure(settings.ReduceMotion);ThemeManager.Apply(settings.UiTheme,applicationScope:Resources);
        InitializeComponent();Icon=ApplicationIcon.CreateWindowIcon();AppMotion.SetIsSelected(LyricsNav,true);DataContext=vm;
        coordinator=Environment.GetCommandLineArgs().Contains("--verify-ui") && Environment.GetCommandLineArgs().Contains("--verify-album-sources")
            ? CreateAlbumVerificationCoordinator() : new(Dispatcher,store,settings);
        LocalPlaybackShortcut.Attach(this,()=>HandleGlobalShortcut(ShortcutAction.PlayPause));
        BrandLatinSuffix.Visibility=UiText.Language is "en" or "ja"?Visibility.Collapsed:Visibility.Visible;
        ChineseScriptHost.Content=ChineseScriptDisplay.CreateSelector(coordinator);
        FooterActions.SizeChanged+=(_,_)=>ApplyFooterLayout();
        playbackBridge=new(coordinator, log:store.Logger, diagnosticStep:LogHandoffStep);
        playbackSidebar=new(this,PlaybackQueueHost,playbackBridge.ReadSharedQueueAsync,token=>Task.Run(()=>new MusicLibraryCatalog(store.Root,settings.LibraryPath).Load(token),token),()=>_=ShowMusicLibraryAsync(),()=>playbackBridge.IsBusy,playbackBridge.PlayQueueAsync,()=>{if(IsVisible && WindowState!=WindowState.Minimized)Activate();},playbackBridge.ReorderQueueAsync,playbackBridge.InvalidateSharedQueue);PlaybackQueueHost.Child=playbackSidebar.View;playbackBridge.HandoffStarting+=SharedQueueHandoffStarted;playbackBridge.HandoffCompleted+=SharedQueueHandoffCompleted;SetPlaybackQueueVisible(settings.ShowPlaybackQueue,false);
        ArtworkBorder.SizeChanged+=(_,_)=>ClipArtwork();Body.SizeChanged+=(_,_)=>ApplyPlaybackLayout();
        ArtworkMat.SizeChanged+=(_,_)=>ClipArtwork();
        overlay=new(this,vm,settings);
        RefreshMainTranslationToggle();
        SelectUiTheme(settings.UiTheme,false);
        coordinator.Updated+=RefreshAlbumControls;
        coordinator.Updated+=RefreshBackgroundTasks;
        coordinator.OfflineChanged+=RefreshBackgroundTasks;
        coordinator.AlbumApply.Changed+=RefreshAlbumControls;
        Closed+=(_,_)=>{
            coordinator.Updated-=RefreshAlbumControls;
            coordinator.Updated-=RefreshBackgroundTasks;
            coordinator.OfflineChanged-=RefreshBackgroundTasks;
            coordinator.AlbumApply.Changed-=RefreshAlbumControls;
            coordinator.Updated-=Update;
        };
        RefreshAlbumControls();RefreshBackgroundTasks();
        coordinator.Updated+=Update; coordinator.DecodedArtworkChanged+=ApplyDecodedArtwork;
        // Timeline text/position must be ready for rendering, rather than waiting
        // behind ordinary input work at Background priority.
        timer=new DispatcherTimer(TimeSpan.FromMilliseconds(33),DispatcherPriority.Render,(_,_)=>Tick(),Dispatcher);
        SourceInitialized+=(_,_)=>NativeWindow.ApplyFrameChrome(this,settings.UiTheme,ThemeManager.Current.IsDark);
        Loaded+=OnLoaded; Closing+=OnClosing; SizeChanged+=OnSize;
        SystemEvents.PowerModeChanged+=PowerModeChanged; SystemEvents.DisplaySettingsChanged+=DisplayChanged;
        LocationChanged+=(_,_)=> { if(IsLoaded && WindowState==WindowState.Normal) { var p=NativeWindow.Location(this); settings.MainLeft=p.Left; settings.MainTop=p.Top; } };
    }
    void LogHandoffStep(string operation, string step, long started, int? count)
    {
        if (store.Logger.VerboseEnabled)
        {
            string countField = count.HasValue ? $" count={count}" : "";
            store.Logger.Debug("AppleMusic", $"operation={operation} step={step} elapsedMs={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}{countField}");
        }
    }
    internal void SelectUiTheme(string id,bool persist=true)
    {
        var theme=AppThemes.Find(id);settings.UiTheme=theme.Id;ThemeManager.Apply(theme.Id,artworkPalette,applicationScope:Resources);
        ApplyThemeIdentity();
        StyleLyricLines(-1,currentIndex);SyncImmersiveLyrics();
        if(persist)coordinator.SaveSettings();
    }
    void ClipArtwork()
    {
        if(ArtworkBorder.ActualWidth>0 && ArtworkBorder.ActualHeight>0)
        {
            double radius=ThemeDesign.For(settings.UiTheme).ArtworkRadius;
            ArtworkBorder.Clip=new RectangleGeometry(new Rect(0,0,ArtworkBorder.ActualWidth,ArtworkBorder.ActualHeight),radius,radius);
            if(settings.UiTheme=="liquid")ArtworkMat.Clip=null;
            else if(ArtworkMat.ActualWidth>0 && ArtworkMat.ActualHeight>0)
                ArtworkMat.Clip=new RectangleGeometry(new Rect(ArtworkMat.RenderSize),Math.Max(0,radius-ArtworkMat.Margin.Left),Math.Max(0,radius-ArtworkMat.Margin.Top));
        }
    }
    void TitleBarPressed(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject source)
            for(var node=source;node is not null;node=VisualTreeHelper.GetParent(node))
                if(node is System.Windows.Controls.Primitives.ButtonBase)return;
        if(e.ClickCount==2)WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        else if(e.LeftButton==MouseButtonState.Pressed)DragMove();
    }
    void MinimizeClicked(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void MaximizeClicked(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void CloseClicked(object sender,RoutedEventArgs e)=>Close();
    async void OnLoaded(object sender,RoutedEventArgs e)
    {
        store.Logger.LogStartup(AppVersion, AutomaticLyricsMatcher.PolicyVersion, settings.VerboseDiagnostics);
        NativeWindow.Place(this,settings.MainLeft,settings.MainTop);
        var startupArgs=Environment.GetCommandLineArgs();int uiArg=Array.IndexOf(startupArgs,"--verify-ui");
        int nativeArg=Array.IndexOf(startupArgs,"--verify-native-library-playback");
        if(nativeArg>=0 && nativeArg+1<startupArgs.Length)
        {
            timer.Stop();settings.OnlineLookup=false;settings.AutoPrefetchLibrary=false;
            try{await VerifyNativeLibraryPlaybackAsync(startupArgs[nativeArg+1],startupArgs);}
            catch(Exception ex){Directory.CreateDirectory(startupArgs[nativeArg+1]);File.WriteAllText(Path.Combine(startupArgs[nativeArg+1],"failure.txt"),ex.ToString());}
            await QuitAsync();return;
        }
        if(uiArg>=0 && uiArg+1<startupArgs.Length)
        {
            SetupTray();timer.Stop();
            try{await VerifyUiThemesAsync(startupArgs[uiArg+1]);}
            catch(Exception ex){store.Logger.Error("Verification","UI verification failed",ex);Directory.CreateDirectory(startupArgs[uiArg+1]);File.WriteAllText(Path.Combine(startupArgs[uiArg+1],"failure.txt"),ex.ToString());}
            if(startupArgs.Contains("--exit-after-capture"))await QuitAsync();return;
        }
        SetupTray();
        RegisterHotkeys(); if(settings.OverlayVisible)overlay.Show();
        try { await coordinator.StartAsync(); } catch(Exception ex) { vm.Status=UiText.T("连接失败，可在诊断页重新连接");store.Logger.Error("Playback","Could not start playback coordinator",ex); }
        playbackSidebar.Enable();
        var args=Environment.GetCommandLineArgs();int captureArg=Array.IndexOf(args,"--capture-dir");
        if(captureArg>=0 && captureArg+1<args.Length)
        {
            await Task.Delay(2000);for(int i=0;i<30 && coordinator.LyricsStatus.Contains("正在查找");i++)await Task.Delay(500);
            int verifyArg=Array.IndexOf(args,"--verify-import");
            if(verifyArg>=0 && verifyArg+1<args.Length)await VerifyImportAsync(args[verifyArg+1],args[captureArg+1]);
            await CaptureAsync(args[captureArg+1]);if(args.Contains("--exit-after-capture"))await QuitAsync();
        }
        if(args.Contains("--appearance") && !quitting)ShowAppearance();
        if(args.Contains("--music-library") && !quitting)await ShowMusicLibraryAsync();
    }
    void SetupTray()
    {
        DisposeTray();
        try
        {
            trayIcon=ApplicationIcon.CreateTrayIcon();
            tray=new Forms.NotifyIcon{Icon=trayIcon,Text=UiText.T("浮光歌词 LumaLyrics"),ContextMenuStrip=new()};
            var menu=tray.ContextMenuStrip;
            void Item(string text,Action action)=>menu.Items.Add(text,null,(_,_)=>Dispatcher.Invoke(action));
            Item(UiText.T("打开浮光歌词"),Restore);Item(UiText.T("显示 / 隐藏歌词"),ToggleOverlay);Item(UiText.T("解锁歌词"),()=>{if(!overlay.IsVisible)ToggleOverlay();overlay.SetLocked(false);});Item(UiText.T("恢复默认位置"),()=>{if(!overlay.IsVisible)ToggleOverlay();overlay.ResetPosition();});
            Item(UiText.T("桌面歌词外观…"),()=>ShowAppearance());
            menu.Items.Add(new Forms.ToolStripSeparator());Item(UiText.T("退出"),()=>_=QuitAsync());
            tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
            tray.Visible=true;
            store.Logger.Info("Tray","Notification icon initialized");
        }
        catch(Exception ex) {DisposeTray();store.Logger.Warn("Tray","Could not initialize notification icon",ex);vm.Status=UiText.T("托盘不可用，关闭窗口将退出");}
    }
    void DisposeTray()
    {
        var previous=tray;tray=null;
        if(previous is not null){previous.Visible=false;var menu=previous.ContextMenuStrip;previous.Dispose();menu?.Dispose();}
        trayIcon?.Dispose();trayIcon=null;
    }
    void Update()
    {
        lastDisplayedDurSec=long.MinValue;
        lastQualityKind=-1;
        var s=coordinator.Snapshot;
        vm.Title=coordinator.ActiveTrack?.Title is {Length:>0} t?t:UiText.T("等待播放");vm.Artist=s is null?coordinator.ManualTrack is { } mt?UiText.F($"{mt.Artist} · {mt.Album} · 手动浏览"):UiText.T("打开播放器，播放你喜欢的歌"):$"{s.Track.Artist} · {s.Track.Album}";
        vm.Status=s is null?UiText.T("等待可用播放器"):UiText.F($"已连接 · {(s.Status==PlayState.Playing?UiText.T("正在播放"):s.Status==PlayState.Paused?UiText.T("已暂停"):UiText.T("已停止"))}")+" · "+(PlaybackSessions.IsApple(s.SessionId)?"Apple Music":s.SessionId);
        UpdateSeekCapability(s);ValidateSeek(s);
        vm.CanPlay=s is not null && (s.Status==PlayState.Playing?s.CanPause:s.CanPlay); vm.CanNext=s?.CanNext==true;vm.CanPrevious=s?.CanPrevious==true;vm.CanSeek=CanSeek(s);
        vm.IsPlaying=s?.Status==PlayState.Playing;
        vm.LyricStatus=DisplayLyricsStatus();vm.Duration=s?.Track.DurationMs is >0 and var duration && double.IsFinite(duration)?duration:1;
        overlay.RefreshTranslationToggle();
        overlay.RefreshOffsetDisplay();
        RefreshMainTranslationToggle();
        ChineseScriptHost.Visibility=ChineseScriptVisibility.ShouldShow(coordinator.Document,settings.ShowChineseTranslation)?Visibility.Visible:Visibility.Collapsed;
        ApplyFooterLayout();
        vm.Library=UiText.Status(coordinator.LibraryStatus.ToString())+"\n"+UiText.Status(coordinator.ArtworkStatus.ToString());
        if(playbackBridge.ObserveSharedQueueContext()){playbackSidebar.SharedQueueInvalidated(true);musicLibrary?.SharedQueueInvalidated(true);}
        musicLibrary?.SetNowPlaying(coordinator.ActiveTrack,s?.Status==PlayState.Playing);
        musicLibrary?.ObserveArtworkProgress(coordinator.ArtworkStatus);
        playbackSidebar.ObserveTrack(coordinator.ActiveTrack);playbackSidebar.ObserveArtwork(coordinator.ArtworkStatus);
        vm.LibraryLabel=coordinator.LibraryStatus.Total>0?UiText.F($"资料库 {coordinator.LibraryStatus.Cached}/{coordinator.LibraryStatus.Total}"):UiText.T("资料库");
        vm.Offset=UiText.F($"歌词偏移 {(coordinator.Binding?.OffsetMs ?? 0)/1000:+0.0;-0.0;0.0} 秒");
        if(!ReferenceEquals(displayed,coordinator.Document) || !ReferenceEquals(displayedTranslation,coordinator.Translation) || displayedTranslationEnabled!=settings.ShowChineseTranslation || displayedChineseScript!=ChineseScriptDisplay.Normalize(settings.ChineseScript))BuildLyrics();
        if(EmptyState.Visibility==Visibility.Visible)EmptyHint.Text=vm.LyricStatus;
        RefreshMainTypography();
        Tick();
    }
    void BuildLyrics()
    {
        lastDisplayedPosSec=long.MinValue;
        bool sameDocument=ReferenceEquals(displayed,coordinator.Document);double previousScroll=LyricsScroll.VerticalOffset;var browsingUntil=manualUntil;
        StopLyricScrollAnimation();
        for(int i=0;i<lyricBlocks.Count;i++)ClearLyricRowClocks(lyricBlocks[i],translationBlocks[i]);
        displayed=coordinator.Document;displayedTranslation=coordinator.Translation;displayedTranslationEnabled=settings.ShowChineseTranslation;currentIndex=-2;lyricBlocks.Clear();translationBlocks.Clear();LyricLines.Children.Clear();
        InvalidateMainTypography();
        displayedChineseScript=ChineseScriptDisplay.Normalize(settings.ChineseScript);
        displayOriginalLines=displayed is null?[]:displayed.IsSynced?displayed.Groups.Select(g=>g.Text).ToArray():displayed.Raw.Split('\n');
        displayTranslationLines=displayed?.IsSynced==true?Enumerable.Range(0,displayed.Groups.Count).Select(i=>displayedTranslation?.TextAt(i)??"").ToArray():[];
        try
        {
            // Convert once per document/preference update, never on the playback timer.
            var originals=ChineseScriptDisplay.ConvertOriginals(displayOriginalLines,displayedChineseScript);
            var translations=displayTranslationLines.Select(t=>LumaLyrics.Windows.ChineseScriptConverter.Convert(t,displayedChineseScript)).ToArray();
            displayOriginalLines=originals;displayTranslationLines=translations;
        }
        catch(InvalidOperationException ex){store.Logger.Warn("Lyrics","Chinese script conversion unavailable",ex);vm.LyricStatus=UiText.T("简繁转换暂不可用，已按原文显示。");}
        bool empty=displayed is null || displayed.Instrumental || string.IsNullOrWhiteSpace(displayed.Raw);
        bool instrumental=displayed?.Instrumental==true;
        overlay.SetInstrumental(instrumental);
        EmptyState.Visibility=empty&&!instrumental?Visibility.Visible:Visibility.Collapsed;
        LyricsScroll.Visibility=instrumental?Visibility.Collapsed:Visibility.Visible;ReturnButton.Visibility=Visibility.Collapsed;
        if(empty)return;
        foreach(var text in displayOriginalLines)
        {
            string translation=displayedTranslationEnabled && displayed!.IsSynced?displayTranslationLines[lyricBlocks.Count]:"";
            bool paired=translation.Length>0;
            var line=new TextBlock{Text=string.IsNullOrWhiteSpace(text)?" ":text,TextWrapping=TextWrapping.Wrap,
                RenderTransform=new ScaleTransform(),RenderTransformOrigin=new(0,paired?.75:.5)};
            line.SetResourceReference(TextBlock.FontFamilyProperty,"LyricFont");
            var translated=new TextBlock{Text=translation,TextWrapping=TextWrapping.Wrap,RenderTransform=new ScaleTransform(),
                RenderTransformOrigin=new(0,.25),Visibility=paired?Visibility.Visible:Visibility.Collapsed};
            translated.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
            if(paired){var pair=new StackPanel();pair.Children.Add(line);pair.Children.Add(translated);LyricLines.Children.Add(pair);}else LyricLines.Children.Add(line);
            lyricBlocks.Add(line);translationBlocks.Add(translated);
        }
        if(sameDocument){manualUntil=browsingUntil;scrollProgrammatically=true;LyricsScroll.ScrollToVerticalOffset(previousScroll);scrollProgrammatically=false;}
        else{LyricsScroll.ScrollToTop();manualUntil=DateTime.MinValue;}
    }
    internal void SetOverlayChineseTranslation(bool enabled)=>coordinator.SetTranslationVisibility(enabled);
    void Tick()
    {
        var s=coordinator.Snapshot; var p=coordinator.Position;
        bool mainVisible=IsVisible && WindowState!=WindowState.Minimized;
        if(mainVisible)
        {
            bool editing=SeekSlider.IsEditing;
            double? displayPos=editing?SeekSlider.Value:seekPending?seekTarget:p;
            long posSec=displayPos.HasValue?(long)Math.Floor(Math.Max(0,displayPos.Value)/1000):-1;
            long durSec=s?.Track.DurationMs is >0 and var duration && double.IsFinite(duration)?(long)Math.Floor(duration/1000):-1;
            if(editing || !lastMainVisible || posSec!=lastDisplayedPosSec || durSec!=lastDisplayedDurSec)
            {
                static string TimeText(long seconds)=>seconds<0?"--:--":TimeSpan.FromSeconds(seconds).ToString(seconds>=3600?@"h\:mm\:ss":@"mm\:ss");
                vm.Time=$"{TimeText(posSec)} / {TimeText(durSec)}";
                lastDisplayedPosSec=posSec;
                lastDisplayedDurSec=durSec;
            }
            if(!editing && !seekPending)
            {
                double nextPos=p??0;
                if(!lastMainVisible || s?.Status!=PlayState.Playing || Math.Abs(nextPos-vm.Position)>=100 || nextPos==0)
                    vm.Position=nextPos;
                // A canceled local edit may leave the binding target out of sync.
                if(SeekSlider.Value!=vm.Position)SeekSlider.GetBindingExpression(System.Windows.Controls.Primitives.RangeBase.ValueProperty)?.UpdateTarget();
            }
            int qualityKind=s is null?0:p.HasValue?1:2;
            if(!lastMainVisible || qualityKind!=lastQualityKind)
            {
                vm.Quality=qualityKind switch
                {
                    0=>UiText.T("尚无播放时间轴"),
                    1=>UiText.T("GSMTC · 整秒位置插值 · B 级兼容"),
                    _=>UiText.T("同步受限 · 当前无可信播放位置")
                };
                lastQualityKind=qualityKind;
            }
        }
        if(s?.Status==PlayState.Paused) { if(pausedSince==DateTime.MinValue)pausedSince=DateTime.UtcNow; }else pausedSince=DateTime.MinValue;
        overlay.SetPauseFade(!overlay.AppearanceEditing && settings.FadeOnPause && pausedSince!=DateTime.MinValue && DateTime.UtcNow-pausedSince>TimeSpan.FromSeconds(10));
        int index=displayed?.IsSynced==true && p.HasValue?displayed.FindIndex(p.Value,coordinator.Binding?.OffsetMs ?? 0,settings.GlobalOffsetMs):-1;
        bool blankActive=s?.Status==PlayState.Playing && displayed?.IsSynced==true && !displayed.Instrumental && p.HasValue && !overlay.AppearanceEditing;
        bool isBlankInterval=index<0 || index>=displayOriginalLines.Length || string.IsNullOrWhiteSpace(displayOriginalLines[index]);
        overlay.SetBlankHidden(blankHideTracker.Update(blankActive,isBlankInterval,s?.Track.Fingerprint,settings.OverlayBlankHideSeconds,DateTime.UtcNow));
        if(index!=currentIndex)
        {
            int old=currentIndex;currentIndex=index;
            StyleLyricLines(old,index,boundaryTransition:old>=-1 && (old>=0 || index>=0));
            if(index>=0 && DateTime.UtcNow>=manualUntil)CenterLine(Math.Abs(index-old)>2);
        }
        if(DateTime.UtcNow>=manualUntil && ReturnButton.Visibility==Visibility.Visible) {ReturnButton.Visibility=Visibility.Collapsed;CenterLine(true);}
        if(displayed?.Instrumental==true) {vm.Current="";vm.Next="";}
        else if(displayed?.IsSynced==true && p.HasValue) {vm.Current=index>=0?displayOriginalLines[index]:UiText.T("前奏");vm.Next=index+1<displayOriginalLines.Length?displayOriginalLines[index+1]:"";}
        else {vm.Current=s?.Track.Title ?? UiText.T("浮光歌词");vm.Next=displayed is null?UiText.T("等待歌词"):displayed.IsSynced?UiText.T("同步受限 · 请在主窗口浏览"):UiText.T("静态歌词 · 请在主窗口浏览");}
        bool translate=settings.ShowChineseTranslation && displayed?.Instrumental!=true && displayed?.IsSynced==true && p.HasValue;
        vm.CurrentTranslation=translate && index>=0?displayTranslationLines[index]:"";
        vm.NextTranslation=translate && index+1<displayTranslationLines.Length?displayTranslationLines[index+1]:"";
        SyncImmersiveLyrics();
        var desired=s?.Status==PlayState.Playing && (mainVisible||overlay.IsVisible||ImmersiveVisible)?33:500;
        if(timer.Interval.TotalMilliseconds!=desired)timer.Interval=TimeSpan.FromMilliseconds(desired);
        lastMainVisible=mainVisible;
    }
    public static readonly DependencyProperty AnimatedOffsetProperty=DependencyProperty.Register("AnimatedOffset",typeof(double),typeof(MainWindow),new PropertyMetadata(0d,(d,e)=>{var w=(MainWindow)d;w.scrollProgrammatically=true;w.LyricsScroll.ScrollToVerticalOffset((double)e.NewValue);w.scrollProgrammatically=false;}));
    void StyleLyricLines(int oldIndex,int newIndex,bool boundaryTransition=false)
    {
        if(lyricBlocks.Count==0)return;
        bool lineChange=(oldIndex>=0 && newIndex>=0) || (boundaryTransition && (oldIndex>=0 || newIndex>=0));
        bool motion=lineChange && !settings.ReduceMotion && SystemParameters.ClientAreaAnimation;
        var design=ThemeDesign.For(settings.UiTheme);
        var typography=MainTypography;ApplyMainTypographyIfNeeded(typography);
        var textColor=((SolidColorBrush)FindResource("TextBrush")).Color;
        var mutedColor=((SolidColorBrush)FindResource("MutedBrush")).Color;
        var duration=TimeSpan.FromMilliseconds(260);
        var ease=motion?new QuarticEase{EasingMode=EasingMode.EaseOut}:null;

        void StyleRow(int i)
        {
            var line=lyricBlocks[i];
            var translated=translationBlocks[i];
            bool paired=translated.Visibility==Visibility.Visible, active=i==newIndex;
            var color=active?textColor:mutedColor;
            if(!motion)ClearLyricRowClocks(line,translated);
            if(!lineChange)
            {
                line.FontSize=typography.Size is {} customSize?Math.Clamp(customSize*playbackTextScale,18,96):Math.Clamp(34*playbackTextScale*design.LyricScale,27,38.08);
                line.LineHeight=line.FontSize*1.45;
                line.FontWeight=DesktopLyricFontRendering.Weight(typography,design.Id);
                line.Margin=paired?new Thickness(0):new Thickness(0,0,0,14*playbackTextScale);
                translated.FontSize=typography.Size is {} selectedSize?Math.Max(12,selectedSize*19/34*playbackTextScale):19*playbackTextScale;
                translated.LineHeight=translated.FontSize*1.5;
                translated.Margin=new(0,2,0,16*playbackTextScale);
                line.Foreground=new SolidColorBrush(color);
            }
            var brush=(SolidColorBrush)line.Foreground;
            double scale=active?1:.76;
            double opacity=active?1:ThemeManager.Current.IsDark?.58:.72;
            double translationOpacity=active?.95:.62;
            void SetBaseValues()
            {
                SetBaseEmphasis(line,scale,opacity);
                SetBaseEmphasis(translated,scale,translationOpacity);
                brush.Color=color;
            }
            if(!motion){SetBaseValues();return;}

            // Each replacement starts from the effective values of this row's current clocks.
            var generation=new object();
            line.Tag=generation;
            AnimateEmphasis(line,scale,opacity);
            if(paired)AnimateEmphasis(translated,scale,translationOpacity);
            var tint=new ColorAnimation(brush.Color,color,duration){EasingFunction=ease};
            tint.Completed+=(_,_)=>
            {
                if(!ReferenceEquals(line.Tag,generation))return;
                SetBaseValues();
                ClearLyricRowClocks(line,translated);
            };
            brush.BeginAnimation(SolidColorBrush.ColorProperty,tint);
        }

        void AnimateEmphasis(TextBlock block,double size,double opacity)
        {
            DoubleAnimation To(double from,double to)=>new(from,to,duration){EasingFunction=ease};
            var transform=(ScaleTransform)block.RenderTransform;
            transform.BeginAnimation(ScaleTransform.ScaleXProperty,To(transform.ScaleX,size));
            transform.BeginAnimation(ScaleTransform.ScaleYProperty,To(transform.ScaleY,size));
            block.BeginAnimation(OpacityProperty,To(block.Opacity,opacity));
        }

        if(lineChange)
        {
            if(oldIndex>=0 && oldIndex<lyricBlocks.Count)StyleRow(oldIndex);
            if(newIndex>=0 && newIndex<lyricBlocks.Count && newIndex!=oldIndex)StyleRow(newIndex);
        }
        else for(int i=0;i<lyricBlocks.Count;i++)StyleRow(i);
    }
    static void SetBaseEmphasis(TextBlock block,double size,double opacity)
    {
        var transform=(ScaleTransform)block.RenderTransform;
        transform.ScaleX=transform.ScaleY=size;
        block.Opacity=opacity;
    }
    static void ClearLyricRowClocks(TextBlock line,TextBlock translated)
    {
        static void ClearEmphasis(TextBlock block)
        {
            if(block.HasAnimatedProperties)block.BeginAnimation(OpacityProperty,null);
            if(block.RenderTransform is ScaleTransform {HasAnimatedProperties:true} transform)
            {
                transform.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                transform.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            }
        }
        line.Tag=null;
        ClearEmphasis(line);
        ClearEmphasis(translated);
        // Translations share the theme's frozen MutedBrush. Only originals own a tint clock.
        if(line.Foreground is SolidColorBrush {HasAnimatedProperties:true} brush)brush.BeginAnimation(SolidColorBrush.ColorProperty,null);
    }
    void CenterLine(bool jump)
    {
        if(currentIndex<0 || currentIndex>=lyricBlocks.Count)return;
        var target=lyricBlocks[currentIndex];
        if(jump || !target.IsMeasureValid || !target.IsArrangeValid)LyricLines.UpdateLayout();
        // The pivot stays fixed while the glyphs scale. Recover the unscaled layout top from it.
        double pivot=target.ActualHeight*target.RenderTransformOrigin.Y;
        double top=target.TranslatePoint(new Point(0,pivot),LyricLines).Y-pivot;
        double offset=Math.Clamp(top+LyricLines.Margin.Top-LyricsScroll.ViewportHeight*.38,0,LyricsScroll.ScrollableHeight);
        int version=++scrollAnimationVersion;
        if(jump || settings.ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            SetValue(AnimatedOffsetProperty,offset);
            BeginAnimation(AnimatedOffsetProperty,null);
            scrollProgrammatically=true;LyricsScroll.ScrollToVerticalOffset(offset);scrollProgrammatically=false;
            return;
        }
        var animation=new DoubleAnimation(LyricsScroll.VerticalOffset,offset,TimeSpan.FromMilliseconds(360)){
            EasingFunction=new QuarticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
        };
        animation.Completed+=(_,_)=>{if(version==scrollAnimationVersion)BeginAnimation(AnimatedOffsetProperty,null);};
        var clock=animation.CreateClock();
        ApplyAnimationClock(AnimatedOffsetProperty,clock);
        clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
        SetValue(AnimatedOffsetProperty,offset);
    }
    void StopLyricScrollAnimation()
    {
        ++scrollAnimationVersion;
        if(DependencyPropertyHelper.GetValueSource(this,AnimatedOffsetProperty).IsAnimated)
            SetValue(AnimatedOffsetProperty,LyricsScroll.VerticalOffset);
        BeginAnimation(AnimatedOffsetProperty,null);
    }
    void ManualScroll(object s,MouseWheelEventArgs e) {manualUntil=DateTime.UtcNow.AddSeconds(8);ReturnButton.Visibility=Visibility.Visible;StopLyricScrollAnimation();}
    void LyricsScrollChanged(object s,ScrollChangedEventArgs e) {if(!scrollProgrammatically && LyricsScroll.IsMouseCaptureWithin){manualUntil=DateTime.UtcNow.AddSeconds(8);ReturnButton.Visibility=Visibility.Visible;}}
    void ReturnClicked(object s,RoutedEventArgs e) {ShowLyricsPage();manualUntil=DateTime.MinValue;ReturnButton.Visibility=Visibility.Collapsed;CenterLine(true);}
    internal void SetArtwork(byte[]? bytes)=>ApplyDecodedArtwork(DecodedArtwork.Decode(bytes,(message,ex)=>store.Logger.Warn("Artwork",message,ex)));
    void ApplyDecodedArtwork(DecodedArtwork decoded)
    {
        var previous=Artwork.Source;
        int version=++artworkFadeVersion;
        ArtworkOutgoing.BeginAnimation(OpacityProperty,null);
        Artwork.Source=decoded.Image;
        CoverPlaceholder.Visibility=decoded.Image is null?Visibility.Visible:Visibility.Collapsed;
        artworkPalette=decoded.Palette;
        ArtworkOutgoing.Opacity=0;
        if(!settings.ReduceMotion && SystemParameters.ClientAreaAnimation && previous is not null && !ReferenceEquals(previous,decoded.Image))
        {
            ArtworkOutgoing.Source=previous;
            var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(280)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
            };
            fade.Completed+=(_,_)=>
            {
                if(version!=artworkFadeVersion)return;
                ArtworkOutgoing.BeginAnimation(OpacityProperty,null);
                ArtworkOutgoing.Source=null;
                ArtworkOutgoing.Opacity=0;
            };
            var clock=fade.CreateClock();
            ArtworkOutgoing.ApplyAnimationClock(OpacityProperty,clock);
            clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
        }
        else ArtworkOutgoing.Source=null;
        playbackSidebar.View.SetCurrentArtwork(coordinator.ActiveTrack,Artwork.Source);
        ThemeManager.Apply(settings.UiTheme,artworkPalette,animate:!settings.ReduceMotion,applicationScope:Resources);
        StyleLyricLines(-1,currentIndex);
    }
    void OnSize(object s,SizeChangedEventArgs e)
    {
        ApplyPlaybackLayout();
    }
    public void Restore() {Show();WindowState=WindowState.Normal;Activate();NativeWindow.ClampVisible(this);}
    public void ToggleOverlay() {if(overlay.IsVisible)overlay.Hide();else {overlay.Show();overlay.HandleDisplayChanged();overlay.EnsureVisibleBounds();}settings.OverlayVisible=overlay.IsVisible;coordinator.SaveSettings();}
    void ToggleOverlayClicked(object s,RoutedEventArgs e)=>ToggleOverlay();
    async void PlayClicked(object s,RoutedEventArgs e)=>await ControlAsync(coordinator.Snapshot?.Status==PlayState.Playing?"pause":"play");
    async void NextClicked(object s,RoutedEventArgs e)=>await ControlAsync("next");
    async void PreviousClicked(object s,RoutedEventArgs e)=>await ControlAsync("previous");
    async Task ControlAsync(string action,double? position=null) {if(coordinator.Snapshot is not { } expected)return;if(!await coordinator.Source.ControlAsync(action,position,expected))MessageBox.Show(this,UiText.T("播放器未接受此操作。"),UiText.T("浮光歌词"));}
    internal async Task ControlOverlayPlaybackAsync(string action)
    {
        var snapshot=coordinator.Snapshot;if(snapshot is null)return;
        if(action=="toggle")action=snapshot.Status==PlayState.Playing?"pause":"play";
        bool allowed=action switch{"previous"=>snapshot.CanPrevious,"next"=>snapshot.CanNext,"pause"=>snapshot.CanPause,"play"=>snapshot.CanPlay,_=>false};
        if(allowed)await ControlAsync(action);
    }
    internal (bool Available,double OffsetMs) GetOverlayOffsetState()=>(coordinator.Binding is not null,coordinator.Binding?.OffsetMs ?? 0);
    internal void AdjustOverlayOffset(double deltaMs)=>coordinator.SetOffset((coordinator.Binding?.OffsetMs ?? 0)+deltaMs);
    internal void ResetOverlayOffset()=>coordinator.SetOffset(0);
    void EarlierClicked(object s,RoutedEventArgs e)=>AdjustOverlayOffset(-100);
    void LaterClicked(object s,RoutedEventArgs e)=>AdjustOverlayOffset(100);
    void ResetOffsetClicked(object s,RoutedEventArgs e)=>ResetOverlayOffset();
    async void RetryClicked(object s,RoutedEventArgs e)=>await coordinator.LookupAsync(true);
    void ImportClicked(object s,RoutedEventArgs e)=>new ImportWindow(coordinator,null){Owner=this}.ShowDialog();
    void OnDragOver(object s,DragEventArgs e) {e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;}
    void OnDrop(object s,DragEventArgs e) {if(e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length>0)new ImportWindow(coordinator,files[0]){Owner=this}.ShowDialog();}
    void CandidatesClicked(object s,RoutedEventArgs e)=>new CandidateWindow(coordinator){Owner=this}.ShowDialog();
    void SettingsClicked(object s,RoutedEventArgs e)
    {
        if(settingsWindow is not null){if(settingsWindow.IsVisible)settingsWindow.Activate();return;}
        CloseEmbeddedPage();
        var window=settingsWindow=new SettingsWindow(coordinator,id=>SelectUiTheme(id),embedded:true){Owner=this};
        window.Closed+=(_,_)=>{settingsWindow=null;if(quitting)return;SelectUiTheme(settings.UiTheme,false);overlay.ApplyStyle();RegisterHotkeys();coordinator.SaveSettings();Tick();};
        ShowEmbeddedPage(window,SettingsNav);
    }
    public void ShowAppearance(Window? dialogOwner=null)
    {
        var preferences=dialogOwner as SettingsWindow;
        if(preferences is null){SettingsClicked(this,new());preferences=settingsWindow!;}
        preferences.SelectOverlayTab();preferences.BeginAppearanceEditing();
        if(preferences.WindowState==WindowState.Minimized)preferences.WindowState=WindowState.Normal;
        if(preferences.IsVisible)preferences.Activate();
    }
    internal AppearanceEditor CreateAppearanceEditor()
    {
        var editor=new AppearanceEditor(settings,overlay.PreviewAppearance,coordinator.SaveSettings,()=>overlay.MaterialStatus);
        editor.EditingStarted+=()=>{
            if(appearanceWindow is not null && !ReferenceEquals(editor,appearanceWindow))appearanceWindow.Close();
            appearanceWindow=editor;overlay.BeginAppearanceEditing();
        };
        editor.Completed+=()=>{
            if(!ReferenceEquals(editor,appearanceWindow))return;
            appearanceWindow=null;overlay.EndAppearanceEditing();if(!quitting)coordinator.SaveSettings();
        };
        return editor;
    }
    void DiagnosticsClicked(object s,RoutedEventArgs e)
    {
        CloseEmbeddedPage();
        ShowEmbeddedPage(new DiagnosticsWindow(coordinator,store,hotkeyError,embedded:true){Owner=this},DiagnosticsNav);
    }
    void LibraryClicked(object s,RoutedEventArgs e)
    {
        SettingsClicked(this,new());var preferences=settingsWindow!;preferences.SelectLibraryTab();
        if(preferences.WindowState==WindowState.Minimized)preferences.WindowState=WindowState.Normal;
        if(preferences.IsVisible)preferences.Activate();
    }
    void PowerModeChanged(object s,PowerModeChangedEventArgs e) {if(e.Mode==PowerModes.Resume)Dispatcher.BeginInvoke(()=>coordinator.Resume());}
    void DisplayChanged(object? s,EventArgs e)=>Dispatcher.BeginInvoke(()=>{if(quitting)return;NativeWindow.ClampVisible(this);overlay.HandleDisplayChanged();});
    void OnClosing(object? s,CancelEventArgs e) {if(quitting)return;e.Cancel=true;if(settings.CloseToTray && CanRecoverOverlay){Hide();coordinator.SaveSettings();}else _=QuitAsync();}
    public async Task QuitAsync()
    {
        if(quitting)return;quitting=true;seekProbe?.Cancel();seekCancellation?.Cancel();SeekSlider.CancelEdit();timer.Stop();hotkeys?.Dispose();DisposeTray();SystemEvents.PowerModeChanged-=PowerModeChanged;SystemEvents.DisplaySettingsChanged-=DisplayChanged;
        coordinator.DecodedArtworkChanged-=ApplyDecodedArtwork;
        ++artworkFadeVersion;ArtworkOutgoing.BeginAnimation(OpacityProperty,null);ArtworkOutgoing.Source=null;
        StopLyricScrollAnimation();
        for(int i=0;i<lyricBlocks.Count;i++)ClearLyricRowClocks(lyricBlocks[i],translationBlocks[i]);
        playbackBridge.HandoffStarting-=SharedQueueHandoffStarted;playbackBridge.HandoffCompleted-=SharedQueueHandoffCompleted;playbackSidebar.Dispose();musicLibrary?.Dispose();playbackBridge.DisposeSharedQueue();appearanceWindow?.Close();CloseEmbeddedPage();settingsWindow?.Close();immersiveWindow?.Close();overlay.Close();await coordinator.DisposeAsync();Close();System.Windows.Application.Current.Shutdown();
    }
    async Task CaptureAsync(string directory)
    {
        // Capture actual WPF clients. The explicit motion demo uses self-authored text, never player metadata.
        Directory.CreateDirectory(directory);
        var motionChecks=await VisualVerification.RunAsync(this,directory);
        var savedAppearance=OverlayAppearance.From(settings);
        (savedAppearance with{TwoLines=true}).Apply(settings);overlay.ApplyStyle();overlay.ResetPosition();double beforeY=overlay.CurrentScreenY;
        (savedAppearance with{TwoLines=false}).Apply(settings);overlay.ApplyStyle();double afterY=overlay.CurrentScreenY;
        motionChecks["singleLineKeepsCurrentLyricScreenY"]=Math.Abs(beforeY-afterY)<=1;
        motionChecks["currentLineYBefore"]=beforeY;motionChecks["currentLineYAfter"]=afterY;
        motionChecks["singleLineWindowCentered"]=Math.Abs(overlay.CurrentCenterOffset)<1;
        overlay.ResetPosition();motionChecks["singleLineDefaultMatchesTwoLineAnchor"]=Math.Abs(beforeY-overlay.CurrentScreenY)<=2;
        VisualVerification.Save(overlay,Path.Combine(directory,"single-line.png"));
        savedAppearance.Apply(settings);overlay.ApplyStyle();
        motionChecks["mainSliderUsesSharedTemplate"]=SeekSlider.Style==FindResource("LumaSliderStyle") || SeekSlider.Style?.BasedOn==FindResource("LumaSliderStyle");
        File.WriteAllText(Path.Combine(directory,"motion-check.json"),System.Text.Json.JsonSerializer.Serialize(motionChecks,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        static void Capture(Window window,string path)
        {
            window.UpdateLayout();var dpi=VisualTreeHelper.GetDpi(window);
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(window.ActualHeight*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);bmp.Render(window);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));using var f=File.Create(path);png.Save(f);
        }
        Capture(this,Path.Combine(directory,"main-window.png"));
        bool visible=overlay.IsVisible;var original=OverlayAppearance.From(settings);
        if(!visible)overlay.Show();overlay.SetLocked(true,false);
        var appearance=new AppearanceWindow(settings,overlay.PreviewAppearance,coordinator.SaveSettings,()=>overlay.MaterialStatus){Owner=this};appearance.Show();
        var appearanceChecks=new Dictionary<string,object?>();
        appearanceChecks["controls"]=appearance.VerifyControls();
        foreach(var theme in OverlayThemes.All)
        {
            appearance.PreviewTheme(theme);await Task.Delay(150);
            string name=theme.Tag.ToLowerInvariant();Capture(overlay,Path.Combine(directory,$"overlay-{name}.png"));
            appearanceChecks[name]=new{blurRequested=overlay.BlurAccepted,overlay.MaterialStatus,width=overlay.ActualWidth,height=overlay.ActualHeight,settings.OverlayFontSize};
            if(theme.Tag=="GLASS")Capture(appearance,Path.Combine(directory,"appearance.png"));
            if(theme.Tag=="LIGHT")Capture(appearance,Path.Combine(directory,"appearance-material.png"));
            if(theme.Tag=="FROST")Capture(appearance,Path.Combine(directory,"appearance-frost.png"));
        }
        appearance.SelectLayoutTab();await Task.Delay(100);Capture(appearance,Path.Combine(directory,"appearance-layout.png"));
        appearanceChecks["noBlurAfterTransparentTheme"]=!overlay.BlurAccepted;
        appearance.Close();appearanceChecks["cancelRestoredAppearance"]=original==OverlayAppearance.From(settings);
        var saveWindow=new AppearanceWindow(settings,overlay.PreviewAppearance,coordinator.SaveSettings,()=>overlay.MaterialStatus){Owner=this};saveWindow.Show();
        var large=OverlayThemes.All[3].Appearance with{FontSize=96,Width=360,TwoLines=false,Animations=false,TransitionMs=340};saveWindow.PreviewOptions(large);await Task.Delay(100);saveWindow.Save();
        appearanceChecks["appearanceSavedAndReloaded"]=OverlayAppearance.From(store.Load())==large.Normalize();
        appearanceChecks["largeFontWindowWithinBounds"]=overlay.ActualWidth==360 && overlay.ActualHeight<=640 && overlay.ActualHeight>=96;
        original.Apply(settings);overlay.ApplyStyle();coordinator.SaveSettings();overlay.SetLocked(false);if(!visible)overlay.Hide();
        File.WriteAllText(Path.Combine(directory,"appearance-check.json"),System.Text.Json.JsonSerializer.Serialize(appearanceChecks,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        var candidates=new CandidateWindow(coordinator){Owner=this};candidates.Show();await Task.Delay(100);Capture(candidates,Path.Combine(directory,"candidates.png"));candidates.Close();
        var library=new LibraryWindow(coordinator){Owner=this};library.Show();await Task.Delay(100);Capture(library,Path.Combine(directory,"library.png"));library.Close();
        var s=coordinator.Snapshot;
        File.WriteAllText(Path.Combine(directory,"runtime-check.json"),System.Text.Json.JsonSerializer.Serialize(new{os=Environment.OSVersion.ToString(),source=s?.SessionId,s?.Generation,s?.Revision,state=s?.Status.ToString(),position=coordinator.Position,quality=coordinator.Quality.ToString(),lyrics=coordinator.Document?.IsSynced,groups=coordinator.Document?.Groups.Count,tray=CanRecoverOverlay,hotkeys=hotkeyError,dpi=VisualTreeHelper.GetDpi(this).PixelsPerInchX,screens=Forms.Screen.AllScreens.Select(x=>new{x.Bounds,x.WorkingArea}),capture="WPF live client-area visual tree"},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    }
    async Task VerifyImportAsync(string file,string directory)
    {
        var checks=new Dictionary<string,object?>();
        var track=coordinator.ActiveTrack;
        checks["liveSession"]=coordinator.Snapshot is not null;checks["networkCandidates"]=coordinator.Candidates.Count;
        checks["automaticallyImportedBeforeFixture"]=coordinator.Binding?.Manual==false;
        checks["automaticSource"]=coordinator.Binding?.Source;
        checks["libraryTracks"]=coordinator.LibraryStatus.Total;
        if(track is not null)
        {
            // Explicit verification mode uses a separate data root and self-authored fixture.
            coordinator.Import(track,File.ReadAllText(file),"自写测试歌词 · QA",false);
            checks["importedTimedGroups"]=coordinator.Document?.Groups.Count;
            coordinator.SetOffset(100);checks["offsetSaved"]=coordinator.Binding?.OffsetMs==100;
            var id=coordinator.Binding?.Id;await coordinator.LookupAsync(false);
            checks["bindingRetainedAfterLookup"]=coordinator.Binding?.Id==id;
            coordinator.ClearCache();checks["manualRetainedAfterCleanup"]=coordinator.Binding?.Manual==true;
            coordinator.SetOffset(0);
        }
        if(!overlay.IsVisible)overlay.Show();overlay.SetLocked(true,false);checks["nativeTransparentFlagEnabled"]=NativeWindow.IsClickThrough(overlay);
        overlay.SetLocked(false);checks["nativeTransparentFlagRestored"]=!NativeWindow.IsClickThrough(overlay);
        checks["trayAvailable"]=CanRecoverOverlay;checks["hotkeysRegistered"]=string.IsNullOrEmpty(hotkeyError);
        Hide();checks["mainHiddenOverlayVisible"]=!IsVisible&&overlay.IsVisible;Restore();coordinator.SaveSettings();
        Directory.CreateDirectory(directory);File.WriteAllText(Path.Combine(directory,"verification.json"),System.Text.Json.JsonSerializer.Serialize(checks,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    }
}
