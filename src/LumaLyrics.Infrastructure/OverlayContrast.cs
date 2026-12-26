namespace LumaLyrics.Infrastructure;

public readonly record struct OverlayTextProtection(bool UseOutline, bool UseLightOutline,
    double OutlineRadiusDip, double OutlineOpacity, double HaloRadiusDip, double HaloOpacity);

public static class OverlayContrast
{
    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linear(byte channel)
        {
            double v = channel / 255d;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(r) + .7152 * Linear(g) + .0722 * Linear(b);
    }

    public static OverlayTextProtection ResolveTextProtection(OverlayAppearance appearance, double fontSize,
        double lineOpacity, bool hasCjk, byte textR, byte textG, byte textB)
    {
        bool liquid = appearance.Material == "liquid" && !appearance.Transparent && appearance.Opacity > 0;
        bool clear = appearance.Transparent || appearance.Opacity <= 0;
        if (!(liquid && (hasCjk || appearance.AdaptiveContrast) ||
              clear && (appearance.Shadow || appearance.AdaptiveContrast))) return default;

        double opacity = Math.Clamp(double.IsFinite(lineOpacity) ? lineOpacity : 1, 0, 1);
        double strength = appearance.Shadow ? Math.Clamp(appearance.ShadowStrength, 0, 1) : 0;
        double radius = hasCjk
            ? Math.Min(1.85, Math.Clamp(fontSize * .048, .9, 1.65) + .25 * strength)
            : Math.Min(1.5, Math.Clamp(fontSize * .040, .75, 1.35) + .15 * strength);
        var halo = strength > 0 ? (1.8 + 1.4 * strength, .36 * strength * opacity)
            : liquid && appearance.AdaptiveContrast ? (1.4, .26 * opacity) : (0d, 0d);
        return new(true, RelativeLuminance(textR, textG, textB) <= .179, radius,
            Math.Clamp((.82 + .12 * strength) * Math.Sqrt(opacity), 0, 1), halo.Item1, halo.Item2);
    }

    // Separate entry/exit thresholds prevent flicker on medium-bright backgrounds.
    public static bool UseDarkText(double brightness,bool wasDark)
        =>double.IsFinite(brightness)?brightness>(wasDark?.50:.64):wasDark;
    public static OverlayAppearance Paint(OverlayAppearance appearance,bool dark)
        =>appearance.AdaptiveContrast && appearance.Material=="liquid" && !appearance.Transparent
            ?appearance with{Color=dark?"#202832":"#F7F9FC",Shadow=!dark && appearance.Shadow}
            :appearance;
}
