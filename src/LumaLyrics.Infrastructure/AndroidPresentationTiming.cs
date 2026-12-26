using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public enum AndroidPresentationSlot
{
    Overlay, NotificationLyrics, WindowMaintenance, NotificationProgress,
    ImmersiveLyrics, ActivityProgress, ActivityClock
}

/// <summary>One monotonic deadline per independent consumer, with stale-entry rejection.</summary>
public sealed class AndroidPresentationDeadlines
{
    public sealed record Entry(AndroidPresentationSlot Slot, object? Owner, long At, long Revision, Action Callback);
    private sealed class OwnerKeyComparer : IEqualityComparer<(AndroidPresentationSlot Slot, object? Owner)>
    {
        public bool Equals((AndroidPresentationSlot Slot, object? Owner) x, (AndroidPresentationSlot Slot, object? Owner) y) =>
            x.Slot == y.Slot && ReferenceEquals(x.Owner, y.Owner);
        public int GetHashCode((AndroidPresentationSlot Slot, object? Owner) key) =>
            HashCode.Combine(key.Slot, key.Owner is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Owner));
    }
    private readonly Dictionary<(AndroidPresentationSlot Slot, object? Owner), Entry> entries = new(new OwnerKeyComparer());
    private long revision;
    public long? NextAt => entries.Count == 0 ? null : entries.Values.Min(e => e.At);
    public void Set(AndroidPresentationSlot slot, long now, long? delay, Action callback, object? owner = null)
    {
        var key = (slot, owner);
        if (delay is null) { entries.Remove(key); return; }
        long at = now + Math.Clamp(delay.Value, 1, 86_400_000);
        if (entries.TryGetValue(key, out var previous) && previous.At == at && previous.Callback == callback) return;
        entries[key] = new(slot, owner, at, ++revision, callback);
    }
    public void Cancel(AndroidPresentationSlot slot, object? owner = null) => entries.Remove((slot, owner));
    public Entry[] Due(long now) => entries.Values.Where(e => e.At <= now).OrderBy(e => e.At).ThenBy(e => e.Slot).ToArray();
    public bool TryTake(Entry entry)
    {
        if (!entries.TryGetValue((entry.Slot, entry.Owner), out var current) || current.Revision != entry.Revision) return false;
        entries.Remove((entry.Slot, entry.Owner));
        return true;
    }
}

public static class AndroidPresentationTiming
{
    public static long? Earlier(long? a, long? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
    public static double Rate(double? rate) => rate is > 0 and <= 4 ? rate.Value : 1;
    private static long Delay(double ms) => (long)Math.Clamp(Math.Ceiling(ms), 1, 86_400_000);

    // A position snapshot stays valid only as long as the source clock permits.
    // No 250 ms watchdog: no boundary means no sentence timer.
    public static long? LyricsDelay(LyricsDocument? document, double? position, double songOffset,
        double globalOffset, double? rate, double? duration, bool playing, long? evidenceRemaining,
        long? blankRemaining = null, int? presentedIndex = null)
    {
        if (!playing) return null;
        long? result = position.HasValue ? evidenceRemaining : null;
        if (document is { IsSynced: true } && position is double time && double.IsFinite(time))
        {
            int current = document.FindIndex(time, songOffset, globalOffset);
            if (presentedIndex is int shown && shown != current) return 1;
            int next = current + 1;
            if (next < document.Groups.Count)
            {
                var boundary = document.Groups[next].TimeMs + document.FileOffsetMs + songOffset + globalOffset;
                if (double.IsFinite(boundary) && (duration is not > 0 || boundary <= duration))
                    result = Earlier(result, Delay((boundary - time) / Rate(rate)));
            }
        }
        if (document is { IsSynced: true } && position is null && presentedIndex is >= 0) return 1;
        if (blankRemaining is > 0) result = Earlier(result, blankRemaining);
        return result;
    }

    public static long? ProgressDelay(double? position, double? duration, double? rate, bool playing, long? evidenceRemaining)
    {
        if (!playing || position is not double time || !double.IsFinite(time)) return null;
        if (duration is > 0 && time >= duration) return evidenceRemaining;
        double next = (Math.Floor(time / 1000) + 1) * 1000;
        if (duration is > 0) next = Math.Min(next, duration.Value);
        return Earlier(Delay((next - time) / Rate(rate)), evidenceRemaining);
    }

    public static long WallClockDelay(DateTime now) => Math.Max(1, 60_000 - now.Second * 1000L - now.Millisecond);
    public static int ProgressValue(double? position, double? duration, int maximum) =>
        duration is > 0 && position is double ms && double.IsFinite(ms)
            ? (int)Math.Clamp(ms * maximum / duration.Value, 0, maximum) : 0;
}

/// <summary>The complete visible notification state, including command/button-affecting fields.</summary>
public sealed record AndroidNotificationPresentation(bool Night, string Title, string Status, string CompactLine,
    string ExpandedLine, bool Visible, bool Locked, bool Center, bool Translation, bool Playing,
    bool BatchRunning, bool AlbumRunning, int ProgressMax, int ProgressValue, bool Indeterminate)
{
    public bool TaskRunning => BatchRunning || AlbumRunning;

    // Progress text/counts may change in a burst. A task's start/stop, action,
    // track, controls or theme must not wait behind this rate limit.
    public bool ProgressOnlyChangeFrom(AndroidNotificationPresentation old) => TaskRunning && old.TaskRunning &&
        this with { Status = old.Status, CompactLine = old.CompactLine, ExpandedLine = old.ExpandedLine,
            ProgressMax = old.ProgressMax, ProgressValue = old.ProgressValue, Indeterminate = old.Indeterminate } == old;
}

public static class AndroidNotificationTiming
{
    public const long LineIntervalMs = 1000;
    public const long ProgressIntervalMs = 500;
    public static long? LineDelay(string shown, string current, bool immediate, long sinceMs) =>
        shown == current ? null : immediate || sinceMs >= LineIntervalMs ? 0 : Math.Max(1, LineIntervalMs - sinceMs);
    public static long? PublishDelay(AndroidNotificationPresentation? previous, AndroidNotificationPresentation next, long sinceMs) =>
        previous == next ? null :
        previous is not null && next.ProgressOnlyChangeFrom(previous) && sinceMs < ProgressIntervalMs
            ? Math.Max(1, ProgressIntervalMs - sinceMs) : 0;
}
