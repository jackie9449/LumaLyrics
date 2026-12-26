using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using LumaLyrics.Android;
using global::Android.OS;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidPresentationTimingTests
{
    private static LyricsDocument Document(params double[] times) =>
        new("", times.Select((t, i) => new TimedLineGroup(t, [$"line {i}"])).ToArray(), 0, []);

    [Theory]
    [InlineData(0, 0, 0, 1, 3000L)]
    [InlineData(1000, 0, 0, 1, 2000L)]
    [InlineData(2999, 0, 0, 1, 1L)]
    [InlineData(3000, 0, 0, 1, 3000L)]
    [InlineData(1000, 500, 0, 2, 1250L)]
    [InlineData(1000, 0, -500, 0.5, 3000L)]
    [InlineData(1000, 0, 0, 0, 2000L)]
    public void ActualSentenceBoundaryIncludesOffsetsAndPlaybackSpeed(double position, double song, double global,
        double rate, long expected)
        => Assert.Equal(expected, AndroidPresentationTiming.LyricsDelay(Document(3000, 6000), position,
            song, global, rate, 9000, true, 90_000));

    [Fact]
    public void FileOffsetAndShortIntervalsNeverAdvanceBeforeTimestamp()
    {
        var doc = Document(1000, 1010, 1030) with { FileOffsetMs = 50 };
        Assert.Equal(1, AndroidPresentationTiming.LyricsDelay(doc, 1049.6, 0, 0, 1, 5000, true, 9000));
        Assert.Equal(5, AndroidPresentationTiming.LyricsDelay(doc, 1050, 0, 0, 2, 5000, true, 9000));
        Assert.Equal(1, AndroidPresentationTiming.LyricsDelay(doc, 1075, 0, 0, 1, 5000, true, 9000, presentedIndex: 0));
        Assert.Equal(1, AndroidPresentationTiming.LyricsDelay(doc, null, 0, 0, 1, 5000, true, null, presentedIndex: 1));
    }

    [Fact]
    public void BlankHideAndEvidenceExpirationAreIndependentDeadlines()
    {
        var doc = Document(20_000, 40_000);
        Assert.Equal(3000, AndroidPresentationTiming.LyricsDelay(doc, 1000, 0, 0, 1, 60_000, true, 80_000, 3000));
        Assert.Equal(2000, AndroidPresentationTiming.LyricsDelay(doc, 41_000, 0, 0, 1, 60_000, true, 2000));
        Assert.Equal(1000, AndroidPresentationTiming.LyricsDelay(null, null, 0, 0, 1, 60_000, true, null, 1000));
        Assert.Null(AndroidPresentationTiming.LyricsDelay(null, null, 0, 0, 1, 60_000, true, null));
        Assert.Null(AndroidPresentationTiming.LyricsDelay(doc, 1000, 0, 0, 1, 60_000, false, 80_000, 3000));
        Assert.Null(AndroidPresentationTiming.LyricsDelay(doc, null, 0, 0, 1, 60_000, true, null));
        Assert.Equal(5000, AndroidPresentationTiming.LyricsDelay(doc, 20_000, 0, 0, 1, 25_000, true, 5000));
    }

    [Fact]
    public void StableStaticOrFinalSentenceDoesNotSetArbitraryPoll()
    {
        Assert.Null(AndroidPresentationTiming.LyricsDelay(null, 10_000, 0, 0, 1, 180_000, true, null));
        Assert.Null(AndroidPresentationTiming.LyricsDelay(Document(1000), 10_000, 0, 0, 1, 180_000, true, null));
        Assert.Null(AndroidPresentationTiming.LyricsDelay(Document(2000), 1000, 0, 0, 1, 1000, true, null));
    }

    [Fact]
    public void ProgressAndWallClockUseDisplayedSecondOrMinute()
    {
        Assert.Equal(750, AndroidPresentationTiming.ProgressDelay(1250, 10_000, 1, true, 45_000));
        Assert.Equal(375, AndroidPresentationTiming.ProgressDelay(1250, 10_000, 2, true, 45_000));
        Assert.Equal(1500, AndroidPresentationTiming.ProgressDelay(1250, 10_000, 0.5, true, 45_000));
        Assert.Equal(100, AndroidPresentationTiming.ProgressDelay(1250, 10_000, 1, true, 100));
        Assert.Equal(250, AndroidPresentationTiming.ProgressDelay(1250, 1500, 1, true, null));
        Assert.Null(AndroidPresentationTiming.ProgressDelay(1500, 1500, 1, true, null));
        Assert.Null(AndroidPresentationTiming.ProgressDelay(null, 10_000, 1, true, null));
        Assert.Null(AndroidPresentationTiming.ProgressDelay(1250, 10_000, 1, false, 45_000));
        Assert.Equal(500, AndroidPresentationTiming.WallClockDelay(new DateTime(2026, 12, 25, 12, 0, 59, 500)));
        Assert.Equal(60_000, AndroidPresentationTiming.WallClockDelay(new DateTime(2026, 12, 25, 12, 0, 0)));
        Assert.Equal(250, AndroidPresentationTiming.ProgressValue(2500, 10_000, 1000));
        Assert.Equal(1000, AndroidPresentationTiming.ProgressValue(15000, 10_000, 1000));
    }

    [Fact]
    public void NotificationLineGateKeepsExistingOneSecondThrottleButCatchesDelayedLine()
    {
        Assert.Null(AndroidNotificationTiming.LineDelay("same", "same", false, 100));
        Assert.Equal(750, AndroidNotificationTiming.LineDelay("old", "new", false, 250));
        Assert.Equal(0, AndroidNotificationTiming.LineDelay("old", "new", false, 1000));
        Assert.Equal(0, AndroidNotificationTiming.LineDelay("old", "new", true, 0));
    }

    [Fact]
    public void NotificationAllRenderedFieldsAffectDedupAndImportantChangesBypassProgressThrottle()
    {
        var baseline = new AndroidNotificationPresentation(false, "Title", "Status", "line", "detail",
            true, true, true, true, true, false, false, 0, 0, false);
        Assert.Null(AndroidNotificationTiming.PublishDelay(baseline, baseline with { }, 10000));
        foreach (var changed in new[] {
            baseline with { Night = true }, baseline with { Title = "new" }, baseline with { Status = "new" },
            baseline with { CompactLine = "new" }, baseline with { ExpandedLine = "new" },
            baseline with { Visible = false }, baseline with { Locked = false }, baseline with { Center = false },
            baseline with { Translation = false }, baseline with { Playing = false },
            baseline with { BatchRunning = true }, baseline with { AlbumRunning = true } })
            Assert.Equal(0, AndroidNotificationTiming.PublishDelay(baseline, changed, 0));
        var running = baseline with { BatchRunning = true, ProgressMax = 100, ProgressValue = 0 };
        var moved = running with { ProgressValue = 1, ExpandedLine = "1/100", Status = "progress 1", CompactLine = "progress 1" };
        Assert.Equal(400, AndroidNotificationTiming.PublishDelay(running, moved, 100));
        Assert.Equal(0, AndroidNotificationTiming.PublishDelay(running, moved, 500));
        Assert.Equal(0, AndroidNotificationTiming.PublishDelay(running, moved with { AlbumRunning = true }, 100));
        Assert.Equal(0, AndroidNotificationTiming.PublishDelay(running, moved with { BatchRunning = false }, 100));
        Assert.Equal(0, AndroidNotificationTiming.PublishDelay(running, moved with { Playing = false }, 100));
        Assert.Equal(0, AndroidNotificationTiming.PublishDelay(null, running, 0));
    }

    [Fact]
    public void DeadlineQueueDoesNotExecuteReplacedOrCancelledEntries()
    {
        var queue = new AndroidPresentationDeadlines();
        int seen = 0;
        queue.Set(AndroidPresentationSlot.Overlay, 100, 10, () => seen++);
        queue.Set(AndroidPresentationSlot.NotificationLyrics, 100, 10, () => seen += 10);
        var due = queue.Due(110);
        Assert.Equal(2, due.Length);
        queue.Cancel(AndroidPresentationSlot.NotificationLyrics);
        queue.Set(AndroidPresentationSlot.Overlay, 110, 20, () => seen += 100);
        Assert.All(due, entry => Assert.False(queue.TryTake(entry)));
        Assert.Equal(130, queue.NextAt);
        Assert.Empty(queue.Due(129));
        var replacement = Assert.Single(queue.Due(130));
        Assert.True(queue.TryTake(replacement));
        replacement.Callback();
        Assert.Equal(100, seen);
        Assert.Null(queue.NextAt);
    }

    [Fact]
    public void ProductionDispatcherCoalescesConcurrentConsumersAndCancelsStaleWake()
    {
        Handler.Reset();
        var scheduler = new AndroidPresentationDispatcher(new Handler(Looper.MainLooper));
        var seen = new List<string>();
        scheduler.Set(AndroidPresentationSlot.Overlay, 3000, () => seen.Add("old lyric"));
        Action notification = () => seen.Add("notification");
        scheduler.Set(AndroidPresentationSlot.NotificationLyrics, 3000, notification);
        Assert.Equal(1, Handler.Pending);
        scheduler.Set(AndroidPresentationSlot.Overlay, 2000, () => seen.Add("seek"));
        Handler.Advance(1999);
        Assert.Empty(seen);
        Handler.Advance(1);
        Assert.Equal(new[] { "seek" }, seen);
        scheduler.Cancel(AndroidPresentationSlot.NotificationLyrics, notification.Target);
        Handler.Advance(1000);
        Assert.Equal(new[] { "seek" }, seen);
        Assert.Equal(0, Handler.Pending);
        Assert.Equal(1, scheduler.Wakes);
    }

    [Fact]
    public void StaleActivityCancellationCannotRemoveNewActivityDeadline()
    {
        var queue = new AndroidPresentationDeadlines();
        object oldActivity = new(), newActivity = new();
        int fired = 0;
        queue.Set(AndroidPresentationSlot.ActivityProgress, 0, 10, () => fired++, oldActivity);
        queue.Set(AndroidPresentationSlot.ActivityProgress, 0, 10, () => fired += 10, newActivity);
        queue.Cancel(AndroidPresentationSlot.ActivityProgress, oldActivity);
        var pending = Assert.Single(queue.Due(10));
        Assert.Same(newActivity, pending.Owner);
        Assert.True(queue.TryTake(pending));
        pending.Callback();
        Assert.Equal(10, fired);
    }
    [Fact]
    public void SimulatedHourOfThreeSecondLinesUses1200SharedWakesNot14400Polls()
    {
        Handler.Reset();
        long start = Handler.Now;
        var scheduler = new AndroidPresentationDispatcher(new Handler(Looper.MainLooper));
        var doc = Document(Enumerable.Range(1, 1200).Select(i => i * 3000d).ToArray());
        int overlay = 0, notification = 0;
        void Post(AndroidPresentationSlot slot, Action callback)
        {
            long? next = AndroidPresentationTiming.LyricsDelay(doc, Handler.Now - start, 0, 0, 1, 3_600_000, true, null);
            scheduler.Set(slot, next, callback);
        }
        void Overlay() { overlay++; Post(AndroidPresentationSlot.Overlay, Overlay); }
        void Notification() { notification++; Post(AndroidPresentationSlot.NotificationLyrics, Notification); }
        Post(AndroidPresentationSlot.Overlay, Overlay);
        Post(AndroidPresentationSlot.NotificationLyrics, Notification);
        Handler.Advance(3_600_000);
        Assert.Equal(1200, overlay);
        Assert.Equal(1200, notification);
        Assert.Equal(1200, scheduler.Wakes);
        Assert.Equal(2400, scheduler.Callbacks);
        Assert.Equal(0, Handler.Pending);
    }
}
