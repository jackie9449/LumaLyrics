using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class LiquidRefractionPolicyTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("luma-refraction-");

    private static OverlayAppearance LiquidEnabled => new()
    {
        Material = "liquid",
        SystemBlur = true,
        Transparent = false,
        Opacity = 0.16,
        GlassIntensity = 0.76,
        LiquidRefraction = true
    };

    [Fact]
    public void EligibilityChecksEveryFallbackCondition()
    {
        Assert.Equal(LiquidRefractionFallbackReason.None,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.Disabled,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled with { LiquidRefraction = false }, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.UnsupportedMaterial,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled with { Material = "frost" }, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.UnsupportedMaterial,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled with { SystemBlur = false }, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.TransparentOrZeroOpacity,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled with { Transparent = true }, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.TransparentOrZeroOpacity,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled with { Opacity = 0 }, false, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.HighContrast,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled, true, true, true));
        Assert.Equal(LiquidRefractionFallbackReason.TransparencyDisabled,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled, false, false, true));
        Assert.Equal(LiquidRefractionFallbackReason.UnsupportedOs,
            LiquidRefractionPolicy.EvaluateEligibility(LiquidEnabled, false, true, false));
    }

    [Fact]
    public void ParametersScaleMonotonicallyWithGlassIntensity()
    {
        var low = LiquidRefractionPolicy.ComputeParameters(LiquidEnabled with { GlassIntensity = 0.0 });
        var mid = LiquidRefractionPolicy.ComputeParameters(LiquidEnabled with { GlassIntensity = 0.5 });
        var high = LiquidRefractionPolicy.ComputeParameters(LiquidEnabled with { GlassIntensity = 1.0 });

        Assert.True(low.BlurRadiusDip < mid.BlurRadiusDip && mid.BlurRadiusDip < high.BlurRadiusDip);
        Assert.True(low.RefractionStrengthPx < mid.RefractionStrengthPx && mid.RefractionStrengthPx < high.RefractionStrengthPx);
        Assert.True(low.DispersionPx < mid.DispersionPx && mid.DispersionPx < high.DispersionPx);
        Assert.True(low.Saturation < mid.Saturation && mid.Saturation < high.Saturation);
        var dock = LiquidRefractionPolicy.ComputeParameters(LiquidEnabled);
        Assert.Equal(3.2f, dock.BlurRadiusDip, 4);
        Assert.Equal(18f, dock.RefractionStrengthPx, 4);
        Assert.Equal(1.45f, dock.DispersionPx, 4);
        Assert.Equal(1.28f, dock.Saturation, 4);
        Assert.InRange(high.TintOpacity, 0f, 0.42f);
    }

    [Theory]
    [InlineData(0f,0f)]
    [InlineData(3.2f,2.34752f)]
    [InlineData(4.8f,3.27128f)]
    [InlineData(6.4f,4.19504f)]
    public void AndroidRenderEffectRadiusUsesHwuiSigma(float radius,float expected)
    {
        Assert.Equal(expected,LiquidRefractionPolicy.AndroidBlurSigmaPx(radius),4);
    }

    [Fact]
    public void RegionLuminanceWeightsCenterAndReportsSpread()
    {
        const int w = 9, h = 2;
        var bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            byte value = x < 3 ? (byte)255 : x < 6 ? (byte)128 : (byte)0;
            int idx = (y * w + x) * 4;
            bgra[idx] = value;
            bgra[idx + 1] = value;
            bgra[idx + 2] = value;
            bgra[idx + 3] = 255;
        }

        var appearance = LiquidEnabled with { Background = "#808080", Opacity = 0.01 };
        var summary = LiquidRefractionPolicy.EvaluateRegionLuminance(bgra, w, h, appearance);

        Assert.True(summary.LeftLuminance > 0.99);
        Assert.InRange(summary.CenterLuminance, 0.49, 0.51);
        Assert.True(summary.RightLuminance < 0.01);
        Assert.True(summary.Spread > 0.95);
        Assert.InRange(summary.WeightedLuminance, 0.45, 0.55);
    }

    [Fact]
    public void AppearanceAndSettingsRoundTripPreservesOptInDefaultOff()
    {
        var store = new SettingsStore(temp.FullName);
        var initial = store.Load();
        Assert.False(initial.OverlayLiquidRefraction);
        Assert.False(OverlayAppearance.From(initial).LiquidRefraction);

        LiquidEnabled.Apply(initial);
        store.Save(initial);
        var reloaded = store.Load();
        Assert.True(reloaded.OverlayLiquidRefraction);
        Assert.True(OverlayAppearance.From(reloaded).LiquidRefraction);
    }

    public void Dispose() => temp.Delete(true);
}
