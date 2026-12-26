using global::Android.App;
using global::Android.Content;
using global::Android.Media;
using global::Android.Media.Session;
using global::Android.OS;
using LumaLyrics.Android;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidMediaSessionAdapterTests
{
    [Fact]
    public void IdleDoesNotPollAndActualEventsStillKeepStateFresh()
    {
        using var f = new Fixture();
        f.Start();
        int full = f.Manager.FullScans, meta = f.Primary.MetadataReads;
        Assert.Equal(0, Handler.Pending);
        Handler.Advance(120_000);
        Assert.Equal(full, f.Manager.FullScans);
        f.Primary.SetState(new(PlaybackStateCode.Playing, 12_000));
        Handler.Advance(0);
        Assert.Equal(12_000d, f.Source.Latest?.PositionMs);
        Assert.Equal(full, f.Manager.FullScans);
        Assert.Equal(meta, f.Primary.MetadataReads);
        Assert.Equal(0, Handler.Pending);
        f.Primary.SetMetadata(new("Second"));
        Handler.Advance(0);
        Assert.Equal("Second", f.Source.Latest?.Track.Title);
        Assert.Equal(0, Handler.Pending);
    }

    [Fact]
    public void HealthyPlaybackRunsOneFullProbeEveryThirtySecondsAndNoChurn()
    {
        using var f = new Fixture();
        f.Start();
        f.Source.SetActiveMode(true);
        Handler.Advance(0);
        int initial = f.Manager.FullScans;
        for (int i = 1; i <= 60; i++)
        {
            Handler.Advance(1000);
            f.Primary.SetState(new(PlaybackStateCode.Playing, i * 1000));
            Handler.Advance(0);
        }
        Assert.Equal(initial + 2, f.Manager.FullScans);
        Assert.Equal(60_000d, f.Source.Latest?.PositionMs);
        Assert.True(f.Primary.MetadataReads <= 10);
        Assert.Equal(1, Handler.Pending);
        f.Source.SetActiveMode(false);
        Assert.Equal(0, Handler.Pending);
        Handler.Advance(90_000);
        Assert.Equal(initial + 2, f.Manager.FullScans);
    }

    [Fact]
    public void MetadataAndStateBurstCoalesceNoFullRefreshAndStateOnlyDoesNotReadMetadata()
    {
        using var f = new Fixture();
        f.Start();
        int full = f.Manager.FullScans, initial = f.Primary.MetadataReads;
        f.Primary.SetMetadata(new("Next song"));
        f.Primary.SetState(new(PlaybackStateCode.Playing, 500, speed: 1.5f));
        f.Primary.SetState(new(PlaybackStateCode.Playing, 800, speed: 1.5f));
        Assert.Equal(1, Handler.Pending);
        Handler.Advance(0);
        Assert.Equal(initial + 1, f.Primary.MetadataReads);
        Assert.Equal("Next song", f.Source.Latest?.Track.Title);
        Assert.Equal(800d, f.Source.Latest?.PositionMs);
        Assert.Equal(1.5, f.Source.Latest?.Rate);
        f.Primary.SetState(new(PlaybackStateCode.Paused, 1600));
        Handler.Advance(0);
        Assert.Equal(PlayState.Paused, f.Source.Latest?.Status);
        Assert.Equal(initial + 1, f.Primary.MetadataReads);
        Assert.Equal(full, f.Manager.FullScans);
    }

    [Fact]
    public void NonselectedPlayerStartAndTokenReplacementUseCallbacksAndIgnoreStaleState()
    {
        using var f = new Fixture("preferred-not-present");
        f.Primary.SetState(new(PlaybackStateCode.Paused), false);
        var alternate = new MediaController("new-player", "alternate", new("Alternate"), new(PlaybackStateCode.Paused));
        f.Manager.SetSessions([f.Primary, alternate], false);
        f.Start();
        Assert.Null(f.Source.Latest);
        Assert.Equal(1, alternate.RegisteredCallbacks);
        int full = f.Manager.FullScans;
        alternate.SetState(new(PlaybackStateCode.Playing, 2500));
        Handler.Advance(0);
        Assert.Equal("Alternate", f.Source.Latest?.Track.Title);
        Assert.Equal(full, f.Manager.FullScans);
        var stale = alternate.LastCallback!;
        var replacement = new MediaController("new-player", "replacement", new("Replacement"), new(PlaybackStateCode.Playing, 200));
        f.Manager.SetSessions([replacement]);
        Handler.Advance(0);
        Assert.Equal("Replacement", f.Source.Latest?.Track.Title);
        Assert.Equal(0, alternate.RegisteredCallbacks);
        stale.OnPlaybackStateChanged(new(PlaybackStateCode.Playing, 999_999));
        stale.OnMetadataChanged(new("Stale"));
        stale.OnSessionDestroyed();
        Handler.Advance(0);
        Assert.Equal("Replacement", f.Source.Latest?.Track.Title);
        Assert.Equal(200d, f.Source.Latest?.PositionMs);
        Assert.Equal(full + 1, f.Manager.FullScans);
    }

    [Fact]
    public void SilentPlayerChangesAreRecoveredByTargetedProbeAndFastFallback()
    {
        using var f = new Fixture();
        f.Start();
        f.Source.SetActiveMode(true);
        Handler.Advance(0);
        int full = f.Manager.FullScans;
        f.Primary.SetMetadata(new("Silent next song"), signal: false);
        f.Primary.SetState(new(PlaybackStateCode.Playing, 40_000), signal: false);
        Handler.Advance(AndroidMediaPowerPolicy.PlayingSampleMs);
        Assert.Equal("Silent next song", f.Source.Latest?.Track.Title);
        Assert.Equal(full, f.Manager.FullScans);
        f.Primary.SetState(new(PlaybackStateCode.Paused, 45_000), signal: false);
        Handler.Advance(AndroidMediaPowerPolicy.RecoverySampleMs);
        Assert.Equal(PlayState.Paused, f.Source.Latest?.Status);
        Assert.Equal(45_000d, f.Source.Latest?.PositionMs);
        Assert.Contains("WatchdogMisses=2", f.Source.PerformanceSummary);
    }

    [Fact]
    public void WakeForcesFreshSnapshotWithoutInventingTimelineEvidence()
    {
        using var f = new Fixture();
        f.Start();
        var before = f.Source.Latest!;
        int events = 0;
        f.Source.Changed += _ => events++;
        f.Source.SetActiveMode(true);
        f.Source.Refresh(requestRebindIfNeeded: false, forcePublish: true);
        Handler.Advance(0);
        Assert.Equal(1, events);
        Assert.Equal(before.PositionMs, f.Source.Latest?.PositionMs);
        Assert.Equal(before.TimelineUtc, f.Source.Latest?.TimelineUtc);
        Assert.Equal(before.Generation, f.Source.Latest?.Generation);
        Assert.Equal(before.Revision, f.Source.Latest?.Revision);
        Assert.Equal(1, Handler.Pending);
    }

    [Fact]
    public void PermissionRevocationAndReconnectDoNotLeaveStaleCallbacksOrTimers()
    {
        using var f = new Fixture();
        f.Start();
        f.Notifications.Granted = false;
        LyricsNotificationListenerService.SetConnected(false);
        Handler.Advance(0);
        Assert.Null(f.Source.Latest);
        Assert.False(f.Manager.Registered);
        Assert.Equal(0, f.Primary.RegisteredCallbacks);
        Assert.Equal(0, Handler.Pending);
        f.Notifications.Granted = true;
        LyricsNotificationListenerService.SetConnected(true);
        Handler.Advance(0);
        Assert.NotNull(f.Source.Latest);
        Assert.True(f.Manager.Registered);
        Assert.Equal(1, f.Primary.RegisteredCallbacks);
    }

    [Fact]
    public async Task ExplicitControlsRevalidateSessionAndKeepActions()
    {
        using var f = new Fixture();
        f.Start();
        await f.Source.ControlAsync("seek", 20_000);
        Assert.Equal("seek", f.Primary.Controls.LastAction);
        Assert.Equal(20_000L, f.Primary.Controls.LastSeek);
        await f.Source.ControlAsync("pause");
        Assert.Equal("pause", f.Primary.Controls.LastAction);
    }

    [Fact]
    public void QueuedListSignalsUseCurrentTokensAndCoalesce()
    {
        using var f = new Fixture();
        f.Start();
        int full = f.Manager.FullScans;
        var outdated = new MediaController("preferred", "outdated", new("Outdated"), new(PlaybackStateCode.Playing));
        var newest = new MediaController("preferred", "newest", new("Newest"), new(PlaybackStateCode.Playing));
        f.Manager.SetSessions([outdated]);
        f.Manager.SetSessions([newest]);
        Assert.Equal(1, Handler.Pending);
        Handler.Advance(0);
        Assert.Equal(full + 1, f.Manager.FullScans);
        Assert.Equal("Newest", f.Source.Latest?.Track.Title);
        Assert.Equal(0, outdated.RegisteredCallbacks);
        Assert.Equal(0, f.Primary.RegisteredCallbacks);
        Assert.Equal(1, newest.RegisteredCallbacks);
    }

    [Fact]
    public void OneHourOfHealthyCallbacksOnlyPerformsOneHundredTwentyFullScans()
    {
        using var f = new Fixture();
        f.Start();
        f.Source.SetActiveMode(true);
        Handler.Advance(0);
        int initial = f.Manager.FullScans;
        for (int i = 1; i <= 3600; i++)
        {
            Handler.Advance(1000);
            f.Primary.SetState(new(PlaybackStateCode.Playing, Math.Min(180_000, i * 1000)));
            Handler.Advance(0);
        }
        Assert.Equal(120, f.Manager.FullScans - initial);
        Assert.True(f.Primary.MetadataReads <= 363);
        Assert.Equal(1, Handler.Pending);
        f.Source.SetActiveMode(false);
        Assert.Equal(0, Handler.Pending);
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "luma-power-test-" + Guid.NewGuid().ToString("N"));
        internal readonly MediaSessionManager Manager = new();
        internal readonly NotificationManager Notifications = new();
        internal readonly MediaController Primary;
        internal readonly AndroidMediaSessionSource Source;
        internal Fixture(string preferred = "preferred")
        {
            Handler.Reset();
            LyricsNotificationListenerService.SetConnected(true);
            Primary = new("preferred", "first", new("First"), new(PlaybackStateCode.Playing));
            Manager.SetSessions([Primary], false);
            Source = new(new Context(Manager, Notifications), new AppLog(root), () => preferred);
        }
        internal void Start() => Source.StartAsync().GetAwaiter().GetResult();
        public void Dispose()
        {
            Source.DisposeAsync().GetAwaiter().GetResult();
            Handler.Reset();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
