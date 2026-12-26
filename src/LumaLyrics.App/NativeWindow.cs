using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
namespace LumaLyrics.App;

internal static class NativeWindow
{
    const int GwlExStyle = -20;
    const int DwmwaUseImmersiveDarkMode=20,DwmwaWindowCornerPreference=33,DwmwaBorderColor=34;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd,int attribute,in int value,int size);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint h,int i);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint h,int i,nint v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out RectNative rect);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint h,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint h,int id);
    [StructLayout(LayoutKind.Sequential)] internal struct RectNative { public int Left,Top,Right,Bottom; }
    public static nint Handle(Window w) => new WindowInteropHelper(w).Handle;
    internal static void ApplyFrameChrome(Window w,string themeId,bool isDark)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        var handle=Handle(w);if(handle==0)return;
        int darkMode=isDark?1:0;
        int corners=themeId switch
        {
            "liquid" or "frost" or "material"=>2,
            "studio" or "bauhaus"=>3,
            "paper"=>1,
            _=>2
        };
        const int noBorderColor=unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(handle,DwmwaUseImmersiveDarkMode,darkMode,sizeof(int));
        DwmSetWindowAttribute(handle,DwmwaWindowCornerPreference,corners,sizeof(int));
        DwmSetWindowAttribute(handle,DwmwaBorderColor,noBorderColor,sizeof(int));
    }
    public static bool IsClickThrough(Window w)=>(GetWindowLongPtr(Handle(w),GwlExStyle)&0x20)!=0;
    public static void NoActivate(Window w) { var h=Handle(w); SetWindowLongPtr(h,GwlExStyle,GetWindowLongPtr(h,GwlExStyle) | 0x08000000 | 0x80); }
    public static void ClickThrough(Window w,bool enabled)
    {
        var h=Handle(w); var style=GetWindowLongPtr(h,GwlExStyle);
        SetWindowLongPtr(h,GwlExStyle,enabled ? style | 0x20 : style & ~0x20);
        SetWindowPos(h,0,0,0,0,0,0x37);
    }
    public static (double Left,double Top) Location(Window w) { GetWindowRect(Handle(w),out var r); return (r.Left,r.Top); }
    internal static System.Drawing.Rectangle Bounds(Window w){GetWindowRect(Handle(w),out var r);return System.Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);}
    public static void Place(Window w,double? left,double? top,bool bottom = false,double bottomInset=60)
    {
        var h=Handle(w); GetWindowRect(h,out var r); int width=r.Right-r.Left, height=r.Bottom-r.Top;
        var point=new System.Drawing.Point((int)(left ?? r.Left),(int)(top ?? r.Top));
        var area=Forms.Screen.FromPoint(point).WorkingArea;
        int x=left.HasValue ? (int)left : area.Left+(area.Width-width)/2;
        int y=top.HasValue ? (int)top : bottom ? area.Bottom-height-(int)Math.Round(bottomInset) : area.Top+(area.Height-height)/2;
        x=Math.Clamp(x,area.Left,Math.Max(area.Left,area.Right-width)); y=Math.Clamp(y,area.Top,Math.Max(area.Top,area.Bottom-height));
        SetWindowPos(h,0,x,y,0,0,0x15);
    }
    internal static void PlaceWithin(Window w,LumaLyrics.Infrastructure.OverlayBounds requested,System.Drawing.Rectangle area)
    {
        var h=Handle(w);if(h==0)return;
        var limited=LumaLyrics.Infrastructure.OverlayScreenLayout.Contain(requested,new(area.Left,area.Top,area.Width,area.Height));
        int width=(int)Math.Floor(limited.Width),height=(int)Math.Floor(limited.Height);
        int x=Math.Clamp((int)Math.Round(limited.Left),area.Left,area.Right-width);
        int y=Math.Clamp((int)Math.Round(limited.Top),area.Top,area.Bottom-height);
        var bounds=Bounds(w);if(bounds.Left==x && bounds.Top==y && bounds.Width==width && bounds.Height==height)return;
        SetWindowPos(h,0,x,y,width,height,0x14); // SWP_NOACTIVATE | SWP_NOZORDER
    }
    public static void ClampVisible(Window w) { var p=Location(w); Place(w,p.Left,p.Top); }
}
