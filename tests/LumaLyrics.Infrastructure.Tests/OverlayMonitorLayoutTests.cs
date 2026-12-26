using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class OverlayMonitorLayoutTests
{
    static readonly OverlayMonitorInfo Primary=new("DISPLAY1",new(0,0,1920,1040),true);
    static readonly OverlayMonitorInfo Left=new("DISPLAY2",new(-2560,-400,2560,1400),false);

    [Fact]
    public void ExplicitDisplayOverridesCurrentAndDefault()
    {
        Assert.Equal(Left,OverlayMonitorLayout.Resolve([Primary,Left],"display2","DISPLAY1"));
        Assert.Equal(Primary,OverlayMonitorLayout.Resolve([Primary,Left],"DISPLAY1","DISPLAY2"));
        Assert.Equal(Left,OverlayMonitorLayout.Resolve([Primary,Left],null,"DISPLAY2"));
    }
    [Fact]
    public void DisconnectedTargetFallsBackButCanBeReusedAfterReconnect()
    {
        const string preferred="DISPLAY2";
        Assert.Equal(Primary,OverlayMonitorLayout.Resolve([Primary],preferred,null));
        Assert.Equal(Left,OverlayMonitorLayout.Resolve([Primary,Left],preferred,"DISPLAY1"));
        Assert.Null(OverlayMonitorLayout.Resolve([],preferred,null));
    }
    [Fact]
    public void IndependentPositionSurvivesNegativeCoordinatesAndRearrangement()
    {
        var position=new OverlayBounds(-2000,600,820,100);
        var saved=OverlayMonitorLayout.Capture(position,Left.WorkArea);
        var recovered=OverlayMonitorLayout.Restore(position.Width,position.Height,Left.WorkArea,saved);
        Assert.Equal(position.Left,recovered.Left,6);
        Assert.Equal(position.Top,recovered.Top,6);
        var moved=Left.WorkArea with {Left=1920,Top=-220};
        var restored=OverlayMonitorLayout.Restore(position.Width,position.Height,moved,saved);
        Assert.Equal(position.Left+4480,restored.Left,6);
        Assert.Equal(position.Top+180,restored.Top,6);
        var primaryPosition=OverlayMonitorLayout.Capture(new(140,400,820,100),Primary.WorkArea);
        Assert.NotEqual(saved,primaryPosition);
    }
    [Fact]
    public void SmallerOrHigherDpiDisplayRetainsVisibleBounds()
    {
        var area=new OverlayBounds(-900,-150,900,600);
        var placement=new OverlayMonitorPlacement(.85,.95);
        var restored=OverlayMonitorLayout.Restore(1800,1000,area,placement);
        Assert.Equal(area,restored);
        var smaller=OverlayMonitorLayout.Restore(700,200,area,placement);
        Assert.True(smaller.Left>=area.Left&&smaller.Top>=area.Top&&smaller.Right<=area.Right&&smaller.Bottom<=area.Bottom);
        Assert.Equal(placement,OverlayMonitorLayout.Capture(smaller,area));
    }
    [Fact]
    public void DefaultPositionsUseSelectedWorkAreaAndBottomInset()
    {
        var area=new OverlayBounds(-1920,-200,1920,1000);
        var result=OverlayMonitorLayout.Restore(820,140,area,null,60);
        Assert.Equal(-1370,result.Left);Assert.Equal(600,result.Top);
    }
    [Fact]
    public void NormalizationKeepsIndependentValidPositionsAndHandlesNull()
    {
        var map=OverlayMonitorLayout.Normalize(new()
        {
            ["DISPLAY1"]=new(-1,2),["DISPLAY2"]=new(.22,.73),["DISPLAY3"]=null!,[""]=new(.5,.5)
        });
        Assert.Equal(2,map.Count);
        Assert.Equal(new OverlayMonitorPlacement(0,1),map["display1"]);
        Assert.Equal(new OverlayMonitorPlacement(.22,.73),map["display2"]);
        Assert.Empty(OverlayMonitorLayout.Normalize(null));
        Assert.Equal(new OverlayBounds(550,470,820,100),OverlayMonitorLayout.Restore(820,100,Primary.WorkArea,new(double.NaN,double.PositiveInfinity)));
    }
}
