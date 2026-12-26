using LumaLyrics.Infrastructure;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class OverlayContrastTests
{
    static OverlayAppearance Liquid => OverlayThemes.All[0].Appearance;

    [Fact] public void LuminanceLinearizesSrgb()
    {
        Assert.Equal(0, OverlayContrast.RelativeLuminance(0,0,0));
        Assert.Equal(1, OverlayContrast.RelativeLuminance(255,255,255));
        Assert.Equal(.215860500113899, OverlayContrast.RelativeLuminance(128,128,128), 12);
        Assert.Equal(10 / 255d / 12.92, OverlayContrast.RelativeLuminance(10,10,10), 10);
        for (byte i = 0; i < 255; i++)
        {
            byte j = (byte)(i + 1);
            Assert.True(OverlayContrast.RelativeLuminance(i,i,i) < OverlayContrast.RelativeLuminance(j,j,j));
        }
    }

    [Fact] public void FixedLiquidProtectsOnlyCjkWithDarkOutlineOnLightText()
    {
        var fixedColor = Liquid with { AdaptiveContrast = false };
        var p = OverlayContrast.ResolveTextProtection(fixedColor,32,1,true,247,249,252);
        Assert.True(p.UseOutline);
        Assert.False(p.UseLightOutline);
        Assert.Equal(default, OverlayContrast.ResolveTextProtection(fixedColor,32,1,false,247,249,252));
    }

    [Fact] public void AdaptiveDarkTextKeepsSoftWhiteHaloWithoutShadow()
    {
        var dark = OverlayContrast.Paint(Liquid,true);
        var p = OverlayContrast.ResolveTextProtection(dark,32,1,false,32,40,50);
        Assert.True(p.UseOutline && p.UseLightOutline);
        Assert.Equal(1.4,p.HaloRadiusDip);
        Assert.Equal(.26,p.HaloOpacity);
    }

    [Fact] public void TransparentAndZeroOpacityUseStaticProtection()
    {
        var clear = OverlayThemes.All.Single(t => t.Appearance.Transparent).Appearance;
        foreach (var a in new[]{clear, clear with { Opacity=.8 }, Liquid with { Opacity=0, Shadow=false }})
        {
            Assert.True(OverlayContrast.ResolveTextProtection(a,32,1,false,255,255,255).UseOutline);
            Assert.Equal(default, OverlayContrast.ResolveTextProtection(a with { Shadow=false, AdaptiveContrast=false },32,1,true,0,0,0));
        }
    }

    [Theory, InlineData("frost"), InlineData("material"), InlineData("paper"), InlineData("card"), InlineData("aurora")]
    public void OtherVisibleMaterialsRemainUnchanged(string material)
        => Assert.Equal(default, OverlayContrast.ResolveTextProtection(Liquid with { Material=material },32,1,true,0,0,0));

    [Fact] public void SmallerNextLineHasThinnerAndFainterProtection()
    {
        var main = OverlayContrast.ResolveTextProtection(Liquid,32,1,true,255,255,255);
        var next = OverlayContrast.ResolveTextProtection(Liquid,20,.25,true,255,255,255);
        Assert.True(next.OutlineRadiusDip < main.OutlineRadiusDip);
        Assert.Equal(main.OutlineOpacity / 2,next.OutlineOpacity);
        Assert.Equal(main.HaloOpacity / 4,next.HaloOpacity);
        Assert.Equal(main,OverlayContrast.ResolveTextProtection(Liquid,32,double.NaN,true,255,255,255));
    }

    [Fact] public void HysteresisAvoidsFlippingOnMediumBackgrounds()
    {
        Assert.True(OverlayContrast.UseDarkText(.9,false));Assert.False(OverlayContrast.UseDarkText(.2,true));
        Assert.False(OverlayContrast.UseDarkText(.6,false));Assert.True(OverlayContrast.UseDarkText(.6,true));
        Assert.True(OverlayContrast.UseDarkText(double.NaN,true));Assert.False(OverlayContrast.UseDarkText(double.NaN,false));
    }
    [Fact] public void AdaptivePaintKeepsUserPreferencesAndLayoutUnmodified()
    {
        var chosen=OverlayThemes.All[0].Appearance with{Font="Consolas",Width=620};var dark=OverlayContrast.Paint(chosen,true);
        Assert.Equal("#202832",dark.Color);Assert.False(dark.Shadow);Assert.Equal(chosen.Font,dark.Font);Assert.Equal(620,dark.Width);
        Assert.Equal("#F7F9FC",chosen.Color);Assert.True(chosen.Shadow);Assert.True(chosen.AdaptiveContrast);
    }
    [Fact] public void FixedColorsOtherMaterialsAndTransparentModeAreRespected()
    {
        var liquid=OverlayThemes.All[0].Appearance;
        foreach(var appearance in new[]{liquid with{AdaptiveContrast=false,Color="#ABCDEF"},liquid with{Transparent=true},OverlayThemes.All[1].Appearance})Assert.Equal(appearance,OverlayContrast.Paint(appearance,true));
    }
}
