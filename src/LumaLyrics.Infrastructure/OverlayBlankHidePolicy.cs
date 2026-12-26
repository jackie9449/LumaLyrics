namespace LumaLyrics.Infrastructure;

public static class OverlayBlankHidePolicy
{
    public static readonly int[] Presets = [0, 5, 8, 10, 15, 30];

    public static int NormalizeSeconds(int seconds)
    {
        if (seconds <= 0) return 0;
        if (Array.IndexOf(Presets, seconds) >= 0) return seconds;
        return Math.Clamp(seconds, 5, 60);
    }
}

public sealed class OverlayBlankHideTracker
{
    string? trackKey;
    DateTime? blankSinceUtc;

    public bool Update(bool active, bool isBlankInterval, string? trackKey, int thresholdSeconds, DateTime utcNow)
    {
        int normalized = OverlayBlankHidePolicy.NormalizeSeconds(thresholdSeconds);
        if (!active || normalized <= 0 || !isBlankInterval)
        {
            this.trackKey = trackKey;
            blankSinceUtc = null;
            return false;
        }

        if (!string.Equals(this.trackKey, trackKey, StringComparison.Ordinal))
        {
            this.trackKey = trackKey;
            blankSinceUtc = utcNow;
            return false;
        }

        blankSinceUtc ??= utcNow;
        if (utcNow < blankSinceUtc.Value)
        {
            blankSinceUtc = utcNow;
            return false;
        }

        return utcNow - blankSinceUtc.Value >= TimeSpan.FromSeconds(normalized);
    }

    public void Reset()
    {
        trackKey = null;
        blankSinceUtc = null;
    }
}
