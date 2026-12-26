namespace LumaLyrics.Infrastructure;

public sealed record OverlayMonitorPlacement(double Horizontal,double Vertical);
public readonly record struct OverlayMonitorInfo(string Id,OverlayBounds WorkArea,bool IsPrimary);

// Device rectangles are physical screen pixels; the stored position is independent of resolution and DPI.
public static class OverlayMonitorLayout
{
    public static bool SameMonitor(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    public static OverlayMonitorInfo? Resolve(IReadOnlyList<OverlayMonitorInfo> monitors,string? preferred,string? current)
    {
        if(monitors.Count==0)return null;
        foreach(var monitor in monitors)
            if(SameMonitor(monitor.Id,preferred))return monitor;
        // A missing explicit preference is retained by the caller. Use the primary display until it returns.
        if(string.IsNullOrWhiteSpace(preferred))
            foreach(var monitor in monitors)
                if(SameMonitor(monitor.Id,current))return monitor;
        foreach(var monitor in monitors)
            if(monitor.IsPrimary)return monitor;
        return monitors[0];
    }
    static double Fraction(double value)=>double.IsFinite(value)?Math.Clamp(value,0,1):.5;
    public static OverlayMonitorPlacement Capture(OverlayBounds window,OverlayBounds area)
    {
        var bounds=OverlayScreenLayout.Contain(window,area);
        double horizontal=area.Width>bounds.Width?(bounds.Left-area.Left)/(area.Width-bounds.Width):.5;
        double vertical=area.Height>bounds.Height?(bounds.Top-area.Top)/(area.Height-bounds.Height):.5;
        return new(Fraction(horizontal),Fraction(vertical));
    }
    public static OverlayBounds Restore(double width,double height,OverlayBounds area,OverlayMonitorPlacement? placement,double bottomInset=60)
    {
        var size=OverlayScreenLayout.Contain(new(area.Left,area.Top,width,height),area);
        if(placement is null)
            return OverlayScreenLayout.Contain(size with{Left=OverlayScreenLayout.CenteredLeft(size.Width,area),Top=area.Bottom-size.Height-bottomInset},area);
        return size with {
            Left=area.Left+(area.Width-size.Width)*Fraction(placement.Horizontal),
            Top=area.Top+(area.Height-size.Height)*Fraction(placement.Vertical)};
    }
    public static Dictionary<string,OverlayMonitorPlacement> Normalize(Dictionary<string,OverlayMonitorPlacement>? placements)
    {
        var result=new Dictionary<string,OverlayMonitorPlacement>(StringComparer.OrdinalIgnoreCase);
        if(placements is not null)
            foreach(var (key,value) in placements)
                if(!string.IsNullOrWhiteSpace(key) && value is not null)
                    result[key]=new(Fraction(value.Horizontal),Fraction(value.Vertical));
        return result;
    }
}
