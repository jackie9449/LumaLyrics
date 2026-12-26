namespace LumaLyrics.Infrastructure;

/// <summary>Pure policy for exact Android artwork rendering/cache decisions.</summary>
public static class AndroidRenderPowerPolicy
{
    public const long MissingArtworkRetryMs = 30_000;

    public static bool ShouldProbeArtwork(bool recordingChanged, bool hasArtwork, long nowMs, long retryAtMs) =>
        recordingChanged || (!hasArtwork && nowMs >= retryAtMs);

    public static long ArtworkRetryAt(bool found, long nowMs) => found ? 0 : nowMs + MissingArtworkRetryMs;

    // Preserve historical integer sampling coordinates, not approximate downsampling.
    public static int CenterSample(int index, int dimension, int samples) =>
        (2 * index + 1) * dimension / (2 * samples);
}
