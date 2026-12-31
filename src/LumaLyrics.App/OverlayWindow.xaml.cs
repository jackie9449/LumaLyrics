using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Windows.Interop;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;
public partial class OverlayWindow : Window
{
    readonly MainWindow owner; readonly AppSettings settings;
    readonly Func<string,Task> transport;
    readonly Func<(bool Available,double OffsetMs)> offsetState;
    readonly Action<double?> adjustOffset;
    internal Task? ActiveTransport {get;private set;}
    public bool IsLocked { get; private set; }
    bool firstLock=true,placed;
    bool instrumental,blankHidden;
    bool darkAdaptiveText,contrastSampling;
    CancellationTokenSource? contrastCancellation;
    readonly DispatcherTimer contrastTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    bool appearanceEditing,visibleBeforeEditing,visibilityPreferenceBeforeEditing;
    bool pauseFaded;
    int opacityVersion,toolbarFadeVersion;
    bool interactiveMove,closed,transportBusy,keyboardControls;
    bool syncingTranslationToggle=true,syncingOffsetToggle;
    bool heightAnimating;
    double heightAnimFrom,heightAnimTo,heightAnimDurationMs;
    System.Diagnostics.Stopwatch? heightAnimWatch;
    readonly DispatcherTimer heightAnimTimer=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(16)};
    HwndSource? nativeSource;
    double opacityBeforeEditing;
    double stylePositionRemainder;
    bool placingStyle;
    OverlayAppearance? previewAppearance;
    OverlayAppearance CurrentAppearance=>previewAppearance??OverlayAppearance.From(settings);
    bool IsSuppressed=>instrumental || (blankHidden && !appearanceEditing);
    internal bool BlankHidden=>blankHidden;
    internal bool IsHeightAnimating=>heightAnimating;
    internal bool HeightEasingDisabled {get;set;}
    internal bool CanDrag=>!IsSuppressed && (!IsLocked || appearanceEditing);
    internal bool AppearanceEditing=>appearanceEditing;
    internal bool GlassHostVisible=>backdrop.HostVisible;
    internal bool GlassUsingEffectPipeline=>backdrop.GlassUsingEffectPipeline;
    internal bool UsingLiquidRefraction=>backdrop.UsingLiquidRefraction;
    internal LiquidRefractionFallbackReason RefractionFallbackReason=>backdrop.RefractionFallbackReason;
    internal string? RefractionError=>backdrop.RefractionError;
    internal void SetVerificationFrameTiming(Action<double> sink,Action<long>? presented=null)=>backdrop.SetVerificationFrameTiming(sink,presented);
    internal void FreezeForSyntheticCapture()=>backdrop.FreezeForSyntheticCapture();
    internal long RefractionCapturedFrames=>backdrop.RefractionCapturedFrames;
    internal long RefractionUniqueFrames=>backdrop.RefractionUniqueFrames;
    internal long RefractionRenderedFrames=>backdrop.RefractionRenderedFrames;
    internal bool DisplayAffinityApplied=>backdrop.DisplayAffinityApplied;
    internal RegionLuminanceSummary? LatestRegionLuminance=>backdrop.LatestRegionLuminance;
    internal void SimulateRefractionFallback(LiquidRefractionFallbackReason reason)=>backdrop.SimulateRefractionFallback(reason);
    internal float GlassBlurAmount=>backdrop.GlassBlurAmount;
    internal float GlassSaturation=>backdrop.GlassSaturation;
    internal string? GlassEffectError=>backdrop.GlassEffectError;
    internal bool GlassHostInputTransparent=>backdrop.HostInputTransparent;
    internal nint GlassHostHandle=>backdrop.HostHandle;
    internal float GlassHostOpacity=>backdrop.HostOpacity;
    internal (long Samples,long Geometry,long Regions,long Positions) MovementWork=>(OverlayAmbientContrast.SampleCount,backdrop.GeometryUpdates,backdrop.RegionUpdates,backdrop.PositionUpdates);
    internal bool InteractiveMove=>interactiveMove;
    readonly DispatcherTimer toolbarDelay=new(){Interval=TimeSpan.FromMilliseconds(160)};
    readonly NativeBackdrop backdrop;
    public string MaterialStatus=>backdrop.Status;
    public bool BlurAccepted=>backdrop.Accepted;
    public OverlayWindow(MainWindow owner,PlayerViewModel vm,AppSettings settings,Func<string,Task>? transport=null,Func<(bool Available,double OffsetMs)>? offsetState=null,Action<double?>? adjustOffset=null)
    {
        InitializeComponent(); this.owner=owner; this.settings=settings;this.transport=transport??owner.ControlOverlayPlaybackAsync;
        this.offsetState=offsetState??owner.GetOverlayOffsetState;
        this.adjustOffset=adjustOffset??(delta=>{if(delta.HasValue)owner.AdjustOverlayOffset(delta.Value);else owner.ResetOverlayOffset();});
        DataContext=vm;backdrop=new(this);backdrop.DockFinishChanged+=LyricSurface.Material.SetDockFinish;backdrop.RegionLuminanceUpdated+=ApplyGpuRegionLuminance;RefreshTranslationToggle();RefreshOffsetDisplay();
        LyricSurface.HeightTransitionRequested=StartHeightTransition;
        heightAnimTimer.Tick+=(_,_)=>OnHeightTransitionFrame();
        ToolbarPopup.CustomPopupPlacementCallback=(popup,target,offset)=>PlaceHoverPopup(popup,target);
        Toolbar.MouseMove+=(_,e)=>{
            var point=e.GetPosition(Toolbar);
            ToolbarMaterial.SetInteraction(new(point.X/Math.Max(1,Toolbar.ActualWidth),point.Y/Math.Max(1,Toolbar.ActualHeight)),true);
        };
        foreach(var bar in new[]{Toolbar,PlaybackToolbar})
        {
            bar.PreviewKeyDown+=(_,e)=>{keyboardControls=true;if(e.Key==Key.Escape){HideHoverControls();e.Handled=true;}else ResetToolbarFade();};
            bar.PreviewMouseDown+=(_,_)=>keyboardControls=false;
            bar.LostKeyboardFocus+=(_,_)=>toolbarDelay.Start();
        }
        SourceInitialized+=(_,_)=>{NativeWindow.NoActivate(this);nativeSource=HwndSource.FromHwnd(NativeWindow.Handle(this));nativeSource.AddHook(MoveHook);EnsureVisibleBounds();};
        Loaded+=(_,_)=> {if(placed)return;var left=settings.OverlayLeft;var top=settings.OverlayTop;ApplyStyle();UpdateLayout();InitializeMonitorPlacement(left,top);placed=true;RememberPosition();};
        MouseEnter+=(_,_)=>{if(interactiveMove)return;ShowHoverControls();LyricSurface.SetInteraction(new(.35,0),true);};
        MouseMove+=(_,e)=>{if(interactiveMove)return;var p=e.GetPosition(LyricSurface);double nx=p.X/Math.Max(1,LyricSurface.ActualWidth);LyricSurface.SetInteraction(new(nx,0),true);};
        MouseLeave+=(_,_)=>{if(interactiveMove)return;toolbarDelay.Start();LyricSurface.SetInteraction(new(.25,0),false);};
        toolbarDelay.Tick+=(_,_)=>{
            toolbarDelay.Stop();
            if(!IsMouseOver && !Toolbar.IsMouseOver && !PlaybackToolbar.IsMouseOver && !(keyboardControls && (Toolbar.IsKeyboardFocusWithin || PlaybackToolbar.IsKeyboardFocusWithin)))
                FadeHoverControls();
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){StopHeightTransition();HideHoverControls();}else QueueGeometryRefresh();UpdateAdaptiveText();backdrop.Refresh();};
        LocationChanged+=(_,_)=> {if(!placingStyle)stylePositionRemainder=0;if(placed)RememberPosition();QueueGeometryRefresh();backdrop.Refresh();};
        SizeChanged+=(_,_)=> { if(placed && !heightAnimating && !changingMonitor && !restoringMonitor && !placingStyle && !constraining && !allowCrossMonitorMove) {settings.OverlayWidth=ActualWidth;}RoundRegion();QueueGeometryRefresh();backdrop.Refresh();};
        DpiChanged+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(closed)return;EnsureVisibleBounds();RoundRegion();backdrop.Refresh();}));
        contrastTimer.Tick+=(_,_)=>UpdateAdaptiveText(timerTick:true);
        Closed+=(_,_)=>{closed=true;monitorRestore?.Abort();StopHeightTransition();ClearPauseFadeClock();geometryRefresh?.Abort();nativeSource?.RemoveHook(MoveHook);nativeSource=null;HideHoverControls();StopContrastSampling();backdrop.RegionLuminanceUpdated-=ApplyGpuRegionLuminance;backdrop.Dispose();};
    }
    nint MoveHook(nint handle,int message,nint w,nint l,ref bool handled)
    {
        if(message==0x46)ConstrainPosition(l);
        else if(message==0x231)SetInteractiveMove(true);
        else if(message is 0x232 or 0x1F)SetInteractiveMove(false);
        return 0;
    }
    void SetInteractiveMove(bool active)
    {
        if(interactiveMove==active)return;interactiveMove=active;
        if(active){gestureOrigin=NativeWindow.Bounds(this);StopHeightTransition();StopContrastSampling();HideHoverControls();}
        else
        {
            backdrop.Refresh();
            if(!allowCrossMonitorMove && NativeWindow.Bounds(this)!=gestureOrigin)CaptureIntentionalMonitorPlacement();
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(!closed && !interactiveMove)UpdateAdaptiveText();}));
        }
    }
    public void ApplyStyle()
    {
        StopHeightTransition();
        var a=CurrentAppearance;
        ThemeManager.ApplyOverlayResources(this,a);
        ThemeManager.ApplyOverlayResources(Toolbar,a);
        ThemeManager.ApplyOverlayResources(PlaybackToolbar,a);
        // The control surface retains a readable tint even for transparent lyrics.
        ToolbarMaterial.Apply(a with{Transparent=false,Opacity=.82+.18*a.Opacity,Material=a.Transparent?"card":a.Material},settings.ReduceMotion);
        AppMotion.SetEnabled(Toolbar,true);
        AppMotion.SetAnimationsEnabled(Toolbar,a.Animations&&!settings.ReduceMotion && SystemParameters.ClientAreaAnimation);
        AppMotion.SetEnabled(PlaybackToolbar,true);
        AppMotion.SetAnimationsEnabled(PlaybackToolbar,a.Animations&&!settings.ReduceMotion && SystemParameters.ClientAreaAnimation);
        double oldCenter=placed?LyricSurface.CurrentCenterY:0;var oldLocation=placed?NativeWindow.Location(this):default;
        placingStyle=true;
        try
        {
            Width=a.Width;SizeToContent=SizeToContent.Height;LyricSurface.Apply(OverlayContrast.Paint(a,darkAdaptiveText),settings.ReduceMotion);backdrop.Apply(a);
            if(IsLoaded)
            {
                UpdateLayout();RoundRegion();
                if(placed)
                {
                    var dpi=VisualTreeHelper.GetDpi(this);
                    double target=oldLocation.Top+(oldCenter-LyricSurface.CurrentCenterY)*dpi.DpiScaleY+stylePositionRemainder;
                    NativeWindow.Place(this,oldLocation.Left,Math.Round(target));
                    // Native coordinates are integral. Carry the fractional pixel instead of
                    // accumulating a vertical drift each time a font preview is entered/left.
                    double remainder=target-NativeWindow.Location(this).Top;
                    stylePositionRemainder=Math.Abs(remainder)<=1?remainder:0;
                }
            }
            EnsureVisibleBounds();RefreshPopupPlacement();ApplyInstrumentalState();
        }
        finally {placingStyle=false;RememberMonitorPlacement();}
    }
    void RoundRegion()=>backdrop.RoundRegion(CurrentAppearance.ResolveCornerRadius(ActualWidth,ActualHeight));
    void StartHeightTransition(double fromHeight,double toHeight)
    {
        if(HeightEasingDisabled || closed || !IsLoaded || !IsVisible || placingStyle || interactiveMove || appearanceEditing || IsSuppressed ||
            !CurrentAppearance.Animations || settings.ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            StopHeightTransition();return;
        }
        double minH=MinHeight,maxH=double.IsFinite(MaxHeight)&&MaxHeight>minH?MaxHeight:640;
        double start=heightAnimating?ActualHeight:Math.Clamp(fromHeight,minH,maxH);
        double target=Math.Clamp(toHeight,minH,maxH);
        if(!double.IsFinite(start) || !double.IsFinite(target) || Math.Abs(target-start)<1.5)
        {
            StopHeightTransition();return;
        }
        heightAnimFrom=start;heightAnimTo=target;
        heightAnimDurationMs=Math.Clamp(CurrentAppearance.TransitionMs*.7,120,180);
        heightAnimWatch=System.Diagnostics.Stopwatch.StartNew();
        if(!heightAnimating)
        {
            heightAnimating=true;
            SizeToContent=SizeToContent.Manual;
            Height=start;
            heightAnimTimer.Start();
        }
    }
    void OnHeightTransitionFrame()
    {
        if(closed || !heightAnimating || heightAnimWatch is null){StopHeightTransition();return;}
        double progress=Math.Clamp(heightAnimWatch.Elapsed.TotalMilliseconds/heightAnimDurationMs,0,1);
        double eased=1-Math.Pow(1-progress,3);
        double next=heightAnimFrom+(heightAnimTo-heightAnimFrom)*eased;
        if(double.IsFinite(next))Height=next;
        if(progress>=1)StopHeightTransition();
    }
    void StopHeightTransition()
    {
        if(!heightAnimating)return;
        heightAnimating=false;
        heightAnimWatch=null;
        heightAnimTimer.Stop();
        SizeToContent=SizeToContent.Height;
        if(IsLoaded && !closed){UpdateLayout();RoundRegion();backdrop.Refresh();RefreshPopupPlacement();}
    }
    internal void RefreshOffsetDisplay()
    {
        var (available,offsetMs)=offsetState();
        OffsetReadout.Text=$"{offsetMs/1000:+0.0;-0.0;0.0}s";
        foreach(var button in new[]{OffsetBack500,OffsetBack100,OffsetForward100,OffsetForward500,OffsetReset})
            button.IsEnabled=available;
    }
    void OffsetToggled(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(syncingOffsetToggle)return;
        bool open=OffsetToggle.IsChecked==true;
        OffsetPanel.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(open)RefreshOffsetDisplay();
        if(ToolbarPopup.IsOpen){UpdateToolbarLimits();RefreshPopupPlacement();ResetToolbarFade();}
    }
    void OffsetStepClicked(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(IsLocked || IsSuppressed || appearanceEditing || sender is not System.Windows.Controls.Button{Tag:string tag})return;
        if(tag=="reset")adjustOffset(null);
        else if(double.TryParse(tag,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double delta))adjustOffset(delta);
        RefreshOffsetDisplay();
        ResetToolbarFade();
    }
    internal void RefreshTranslationToggle()
    {
        syncingTranslationToggle=true;
        try{ChineseTranslationToggle.IsChecked=settings.ShowChineseTranslation;}
        finally{syncingTranslationToggle=false;}
    }
    void TranslationToggled(object sender,RoutedEventArgs e)
    {
        e.Handled=true;if(!syncingTranslationToggle)owner.SetOverlayChineseTranslation(ChineseTranslationToggle.IsChecked==true);
    }
    void StopContrastSampling()
    {
        contrastTimer.Stop();
        contrastCancellation?.Cancel();
    }
    void ApplyGpuRegionLuminance(RegionLuminanceSummary summary)
    {
        if(closed || interactiveMove || !IsVisible || IsSuppressed)return;
        var a=CurrentAppearance;
        if(!a.AdaptiveContrast || a.Material!="liquid" || a.Transparent || a.Opacity<=0)return;
        bool next=OverlayContrast.UseDarkText(summary.WeightedLuminance,darkAdaptiveText);
        if(next==darkAdaptiveText)return;
        darkAdaptiveText=next;
        LyricSurface.Apply(OverlayContrast.Paint(a,next),settings.ReduceMotion);
    }
    void UpdateAdaptiveText(bool timerTick=false)
    {
        if(closed || interactiveMove || !IsVisible || IsSuppressed){StopContrastSampling();return;}
        var a=CurrentAppearance;
        if(!a.AdaptiveContrast || a.Material!="liquid" || a.Transparent || a.Opacity<=0 || backdrop.UsingLiquidRefraction){StopContrastSampling();return;}
        bool alreadyScheduled=contrastTimer.IsEnabled;
        contrastTimer.Start();
        if(contrastSampling || (alreadyScheduled && !timerTick))return;
        var bounds=NativeWindow.Bounds(this);
        if(bounds.Width<=0 || bounds.Height<=0)return;
        _=SampleAdaptiveTextAsync(bounds,a);
    }
    async Task SampleAdaptiveTextAsync(System.Drawing.Rectangle bounds,OverlayAppearance a)
    {
        using var cancellation=new CancellationTokenSource();
        contrastCancellation=cancellation;
        contrastSampling=true;
        var token=cancellation.Token;
        double? brightness;
        try{brightness=await Task.Run(()=>OverlayAmbientContrast.Brightness(bounds,a,token),token);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){return;}
        finally{contrastSampling=false;contrastCancellation=null;}
        if(!brightness.HasValue || token.IsCancellationRequested || closed || interactiveMove || !IsVisible || IsSuppressed ||
            CurrentAppearance!=a || NativeWindow.Bounds(this)!=bounds)return;
        bool next=OverlayContrast.UseDarkText(brightness.Value,darkAdaptiveText);if(next==darkAdaptiveText)return;
        darkAdaptiveText=next;LyricSurface.Apply(OverlayContrast.Paint(a,next),settings.ReduceMotion);
    }
    internal void PreviewAppearance(OverlayAppearance? appearance){previewAppearance=appearance;ApplyStyle();}
    void ClearPauseFadeClock()
    {
        opacityVersion++;
        BeginAnimation(OpacityProperty,null);
    }
    internal void SetPauseFade(bool faded)
    {
        if(closed)return;
        bool shouldFade=faded && !appearanceEditing;
        double target=shouldFade ? 0.25 : 1;
        bool animating=DependencyPropertyHelper.GetValueSource(this,OpacityProperty).IsAnimated;
        if(pauseFaded==shouldFade && !animating && Math.Abs(Opacity-target)<.001)return;
        bool animate=IsVisible && !settings.ReduceMotion && SystemParameters.ClientAreaAnimation && CurrentAppearance.Animations;
        if(pauseFaded==shouldFade && animating && animate)return;
        pauseFaded=shouldFade;
        if(!animate){ClearPauseFadeClock();Opacity=target;return;}

        double from=Opacity;
        int version=++opacityVersion;
        var fade=new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(shouldFade?360:180)){
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
        };
        fade.Completed+=(_,_)=>{if(opacityVersion==version)BeginAnimation(OpacityProperty,null);};
        var clock=fade.CreateClock();
        ApplyAnimationClock(OpacityProperty,clock);
        // Start at the visible opacity before the new base value can reach the glass host.
        clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
        Opacity=target;
    }
    internal void BeginAppearanceEditing()
    {
        if(appearanceEditing)return;
        StopHeightTransition();
        ClearPauseFadeClock();
        visibleBeforeEditing=IsVisible;visibilityPreferenceBeforeEditing=settings.OverlayVisible;opacityBeforeEditing=Opacity;
        appearanceEditing=true;pauseFaded=false;Opacity=1;
        if(!IsVisible)Show();HideHoverControls();ResizeMode=ResizeMode.CanResizeWithGrip;ApplyInstrumentalState();
    }
    internal void EndAppearanceEditing()
    {
        if(!appearanceEditing)return;
        StopHeightTransition();
        ClearPauseFadeClock();appearanceEditing=false;previewAppearance=null;Opacity=opacityBeforeEditing;pauseFaded=Math.Abs(Opacity-.25)<.001;
        ResizeMode=IsLocked?ResizeMode.NoResize:ResizeMode.CanResizeWithGrip;ApplyStyle();
        bool visible=settings.OverlayVisible==visibilityPreferenceBeforeEditing?visibleBeforeEditing:settings.OverlayVisible;
        if(!visible)Hide();
    }
    public void SetInstrumental(bool value)
    {
        if(instrumental==value)return;instrumental=value;ApplyInstrumentalState();
    }
    public void SetBlankHidden(bool value)
    {
        if(blankHidden==value)return;blankHidden=value;ApplyInstrumentalState();
    }
    void ApplyInstrumentalState()
    {
        bool suppressed=IsSuppressed;
        if(suppressed)StopHeightTransition();
        LyricSurface.Visibility=suppressed?Visibility.Hidden:Visibility.Visible;
        if(suppressed){HideHoverControls();backdrop.Apply(new(){SystemBlur=false});}
        else backdrop.Apply(CurrentAppearance);
        if(NativeWindow.Handle(this)!=0)NativeWindow.ClickThrough(this,IsLocked && !appearanceEditing || suppressed);
        UpdateAdaptiveText();
    }
    internal bool InstrumentalSuppressed=>instrumental && LyricSurface.Visibility==Visibility.Hidden && !ToolbarPopup.IsOpen;
    public void SetLocked(bool locked,bool showTip=true)
    {
        if(locked && !owner.CanRecoverOverlay) { MessageBox.Show(UiText.T("托盘暂不可用，无法安全锁定。请先重新连接托盘。"),UiText.T("浮光歌词")); return; }
        if(locked && firstLock && showTip) { MessageBox.Show(UiText.F($"锁定后可点击穿透。\n从托盘选择“解锁歌词”，或按 {settings.UnlockHotkey} 解锁。"),UiText.T("桌面歌词")); firstLock=false; }
        IsLocked=locked; NativeWindow.ClickThrough(this,locked && !appearanceEditing);HideHoverControls(); ResizeMode=locked && !appearanceEditing?ResizeMode.NoResize:ResizeMode.CanResizeWithGrip;ApplyStyle();
    }
    void DragOverlay(object sender,MouseButtonEventArgs e)
    {
        if(!CanDrag || e.ButtonState!=MouseButtonState.Pressed)return;
        var start=NativeWindow.Bounds(this);var originalMonitor=CurrentMonitor;
        CancelMonitorRestore();allowCrossMonitorMove=true;
        try {SetInteractiveMove(true);DragMove();}
        catch(InvalidOperationException) { }
        finally
        {
            SetInteractiveMove(false);allowCrossMonitorMove=false;
            EnsureVisibleBounds();
            if(NativeWindow.Bounds(this)!=start)
            {
                CaptureIntentionalMonitorPlacement();
                if(!OverlayMonitorLayout.SameMonitor(originalMonitor,CurrentMonitor) && FindScreen(CurrentMonitor) is { } target)
                    RestoreOnMonitor(target,PositionFor(target),save:true);
            }
        }
    }
    void LockClicked(object s,RoutedEventArgs e) { e.Handled=true; SetLocked(true); }
    void MainClicked(object s,RoutedEventArgs e) { e.Handled=true; owner.Restore(); }
    void AppearanceClicked(object s,RoutedEventArgs e) {e.Handled=true;owner.ShowAppearance();}
    void HideClicked(object s,RoutedEventArgs e) { e.Handled=true; owner.ToggleOverlay(); }
    internal void ShowHoverControls()
    {
        ResetToolbarFade();if(closed || !IsVisible || IsLocked || IsSuppressed || appearanceEditing || interactiveMove)return;
        RefreshOffsetDisplay();
        EnsureVisibleBounds();UpdateToolbarLimits();
        var animation=CurrentAppearance.Animations && !settings.ReduceMotion && SystemParameters.ClientAreaAnimation?System.Windows.Controls.Primitives.PopupAnimation.Fade:System.Windows.Controls.Primitives.PopupAnimation.None;
        ToolbarPopup.PopupAnimation=animation;
        ToolbarPopup.IsOpen=true;
    }
    void FadeHoverControls()
    {
        if(!ToolbarPopup.IsOpen || !CurrentAppearance.Animations || settings.ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            HideHoverControls();return;
        }
        int version=++toolbarFadeVersion;
        var fade=new DoubleAnimation(Toolbar.Opacity,0,TimeSpan.FromMilliseconds(120)){
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
        };
        fade.Completed+=(_,_)=>{if(version==toolbarFadeVersion)HideHoverControls();};
        var clock=fade.CreateClock();
        Toolbar.ApplyAnimationClock(OpacityProperty,clock);
        clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
        Toolbar.Opacity=0;
    }
    void ResetToolbarFade()
    {
        toolbarDelay.Stop();
        ++toolbarFadeVersion;
        Toolbar.BeginAnimation(OpacityProperty,null);
        Toolbar.Opacity=1;
    }
    internal void HideHoverControls()
    {
        ResetToolbarFade();keyboardControls=false;
        syncingOffsetToggle=true;
        try{OffsetToggle.IsChecked=false;OffsetPanel.Visibility=Visibility.Collapsed;}
        finally{syncingOffsetToggle=false;}
        ToolbarPopup.PopupAnimation=System.Windows.Controls.Primitives.PopupAnimation.None;
        ToolbarPopup.IsOpen=false;
    }
    async void TransportClicked(object sender,RoutedEventArgs e)
    {
        e.Handled=true;if(transportBusy || IsLocked || IsSuppressed || appearanceEditing || sender is not System.Windows.Controls.Button{Tag:string action})return;
        transportBusy=true;PlaybackToolbar.IsEnabled=false;
        try{await (ActiveTransport=transport(action));}
        finally{transportBusy=false;PlaybackToolbar.IsEnabled=true;}
    }
    void ToolbarEntered(object s,System.Windows.Input.MouseEventArgs e)=>ResetToolbarFade();
    void ToolbarLeft(object s,System.Windows.Input.MouseEventArgs e){ToolbarMaterial.SetInteraction(new(.25,0),false);toolbarDelay.Start();}
    void RememberPosition()
    {
        var p=NativeWindow.Location(this);settings.OverlayLeft=p.Left;settings.OverlayTop=p.Top;
        RememberMonitorPlacement();
    }
    double DefaultBottomInset()
    {
        var a=OverlayAppearance.From(settings);if(a.TwoLines)return 60;
        // Anchor the current lyric where it would be in two-line mode, instead of sinking toward the taskbar.
        double next=a.LineGap+a.FontSize*a.NextScale*1.45;
        double twoHeight=Math.Max(MinHeight,2*Math.Max(12,a.Padding*.65)+LyricSurface.CurrentHeight+next);
        return 60+twoHeight-ActualHeight+LyricSurface.CurrentCenterY-(twoHeight-next)/2;
    }
    internal double CurrentScreenY=>NativeWindow.Location(this).Top+LyricSurface.CurrentCenterY*VisualTreeHelper.GetDpi(this).DpiScaleY;
    internal double CurrentCenterOffset=>LyricSurface.CurrentCenterY-ActualHeight/2;
    internal void RestorePlacement(double? left,double? top)=>NativeWindow.Place(this,left,top,true,DefaultBottomInset());
    public void ResetPosition() => ResetMonitorPosition();
}
