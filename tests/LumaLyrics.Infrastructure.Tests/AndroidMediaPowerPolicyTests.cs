using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidMediaPowerPolicyTests
{
    [Theory]
    [InlineData(true, true, 30_000L)]
    [InlineData(true, false, 10_000L)]
    [InlineData(false, true, null)]
    [InlineData(false, false, null)]
    public void FullScanIntervalTracksDemandAndHealth(bool active, bool healthy, long? expected)
        => Assert.Equal(expected, AndroidMediaPowerPolicy.NextFullScan(active, healthy));

    [Theory]
    [InlineData(false, true, PlayState.Playing, false, null)]
    [InlineData(false, true, PlayState.Playing, true, null)]
    [InlineData(true, false, PlayState.Playing, false, null)]
    [InlineData(true, true, PlayState.Playing, false, 10_000L)]
    [InlineData(true, true, PlayState.Paused, false, 15_000L)]
    [InlineData(true, true, PlayState.Closed, false, 15_000L)]
    [InlineData(true, true, PlayState.Playing, true, 1_000L)]
    [InlineData(true, true, PlayState.Paused, true, 1_000L)]
    public void SelectedSamplingDoesNotEnumerateSessions(bool active, bool selected, PlayState state, bool recovering, long? expected)
        => Assert.Equal(expected, AndroidMediaPowerPolicy.NextSample(active, selected, state, recovering));

    [Fact]
    public void SelectionPreservesPreferredPlayingThenPreferredThenFirstPlaying()
    {
        (string, bool)[] entries = [("other", true), ("preferred", false), ("preferred", true)];
        Assert.Equal(2, AndroidMediaPowerPolicy.SelectSession(entries, "preferred"));
        entries[2] = ("preferred", false);
        Assert.Equal(1, AndroidMediaPowerPolicy.SelectSession(entries, "preferred"));
        Assert.Equal(0, AndroidMediaPowerPolicy.SelectSession(entries, "missing"));
        Assert.Equal(-1, AndroidMediaPowerPolicy.SelectSession([("other", false)], "preferred"));
        Assert.Equal(-1, AndroidMediaPowerPolicy.SelectSession([], "preferred"));
    }

    [Fact]
    public void AllScreenConsumerCombinationsAreExplicit()
    {
        for (int bits = 0; bits < 128; bits++)
        {
            bool screen = (bits & 1) != 0, running = (bits & 2) != 0, visible = (bits & 4) != 0,
                immersive = (bits & 8) != 0, instrumental = (bits & 16) != 0, track = (bits & 32) != 0,
                playing = (bits & 64) != 0;
            Assert.Equal(screen && running && visible && !immersive && !instrumental && track,
                AndroidMediaPowerPolicy.NeedsOverlayWindow(screen, running, visible, immersive, instrumental, track));
            Assert.Equal(screen && running && playing && !instrumental && track,
                AndroidMediaPowerPolicy.NeedsNotificationLyrics(screen, running, playing, instrumental, track));
        }
    }

    [Fact]
    public void PlaybackProgressAndExactRepeatsAreNotMissedCallbacks()
    {
        var now = DateTimeOffset.UtcNow;
        var before = Snapshot(now, 10_000);
        Assert.False(AndroidMediaPowerPolicy.MissedSemanticChange(before, before));
        Assert.False(AndroidMediaPowerPolicy.MissedSemanticChange(before, Snapshot(now.AddSeconds(10), 20_000)));
        Assert.False(AndroidMediaPowerPolicy.MissedSemanticChange(before, Snapshot(now.AddSeconds(10), 20_900)));
        Assert.False(AndroidMediaPowerPolicy.MissedSemanticChange(before, Snapshot(now.AddSeconds(100), 60_000)));
    }

    [Fact]
    public void SeekPauseAndTrackChangeTriggerBoundedRecovery()
    {
        var now = DateTimeOffset.UtcNow;
        var first = Snapshot(now, 10_000);
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, Snapshot(now.AddSeconds(10), 65_000)));
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, first with { Status = PlayState.Paused }));
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, first with { Rate = 2 }));
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, first with { Revision = 2 }));
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, first with { CanSeek = false }));
        Assert.True(AndroidMediaPowerPolicy.MissedSemanticChange(first, null));
        Assert.False(AndroidMediaPowerPolicy.MissedSemanticChange(null, null));
    }

    private static PlaybackSnapshot Snapshot(DateTimeOffset time, double position) =>
        new("mock", 1, 1, new Track("Test recording", "Test artist", "Test album", 180_000),
            PlayState.Playing, 1, position, time, time, 0, PositionQuality.Reliable, true, true, true, true, true);
}
