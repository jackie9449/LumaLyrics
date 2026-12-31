using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
namespace LumaLyrics.App;

// A separate compositor substrate lets WPF keep sharp, layered text without the square
// Accent-blur rectangle. HostBackdropBrush samples behind the window inside the OS;
// this class never captures, reads, stores or transmits desktop pixels.
internal sealed class DesktopGlassHost : IDisposable
{
    const string ClassName="LumaLyrics.CompositedGlass.v1";
    static readonly WindowProcedure procedure=WindowProc;
    static nint queueController;
    static bool registered;
    readonly Window foreground;
    nint handle;
    Compositor? compositor;
    DesktopWindowTarget? target;
    SpriteVisual? surface;
    CompositionBackdropBrush? brush;
    CompositionEffectBrush? effectBrush;
    CompositionEffectFactory? effectFactory;
    DispatcherTimer? pendingFactory;
    BackdropEffectParameters parameters;
    LiquidRefractionEngine? refractionEngine;
    ICompositionSurface? refractionSurface;
    CompositionSurfaceBrush? refractionBrush;
    DispatcherTimer? refractionTimer;
    DateTimeOffset nextRefractionRetryUtc;
    OverlayAppearance currentAppearance = new();
    long lastLuminanceTick,lastLuminanceGeneration,lastMotionTick,lastRefractionPump,lastCompositionPump;
    bool compositionCadence;
    DispatcherOperation? scheduledFrame;
    (int X,int Y,int W,int H,float Radius,float Dpi,double Intensity,double Fade,bool Adaptive)? lastFrameRequest;
    CompositionBrush? selectedBrush;
    bool usingRefraction;
    bool displayAffinityApplied;
    bool simulateFallbackActive;
    internal bool UsingEffectPipeline=>effectBrush is not null;
    internal bool UsingLiquidRefraction=>usingRefraction;
    internal LiquidRefractionFallbackReason RefractionFallbackReason {get;private set;}=LiquidRefractionFallbackReason.Disabled;
    internal string? RefractionError {get;private set;}
    internal long RefractionCapturedFrames=>refractionEngine?.CapturedFrames??0;
    internal long RefractionUniqueFrames=>refractionEngine?.UniqueFrames??0;
    internal long RefractionRenderedFrames=>refractionEngine?.RenderedFrames??0;
    internal bool DisplayAffinityApplied=>displayAffinityApplied;
    internal RegionLuminanceSummary? LatestRegionLuminance=>refractionEngine?.LatestLuminance;
    internal event Action<RegionLuminanceSummary>? RegionLuminanceUpdated;
    internal event Action<bool>? DockFinishChanged;
    bool dockShowing;
    internal Action<double>? VerificationFrameTiming { get; set; }
    internal Action<long>? VerificationPresented { get; set; }
    bool verificationFrozen;
    internal void FreezeForSyntheticCapture()
    {
        if(!Environment.GetCommandLineArgs().Contains("--verify-overlay-dock-benchmark"))
            throw new InvalidOperationException("Verification fixture only.");
        verificationFrozen=true;StopRefractionTimer();
        // Renderer is stopped before WDA is lifted for a screen capture of the
        // original verification fixture. Never apply this in normal operation.
        SetCaptureAffinity(false);
    }

    void ShowDockFinish(bool show)
    {
        if(dockShowing==show)return;
        dockShowing=show;DockFinishChanged?.Invoke(show);
    }
    internal float CurrentBlurAmount=>parameters.BlurAmount;
    internal float CurrentSaturation=>parameters.Saturation;
    internal string? EffectError {get;private set;}
    CompositionRoundedRectangleGeometry? geometry;
    CompositionGeometricClip? clip;
    (int Width,int Height,int RadiusX,int RadiusY) regionSize;
    (int Width,int Height,float RadiusX,float RadiusY) visualSize;
    (int Left,int Top,int Width,int Height)? placement;
    float opacity=1;
    internal long GeometryUpdates {get;private set;}
    internal long PositionUpdates {get;private set;}
    public bool IsVisible=>handle!=0 && IsWindowVisible(handle);
    internal bool IsInputTransparent=>handle!=0 && (GetWindowLongPtr(handle,-20)&0x80020)==0x80020;
    internal nint Handle=>handle;
    internal float Opacity=>surface?.Opacity??0;
    public DesktopGlassHost(Window foreground)=>this.foreground=foreground;

    void Create(BackdropEffectParameters initial)
    {
        if(handle!=0)return;
        if(global::Windows.System.DispatcherQueue.GetForCurrentThread() is null && queueController==0)
        {
            var options=new QueueOptions{Size=Marshal.SizeOf<QueueOptions>(),ThreadType=2,ApartmentType=2};
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options,out queueController));
            // One queue controller is retained for the WPF UI thread for the process lifetime.
        }
        if(!registered)
        {
            var cls=new WindowClass{Procedure=Marshal.GetFunctionPointerForDelegate(procedure),Instance=GetModuleHandle(null),Name=ClassName};
            if(RegisterClass(ref cls)==0 && Marshal.GetLastWin32Error()!=1410)throw new Win32Exception();
            registered=true;
        }
        // Render through the compositor, without a legacy GDI redirection bitmap. Keep
        // WS_EX_LAYERED solely for its documented WS_EX_TRANSPARENT input behavior.
        // Sharing the foreground's owner keeps both siblings above it after hide/show,
        // without making the substrate an owned window above the sharp lyric text.
        var owner=foreground.Owner is { } ownedBy?NativeWindow.Handle(ownedBy):0;
        handle=CreateWindowEx(0x082800A0,ClassName,"LumaLyrics glass substrate",0x80000000,0,0,1,1,owner,0,GetModuleHandle(null),0);
        if(handle==0)throw new Win32Exception();
        if(!SetLayeredWindowAttributes(handle,0,255,2))throw new Win32Exception();
        int enabled=1;
        const int useHostBackdropBrush=17;
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) && DwmSetWindowAttribute(handle,useHostBackdropBrush,ref enabled,4)==0;
        if(!supported)
        {
            var accent=new Accent{State=5};var pointer=Marshal.AllocHGlobal(Marshal.SizeOf<Accent>());
            try
            {
                Marshal.StructureToPtr(accent,pointer,false);
                var data=new AttributeData{Attribute=19,Data=pointer,Size=(nuint)Marshal.SizeOf<Accent>()};
                if(!SetWindowCompositionAttribute(handle,ref data))throw new ExternalException("Host backdrop is unavailable.");
            }
            finally{Marshal.FreeHGlobal(pointer);}
        }
        compositor=new();compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(handle,true,out var raw);
        try{target=MarshalInterface<DesktopWindowTarget>.FromAbi(raw);}finally{Marshal.Release(raw);}
        brush=compositor.CreateHostBackdropBrush();surface=compositor.CreateSpriteVisual();
        if(CompositionBackdropEffects.TryCreateBrush(compositor,brush,initial,out effectFactory,out effectBrush,out var error))
        {
            try
            {
                surface.Brush=effectBrush;
                parameters=initial;
                CheckFactory();
            }
            catch(Exception ex){UseHostBackdrop(ex);}
        }
        else {surface.Brush=brush;EffectError=error;}
        selectedBrush=surface.Brush;
        geometry=compositor.CreateRoundedRectangleGeometry();clip=compositor.CreateGeometricClip(geometry);surface.Clip=clip;target.Root=surface;
    }
    public void Update(OverlayAppearance appearance)
    {
        currentAppearance=appearance;
        if(!foreground.IsVisible){Hide();return;}
        var nextParameters=CompositionBackdropEffects.ComputeParameters(appearance);
        Create(nextParameters);
        if(effectBrush is not null && parameters!=nextParameters)
        {
            try
            {
                CompositionBackdropEffects.ApplyParameters(effectBrush,nextParameters);
                parameters=nextParameters;
            }
            catch(Exception ex){UseHostBackdrop(ex);}
        }
        if(!GetWindowRect(NativeWindow.Handle(foreground),out var bounds))throw new Win32Exception();
        int width=bounds.Right-bounds.Left,height=bounds.Bottom-bounds.Top;if(width<=0 || height<=0){Hide();return;}
        var dpi=VisualTreeHelper.GetDpi(foreground);
        double radius=appearance.ResolveCornerRadius(foreground.ActualWidth,foreground.ActualHeight);
        float rx=(float)Math.Min(radius*dpi.DpiScaleX,width/2d),ry=(float)Math.Min(radius*dpi.DpiScaleY,height/2d);
        var visual=(width,height,rx,ry);
        if(visualSize!=visual)
        {
            GeometryUpdates++;surface!.Size=geometry!.Size=new Vector2(width,height);geometry.CornerRadius=new(rx,ry);visualSize=visual;
        }
        // The native layered alpha stays 255. Combining its fade with a host backdrop
        // can expose the legacy black surface; fade the compositor visual instead.
        UpdateVisualOpacity(dockShowing);
        var size=(width,height,(int)Math.Ceiling(rx),(int)Math.Ceiling(ry));
        if(regionSize!=size)
        {
            // The sharp WPF rim covers this one-pixel inset. Keeping the substrate inside
            // the optical silhouette prevents black pixels around a partially covered native edge.
            int inset=rx>0 || ry>0?1:0;
            var region=CreateRoundRectRgn(inset,inset,width+1-inset,height+1-inset,Math.Max(0,size.Item3*2-inset*2),Math.Max(0,size.Item4*2-inset*2));
            if(region!=0 && SetWindowRgn(handle,region,false)==0)DeleteObject(region);
            regionSize=size;
        }
        // Never activate or put the substrate above the sharp WPF lyric window.
        var next=(bounds.Left,bounds.Top,width,height);bool show=!IsVisible;
        if(placement!=next || show)
        {
            // Moving an existing substrate needs neither geometry commits nor repeated z-order changes.
            uint flags=0x0010|0x0200|0x0400|(show?0x0040u:0x0004u);
            if(placement is { } previous && previous.Width==width && previous.Height==height)flags|=0x0001;
            PositionUpdates++;if(!SetWindowPos(handle,NativeWindow.Handle(foreground),bounds.Left,bounds.Top,width,height,flags))throw new Win32Exception();
            placement=next;
        }
        SyncRefractionState(appearance,bounds.Left,bounds.Top,width,height,Math.Min(rx,ry));
    }
    void UpdateVisualOpacity(bool lensReady)
    {
        // The Android lens fully replaces pixels under the silhouette. Blending an
        // opaque sampled lens at 78% revealed a second, sharp unwarped desktop.
        float nextOpacity=(float)Math.Clamp((lensReady?1:currentAppearance.Material=="frost"?.98:.78)*
            currentAppearance.BackgroundEffectOpacity()*foreground.Opacity,0,1);
        if(nextOpacity!=opacity && surface is not null){surface.Opacity=nextOpacity;opacity=nextOpacity;}
    }
    void SelectLens(bool ready)
    {
        if(surface is null)return;
        CompositionBrush? next=ready?refractionBrush:(CompositionBrush?)effectBrush??brush;
        if(!ReferenceEquals(selectedBrush,next)){surface.Brush=next;selectedBrush=next;}
        ShowDockFinish(ready);UpdateVisualOpacity(ready);
    }
    internal void SimulateRefractionFallback(LiquidRefractionFallbackReason reason)
    {
        simulateFallbackActive=true;
        FallbackFromRefraction(reason,$"Simulated fallback: {reason}");
    }
    void SyncRefractionState(OverlayAppearance appearance,int left,int top,int width,int height,float cornerRadiusPx)
    {
        if(verificationFrozen)return;
        if(!appearance.LiquidRefraction)
        {
            simulateFallbackActive=false;
            StopRefraction(LiquidRefractionFallbackReason.Disabled,null);
            return;
        }
        if(simulateFallbackActive)return;
        bool osSupported=OperatingSystem.IsWindowsVersionAtLeast(10,0,19041);
        var eligibility=LiquidRefractionPolicy.EvaluateEligibility(appearance,SystemParameters.HighContrast,true,osSupported);
        if(eligibility!=LiquidRefractionFallbackReason.None)
        {
            StopRefraction(eligibility,null);
            return;
        }
        if(!usingRefraction)
        {
            if(DateTimeOffset.UtcNow<nextRefractionRetryUtc)return;
            if(!TryStartRefraction(width,height,out var failReason))
            {
                FallbackFromRefraction(failReason,refractionEngine?.LastError??failReason.ToString());
                return;
            }
        }
        // Geometry/UI callbacks merely update parameters. Frame work is coalesced
        // into one cadence; repeated WPF layout callbacks must not trigger capture.
        var request=(left,top,width,height,cornerRadiusPx,(float)VisualTreeHelper.GetDpi(foreground).DpiScaleX,
            appearance.GlassIntensity,appearance.BackgroundEffectOpacity(),appearance.AdaptiveContrast);
        if(lastFrameRequest!=request){
            lastFrameRequest=request;lastMotionTick=Environment.TickCount64;
            SetCompositionCadence(true);
            if(refractionTimer is not null)refractionTimer.Interval=TimeSpan.FromMilliseconds(16);
            // Coalesce WPF layout/drag callbacks and run before a new displayed frame.
            if(scheduledFrame?.Status!=DispatcherOperationStatus.Pending)
                scheduledFrame=foreground.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{scheduledFrame=null;RefractionTick(null,EventArgs.Empty);}));
        }
    }
    bool TryStartRefraction(int width,int height,out LiquidRefractionFallbackReason failReason)
    {
        failReason=LiquidRefractionFallbackReason.None;
        if(compositor is null || surface is null || handle==0)
        {
            failReason=LiquidRefractionFallbackReason.RenderError;
            return false;
        }
        try
        {
            SetCaptureAffinity(true);
            if(!displayAffinityApplied){failReason=LiquidRefractionFallbackReason.CaptureUnavailable;return false;}
            refractionEngine??=new();
            if(!refractionEngine.TryInitialize(out failReason))
            {
                SetCaptureAffinity(false);
                return false;
            }
            if(!refractionEngine.EnsureSwapChain(width,height,out bool recreated,out failReason))
            {
                SetCaptureAffinity(false);
                return false;
            }
            if(recreated || refractionBrush is null)
            {
                (refractionSurface as IDisposable)?.Dispose();refractionBrush?.Dispose();
                refractionSurface=null;refractionBrush=null;
                int hr=compositor.As<D3D11Native.ICompositorInterop>()
                    .CreateCompositionSurfaceForSwapChain(refractionEngine.SwapChain,out nint rawSurface);
                if(hr<0)
                {
                    failReason=LiquidRefractionFallbackReason.RenderError;
                    RefractionError=$"CreateCompositionSurfaceForSwapChain 0x{hr:X8}";
                    SetCaptureAffinity(false);
                    return false;
                }
                try{refractionSurface=MarshalInterface<ICompositionSurface>.FromAbi(rawSurface);}
                finally{D3D11Native.SafeRelease(ref rawSurface);}
                refractionBrush=compositor.CreateSurfaceBrush(refractionSurface);
                refractionBrush.Stretch=CompositionStretch.Fill;
            }
            usingRefraction=true;
            RefractionFallbackReason=LiquidRefractionFallbackReason.None;
            RefractionError=null;
            lastMotionTick=Environment.TickCount64;lastFrameRequest=null;
            StartRefractionTimer();SetCompositionCadence(true);
            return true;
        }
        catch(Exception ex)
        {
            failReason=LiquidRefractionFallbackReason.RenderError;
            RefractionError=$"0x{ex.HResult:X8} {ex.Message}";
            SetCaptureAffinity(false);
            return false;
        }
    }
    void RenderRefractionFrame(int left,int top,int width,int height,float cornerRadiusPx,bool forceLuminance)
    {
        if(!usingRefraction || refractionEngine is null || surface is null)return;
        if(!refractionEngine.EnsureSwapChain(width,height,out bool recreated,out var failReason))
        {
            FallbackFromRefraction(failReason,refractionEngine.LastError);
            return;
        }
        if(recreated)
        {
            SelectLens(false);
            if(compositor is null)return;
            (refractionSurface as IDisposable)?.Dispose();refractionBrush?.Dispose();
            int hr=compositor.As<D3D11Native.ICompositorInterop>()
                .CreateCompositionSurfaceForSwapChain(refractionEngine.SwapChain,out nint rawSurface);
            if(hr<0){FallbackFromRefraction(LiquidRefractionFallbackReason.RenderError,$"CreateCompositionSurfaceForSwapChain 0x{hr:X8}");return;}
            try{refractionSurface=MarshalInterface<ICompositionSurface>.FromAbi(rawSurface);}
            finally{D3D11Native.SafeRelease(ref rawSurface);}
            refractionBrush=compositor.CreateSurfaceBrush(refractionSurface);
            refractionBrush.Stretch=CompositionStretch.Fill;
        }
        long now=Environment.TickCount64;
        bool wantLum=currentAppearance.AdaptiveContrast && (forceLuminance || now-lastLuminanceTick>=350);
        long verificationStart=VerificationFrameTiming is null?0:System.Diagnostics.Stopwatch.GetTimestamp();
        long renderedBefore=refractionEngine.RenderedFrames;
        if(!refractionEngine.CaptureAndRender(handle,left,top,width,height,cornerRadiusPx,(float)VisualTreeHelper.GetDpi(foreground).DpiScaleX,currentAppearance,wantLum,out var errReason))
        {
            FallbackFromRefraction(errReason,refractionEngine.LastError);
            return;
        }
        if(verificationStart!=0)VerificationFrameTiming?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(verificationStart).TotalMilliseconds);
        if(refractionEngine.RenderedFrames>renderedBefore)
        {
            lastMotionTick=now;SetCompositionCadence(true);
            VerificationPresented?.Invoke(System.Diagnostics.Stopwatch.GetTimestamp());
        }
        SelectLens(refractionEngine.FrameMatchesPlacement);
        if(refractionTimer is not null){
            // Same dirty/on-demand intent as Android: fast while moving, slower
            // inspection of an idle external desktop. The exact GPU comparison never
            // presents duplicate scene generations.
            bool active=now-lastMotionTick<=220;
            SetCompositionCadence(active);
            var interval=TimeSpan.FromMilliseconds(active?16:32);
            if(refractionTimer.Interval!=interval)refractionTimer.Interval=interval;
        }
        if(refractionEngine.LuminanceGeneration!=lastLuminanceGeneration && refractionEngine.LatestLuminance is {} lum)
        {
            lastLuminanceTick=now;lastLuminanceGeneration=refractionEngine.LuminanceGeneration;
            RegionLuminanceUpdated?.Invoke(lum);
        }
    }
    void StartRefractionTimer()
    {
        if(refractionTimer is null)
        {
            refractionTimer=new(DispatcherPriority.Render,foreground.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
            refractionTimer.Tick+=RefractionTick;
        }
        refractionTimer.Start();
    }
    void SetCompositionCadence(bool enable)
    {
        if(compositionCadence==enable)return;
        compositionCadence=enable;
        if(enable)System.Windows.Media.CompositionTarget.Rendering+=RefractionOnComposition;
        else System.Windows.Media.CompositionTarget.Rendering-=RefractionOnComposition;
    }
    void RefractionOnComposition(object? sender,EventArgs e)
    {
        // Only while the desktop or lens moved recently. Use the actual WPF/DWM
        // presentation cadence rather than the Windows timer resolution (~15.6ms).
        // No synchronous GPU readback and never an always-on rendering subscription.
        if(Environment.TickCount64-lastMotionTick>220){SetCompositionCadence(false);return;}
        lastCompositionPump=System.Diagnostics.Stopwatch.GetTimestamp();
        RefractionTick(sender,e);
    }
    void StopRefractionTimer()
    {
        SetCompositionCadence(false);
        refractionTimer?.Stop();
        scheduledFrame?.Abort();scheduledFrame=null;
    }
    void RefractionTick(object? sender,EventArgs e)
    {
        if(!usingRefraction || !foreground.IsVisible || handle==0){StopRefractionTimer();return;}
        long stamp=System.Diagnostics.Stopwatch.GetTimestamp();
        // During interactive rendering the timer is only a watchdog. Use it if
        // the WPF compositor has not ticked for two ordinary 60Hz frames.
        if(ReferenceEquals(sender,refractionTimer) && compositionCadence && lastCompositionPump!=0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(lastCompositionPump,stamp).TotalMilliseconds<32)return;
        // A timer and a rendering callback can arrive together. Coalesce those
        // two requests, but leave enough headroom for 120/144Hz displays.
        if(lastRefractionPump!=0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastRefractionPump,stamp).TotalMilliseconds<4)return;
        lastRefractionPump=stamp;
        if(!GetWindowRect(NativeWindow.Handle(foreground),out var bounds))return;
        int width=bounds.Right-bounds.Left,height=bounds.Bottom-bounds.Top;
        if(width<=0 || height<=0)return;
        var dpi=VisualTreeHelper.GetDpi(foreground);
        double radius=currentAppearance.ResolveCornerRadius(foreground.ActualWidth,foreground.ActualHeight);
        float rPx=(float)Math.Min(Math.Min(radius*dpi.DpiScaleX,width/2d),Math.Min(radius*dpi.DpiScaleY,height/2d));
        RenderRefractionFrame(bounds.Left,bounds.Top,width,height,rPx,forceLuminance:false);
    }
    void FallbackFromRefraction(LiquidRefractionFallbackReason reason,string? error)
    {
        nextRefractionRetryUtc=DateTimeOffset.UtcNow.AddSeconds(2);
        StopRefraction(reason,error);
    }
    void StopRefraction(LiquidRefractionFallbackReason reason,string? error)
    {
        usingRefraction=false;SelectLens(false);lastFrameRequest=null;
        RefractionFallbackReason=reason;
        RefractionError=error;
        StopRefractionTimer();
        SetCaptureAffinity(false);
        // Once exclusion is lifted, discard every old captured texture. Do not keep
        // VRAM or duplication subscriptions alive in ordinary system-glass fallback.
        if(reason==LiquidRefractionFallbackReason.Disabled)nextRefractionRetryUtc=DateTimeOffset.MinValue;
        DisposeRefraction();
    }
    void SetCaptureAffinity(bool exclude)
    {
        uint desired=exclude?D3D11Native.WDA_EXCLUDEFROMCAPTURE:D3D11Native.WDA_NONE;
        if(exclude)
        {
            bool okSub=handle!=0 && D3D11Native.SetWindowDisplayAffinity(handle,desired);
            nint fg=NativeWindow.Handle(foreground);
            bool okFg=fg!=0 && D3D11Native.SetWindowDisplayAffinity(fg,desired);
            displayAffinityApplied=okSub && okFg;
            if(!displayAffinityApplied){
                if(okSub)D3D11Native.SetWindowDisplayAffinity(handle,D3D11Native.WDA_NONE);
                if(okFg)D3D11Native.SetWindowDisplayAffinity(fg,D3D11Native.WDA_NONE);
            }
        }
        else if(displayAffinityApplied)
        {
            if(handle!=0)D3D11Native.SetWindowDisplayAffinity(handle,D3D11Native.WDA_NONE);
            nint fg=NativeWindow.Handle(foreground);
            if(fg!=0)D3D11Native.SetWindowDisplayAffinity(fg,D3D11Native.WDA_NONE);
            displayAffinityApplied=false;
        }
    }
    void DisposeRefraction()
    {
        StopRefractionTimer();
        refractionBrush?.Dispose();(refractionSurface as IDisposable)?.Dispose();refractionEngine?.Dispose();
        refractionBrush=null;refractionSurface=null;refractionEngine=null;lastLuminanceGeneration=0;
    }
    public void Hide(){if(usingRefraction)StopRefraction(LiquidRefractionFallbackReason.Disabled,null);StopRefractionTimer();if(IsVisible)ShowWindow(handle,0);}
    // Factory loading can finish after CreateBrush, even when the overlay stays stationary.
    void CheckFactory()
    {
        if(effectFactory is null)return;
        var status=effectFactory.LoadStatus;
        if(status==CompositionEffectFactoryLoadStatus.Pending)
        {
            pendingFactory??=new(TimeSpan.FromMilliseconds(100),DispatcherPriority.Background,FactoryTick,foreground.Dispatcher);
            return;
        }
        StopFactoryCheck();
        if(status!=CompositionEffectFactoryLoadStatus.Success)
            throw effectFactory.ExtendedError??new InvalidOperationException(status.ToString());
    }
    void FactoryTick(object? sender,EventArgs e)
    {
        try{CheckFactory();}
        catch(Exception ex){UseHostBackdrop(ex);}
    }
    void StopFactoryCheck()
    {
        if(pendingFactory is null)return;
        pendingFactory.Stop();pendingFactory.Tick-=FactoryTick;pendingFactory=null;
    }
    void UseHostBackdrop(Exception ex)
    {
        EffectError=$"0x{ex.HResult:X8} {ex.Message}";
        if(!dockShowing){surface!.Brush=brush;selectedBrush=brush;}
        DisposeEffects();
    }
    void DisposeEffects()
    {
        StopFactoryCheck();
        effectBrush?.Dispose();effectFactory?.Dispose();
        effectBrush=null;effectFactory=null;parameters=default;
    }
    public void Dispose()
    {
        StopRefraction(LiquidRefractionFallbackReason.Disabled,null);
        Hide();if(target is not null)target.Root=null;
        surface?.Dispose();DisposeEffects();clip?.Dispose();geometry?.Dispose();brush?.Dispose();target?.Dispose();compositor?.Dispose();
        surface=null;clip=null;geometry=null;brush=null;target=null;compositor=null;
        if(handle!=0){DestroyWindow(handle);handle=0;}
    }
    static nint WindowProc(nint hwnd,uint message,nint w,nint l)=>message==0x84?-1:DefWindowProc(hwnd,message,w,l);
    delegate nint WindowProcedure(nint h,uint message,nint w,nint l);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct WindowClass {public uint Style;public nint Procedure;public int ClassExtra,WindowExtra;public nint Instance,Icon,Cursor,Background;public string? Menu;public string Name;}
    [StructLayout(LayoutKind.Sequential)] struct NativeRect {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct QueueOptions {public int Size,ThreadType,ApartmentType;}
    [StructLayout(LayoutKind.Sequential)] struct Accent {public int State,Flags;public uint Color;public int Animation;}
    [StructLayout(LayoutKind.Sequential)] struct AttributeData {public int Attribute;public nint Data;public nuint Size;}
    [ComImport,Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ICompositorDesktopInterop {void CreateDesktopWindowTarget(nint hwnd,[MarshalAs(UnmanagedType.Bool)]bool topmost,out nint target);void EnsureOnThread(uint threadId);}
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions options,out nint controller);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern ushort RegisterClass(ref WindowClass cls);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint CreateWindowEx(uint extra,string cls,string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint DefWindowProc(nint h,uint m,nint w,nint l);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetLayeredWindowAttributes(nint h,uint key,byte alpha,uint flags);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint h,int index);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetWindowPos(nint h,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out NativeRect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h,int command);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint h);
    [DllImport("user32.dll")] static extern bool SetWindowCompositionAttribute(nint h,ref AttributeData data);
    [DllImport("user32.dll")] static extern int SetWindowRgn(nint h,nint region,bool redraw);
    [DllImport("gdi32.dll")] static extern nint CreateRoundRectRgn(int l,int t,int r,int b,int rx,int ry);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint region);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint h,int attribute,ref int value,int size);
}
