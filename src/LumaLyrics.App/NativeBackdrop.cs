using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using LumaLyrics.Infrastructure;
using System.ComponentModel;
namespace LumaLyrics.App;

// The OS backdrop is clipped in its own compositor visual, behind the layered lyric text.
internal sealed class NativeBackdrop : IDisposable
{
    [DllImport("user32.dll")] static extern int SetWindowRgn(nint hwnd,nint region,bool redraw);
    [DllImport("gdi32.dll")] static extern nint CreateRoundRectRgn(int l,int t,int r,int b,int ellipseWidth,int ellipseHeight);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    readonly Window window;
    internal event Action<bool>? DockFinishChanged;
    void OnDockFinish(bool show)=>DockFinishChanged?.Invoke(show);
    DesktopGlassHost? host;
    OverlayAppearance appearance=new();
    bool allowed,disposed,unavailable;
    (int Width,int Height,int RadiusX,int RadiusY)? foregroundRegion;
    readonly UserPreferenceChangedEventHandler preferencesChanged;
    readonly DependencyPropertyDescriptor opacityProperty=DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty,typeof(Window));
    public string Status {get;private set;}="背景模糊未启用";
    public bool Accepted {get;private set;}
    public NativeBackdrop(Window window)
    {
        this.window=window;opacityProperty.AddValueChanged(window,OpacityChanged);
        preferencesChanged=(_,_)=>{if(!disposed && !window.Dispatcher.HasShutdownStarted)window.Dispatcher.BeginInvoke(new Action(()=>{if(!disposed)Apply(appearance,true);}));};
        SystemEvents.UserPreferenceChanged+=preferencesChanged;
    }
    void OpacityChanged(object? sender,EventArgs e)=>Refresh();
    internal bool HostVisible=>host?.IsVisible==true;
    internal bool GlassUsingEffectPipeline=>host?.UsingEffectPipeline==true;
    internal bool UsingLiquidRefraction=>host?.UsingLiquidRefraction==true;
    internal LiquidRefractionFallbackReason RefractionFallbackReason=>host?.RefractionFallbackReason??LiquidRefractionFallbackReason.Disabled;
    internal string? RefractionError=>host?.RefractionError;
    internal void SetVerificationFrameTiming(Action<double> sink,Action<long>? presented){if(host is {} h){h.VerificationFrameTiming=sink;h.VerificationPresented=presented;}}
    internal void FreezeForSyntheticCapture()=>host?.FreezeForSyntheticCapture();
    internal long RefractionCapturedFrames=>host?.RefractionCapturedFrames??0;
    internal long RefractionUniqueFrames=>host?.RefractionUniqueFrames??0;
    internal long RefractionRenderedFrames=>host?.RefractionRenderedFrames??0;
    internal bool DisplayAffinityApplied=>host?.DisplayAffinityApplied==true;
    internal RegionLuminanceSummary? LatestRegionLuminance=>host?.LatestRegionLuminance;
    internal event Action<RegionLuminanceSummary>? RegionLuminanceUpdated;
    internal void SimulateRefractionFallback(LiquidRefractionFallbackReason reason)
    {
        host?.SimulateRefractionFallback(reason);
        UpdateStatus();
    }
    internal float GlassBlurAmount=>host?.CurrentBlurAmount??0;
    internal float GlassSaturation=>host?.CurrentSaturation??0;
    internal string? GlassEffectError=>host?.EffectError;
    internal bool HostInputTransparent=>host?.IsInputTransparent==true;
    internal nint HostHandle=>host?.Handle??0;
    internal float HostOpacity=>HostVisible?host?.Opacity??0:0;
    internal long GeometryUpdates=>host?.GeometryUpdates??0;
    internal long PositionUpdates=>host?.PositionUpdates??0;
    internal long RegionUpdates {get;private set;}
    public void Apply(OverlayAppearance a,bool force=false)
    {
        appearance=a;
        bool requested=a.SystemBlur && !a.Transparent && a.Opacity>0 && a.Material is "liquid" or "frost";
        bool nextAllowed=requested && !SystemParameters.HighContrast && TransparencyAllowed();
        if(force || nextAllowed!=allowed)unavailable=false;allowed=nextAllowed;
        Refresh();
        UpdateStatus();
    }
    void UpdateStatus()
    {
        bool requested=appearance.SystemBlur && !appearance.Transparent && appearance.Opacity>0 && appearance.Material is "liquid" or "frost";
        if(!requested)Status="背景模糊未启用";
        else if(!allowed)Status="使用半透明材质 · 系统透明效果不可用";
        else if(UsingLiquidRefraction)Status="真·液态光学折射 · 文字保持清晰";
        else if(appearance.LiquidRefraction && appearance.Material=="liquid" && Accepted && RefractionFallbackReason==LiquidRefractionFallbackReason.DrmBlackFrame)
            Status="受保护画面已回退至系统玻璃 · 文字保持清晰";
        else if(appearance.LiquidRefraction && appearance.Material=="liquid" && Accepted && RefractionFallbackReason is not (LiquidRefractionFallbackReason.None or LiquidRefractionFallbackReason.Disabled))
            Status="折射不可用，已回退至系统玻璃 · 文字保持清晰";
        else Status=Accepted?"实时圆角背景柔化 · 文字保持清晰":window.IsVisible?"使用半透明材质 · 系统玻璃不可用":"显示悬浮歌词后预览实时玻璃";
    }
    public void Refresh()
    {
        if(disposed)return;
        if(unavailable || !allowed || !window.IsVisible || NativeWindow.Handle(window)==0){host?.Hide();Accepted=false;return;}
        try
        {
            if(host is null){host=new(window);host.RegionLuminanceUpdated+=OnRegionLuminance;host.DockFinishChanged+=OnDockFinish;}
            host.Update(appearance);Accepted=host.IsVisible;
            UpdateStatus();
        }
        catch(Exception ex) when(ex is EntryPointNotFoundException or DllNotFoundException or ExternalException or TypeLoadException or NotSupportedException or InvalidCastException)
        {if(host is not null)host.RegionLuminanceUpdated-=OnRegionLuminance;host?.Dispose();host=null;Accepted=false;unavailable=true;}
    }
    void OnRegionLuminance(RegionLuminanceSummary summary)=>RegionLuminanceUpdated?.Invoke(summary);
    public void RoundRegion(double radius)
    {
        var handle=NativeWindow.Handle(window);if(handle==0)return;
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(window);
        // HRGN has integer-only coverage. Keep its cutoff outside the antialiased WPF silhouette.
        const int guard=2;
        var size=((int)Math.Ceiling(window.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(window.ActualHeight*dpi.DpiScaleY),(int)Math.Ceiling(radius*2*dpi.DpiScaleX),(int)Math.Ceiling(radius*2*dpi.DpiScaleY));
        if(foregroundRegion==size)return;
        RegionUpdates++;var region=CreateRoundRectRgn(-guard,-guard,size.Item1+guard+1,size.Item2+guard+1,size.Item3+guard*2,size.Item4+guard*2);
        if(region!=0 && SetWindowRgn(handle,region,true)==0)DeleteObject(region); // Successful SetWindowRgn transfers ownership to Windows.
        else if(region!=0)foregroundRegion=size;
    }
    static bool TransparencyAllowed()
    {
        try {using var key=Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize");return key?.GetValue("EnableTransparency") is not int v || v!=0;}
        catch(System.Security.SecurityException){return false;}
    }
    public void Dispose(){if(disposed)return;disposed=true;SystemEvents.UserPreferenceChanged-=preferencesChanged;opacityProperty.RemoveValueChanged(window,OpacityChanged);if(host is not null)host.RegionLuminanceUpdated-=OnRegionLuminance;host?.Dispose();host=null;Accepted=false;}
}
