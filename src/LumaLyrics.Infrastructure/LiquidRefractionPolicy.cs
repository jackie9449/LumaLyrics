namespace LumaLyrics.Infrastructure;

public enum LiquidRefractionFallbackReason
{
    None,
    Disabled,
    UnsupportedMaterial,
    TransparentOrZeroOpacity,
    HighContrast,
    TransparencyDisabled,
    UnsupportedOs,
    CaptureUnavailable,
    DrmBlackFrame,
    DeviceLost,
    RenderError
}

public sealed record LiquidRefractionParameters(
    float BlurRadiusDip,
    float RefractionStrengthPx,
    float DispersionPx,
    float RimBandPx,
    float Saturation,
    float SpecularStrength,
    float TintOpacity);

public sealed record RegionLuminanceSummary(
    double WeightedLuminance,
    double LeftLuminance,
    double CenterLuminance,
    double RightLuminance,
    double Spread);

public static class LiquidRefractionPolicy
{
    public static LiquidRefractionFallbackReason EvaluateEligibility(
        OverlayAppearance appearance,
        bool highContrast,
        bool transparencyAllowed,
        bool osSupported)
    {
        if (!appearance.LiquidRefraction)
            return LiquidRefractionFallbackReason.Disabled;
        if (!appearance.SystemBlur || appearance.Material != "liquid")
            return LiquidRefractionFallbackReason.UnsupportedMaterial;
        if (appearance.Transparent || !double.IsFinite(appearance.Opacity) || appearance.Opacity <= 0)
            return LiquidRefractionFallbackReason.TransparentOrZeroOpacity;
        if (highContrast)
            return LiquidRefractionFallbackReason.HighContrast;
        if (!transparencyAllowed)
            return LiquidRefractionFallbackReason.TransparencyDisabled;
        if (!osSupported)
            return LiquidRefractionFallbackReason.UnsupportedOs;
        return LiquidRefractionFallbackReason.None;
    }

    public static LiquidRefractionParameters ComputeParameters(OverlayAppearance appearance)
    {
        float i = (float)(double.IsFinite(appearance.GlassIntensity) ? Math.Clamp(appearance.GlassIntensity, 0, 1) : 0.55);
        double opacity = double.IsFinite(appearance.Opacity) ? Math.Clamp(appearance.Opacity, 0, 1) : 0.16;
        // .76 is the desktop liquid preset and reproduces the Android navigation lens.
        float k = 0.50f + 0.50f * i / 0.76f;
        return new(3.2f*k, 18f*k, 1.45f*k, 16f, 1f+0.28f*k, k,
            (float)Math.Clamp(opacity * 0.45, 0, 0.42));
    }

    // Android RenderEffect receives a radius, not Gaussian sigma. HWUI JNI converts
    // this through Blur::convertRadiusToSigma (AOSP libs/hwui/utils/Blur.cpp).
    public static float AndroidBlurSigmaPx(float radiusPx) =>
        radiusPx>0 ? .57735f*radiusPx+.5f : 0;

    public static RegionLuminanceSummary EvaluateRegionLuminance(
        ReadOnlySpan<byte> bgra,
        int width,
        int height,
        OverlayAppearance appearance)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return new(0.5, 0.5, 0.5, 0.5, 0);

        double leftSum = 0, centerSum = 0, rightSum = 0;
        int leftCount = 0, centerCount = 0, rightCount = 0;
        int leftEnd = Math.Max(1, width / 3);
        int rightStart = Math.Min(width - 1, width - leftEnd);

        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int offset = row + x * 4;
                double b = bgra[offset];
                double g = bgra[offset + 1];
                double r = bgra[offset + 2];
                double lum = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
                if (x < leftEnd)
                {
                    leftSum += lum;
                    leftCount++;
                }
                else if (x >= rightStart)
                {
                    rightSum += lum;
                    rightCount++;
                }
                else
                {
                    centerSum += lum;
                    centerCount++;
                }
            }
        }

        double left = leftCount > 0 ? leftSum / leftCount : 0.5;
        double right = rightCount > 0 ? rightSum / rightCount : left;
        double center = centerCount > 0 ? centerSum / centerCount : (left + right) * 0.5;

        double rawWeighted = 0.25 * left + 0.50 * center + 0.25 * right;
        var tint = ParseHexRgb(appearance.Background);
        double tintLum = (0.2126 * tint.R + 0.7152 * tint.G + 0.0722 * tint.B) / 255.0;
        double blend = ComputeParameters(appearance).TintOpacity;
        double weighted = Math.Clamp(rawWeighted * (1.0 - blend) + tintLum * blend, 0, 1);

        double min = Math.Min(left, Math.Min(center, right));
        double max = Math.Max(left, Math.Max(center, right));
        return new(weighted, left, center, right, max - min);
    }

    private static (byte R, byte G, byte B) ParseHexRgb(string hex)
    {
        if (hex.Length == 7 && hex[0] == '#'
            && byte.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
            && byte.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
            && byte.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            return (r, g, b);
        return (19, 32, 45);
    }
}
