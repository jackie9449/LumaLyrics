using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

/// <summary>Android-only scheduling decisions; no dependencies on Android or wall-clock time.</summary>
public static class AndroidMediaPowerPolicy
{
    public const long HealthyFullScanMs = 30_000;
    public const long RecoveryFullScanMs = 10_000;
    public const long PlayingSampleMs = 10_000;
    public const long IdleSampleMs = 15_000;
    public const long RecoverySampleMs = 1_000;
    public const long RecoveryWindowMs = 30_000;

    // Preserve the previous preferred-player precedence, and platform enumeration order.
    public static int SelectSession(IReadOnlyList<(string Package, bool Playing)> sessions, string preferred)
    {
        for (int i = 0; i < sessions.Count; i++)
            if (sessions[i].Package == preferred && sessions[i].Playing) return i;
        for (int i = 0; i < sessions.Count; i++)
            if (sessions[i].Package == preferred) return i;
        for (int i = 0; i < sessions.Count; i++)
            if (sessions[i].Playing) return i;
        return -1;
    }

    public static long? NextFullScan(bool consumerActive, bool healthy) =>
        !consumerActive ? null : healthy ? HealthyFullScanMs : RecoveryFullScanMs;

    public static long? NextSample(bool consumerActive, bool hasController, PlayState state, bool recovering) =>
        !consumerActive || !hasController ? null
            : recovering ? RecoverySampleMs : state == PlayState.Playing ? PlayingSampleMs : IdleSampleMs;

    public static bool NeedsOverlayWindow(bool interactive, bool overlayRunning, bool visible,
        bool immersive, bool instrumental, bool hasTrack) =>
        interactive && overlayRunning && visible && !immersive && !instrumental && hasTrack;

    // Screen-on includes a lit lock screen: retain the notification's live lyric there.
    public static bool NeedsNotificationLyrics(bool interactive, bool overlayRunning, bool playing,
        bool instrumental, bool hasTrack) =>
        interactive && overlayRunning && playing && !instrumental && hasTrack;

    public static bool MissedSemanticChange(PlaybackSnapshot? before, PlaybackSnapshot? after)
    {
        if (before is null || after is null) return before != after;
        if (before.Generation != after.Generation || before.Revision != after.Revision ||
            before.Track != after.Track || before.Status != after.Status || before.Rate != after.Rate ||
            before.CanPlay != after.CanPlay || before.CanPause != after.CanPause ||
            before.CanNext != after.CanNext || before.CanPrevious != after.CanPrevious ||
            before.CanSeek != after.CanSeek || before.Quality != after.Quality)
            return true;
        // An ordinary progressing native clock is not a missed callback. Only an
        // authoritative discontinuity should temporarily increase the fallback rate.
        if (before.Status != PlayState.Playing || after.Status != PlayState.Playing ||
            before.Quality != PositionQuality.Reliable || after.Quality != PositionQuality.Reliable ||
            before.PositionMs is not double oldPosition || after.PositionMs is not double newPosition ||
            before.TimelineUtc is not DateTimeOffset oldTime || after.TimelineUtc is not DateTimeOffset newTime ||
            newTime < oldTime || (newTime - oldTime).TotalMilliseconds > 90_000)
            return false;
        double expected = oldPosition + (newTime - oldTime).TotalMilliseconds *
            (after.Rate is > 0 and <= 4 ? after.Rate.Value : 1);
        if (after.Track.DurationMs is double duration) expected = Math.Min(duration, expected);
        return Math.Abs(expected - newPosition) > 1_500;
    }
}
