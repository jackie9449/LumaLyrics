using LumaLyrics.Infrastructure;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class OverlayBlankHideTests : IDisposable
{
    readonly string tempRoot = Path.Combine(Path.GetTempPath(), "Luma-blank-hide-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(8, 8)]
    [InlineData(10, 10)]
    [InlineData(12, 12)]
    [InlineData(15, 15)]
    [InlineData(30, 30)]
    [InlineData(90, 60)]
    public void NormalizeSecondsMatchesExpectedBounds(int input, int expected)
        => Assert.Equal(expected, OverlayBlankHidePolicy.NormalizeSeconds(input));

    [Fact]
    public void DisabledThresholdNeverHides()
    {
        var tracker = new OverlayBlankHideTracker();
        var start = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(tracker.Update(true, true, "track-a", 0, start));
        Assert.False(tracker.Update(true, true, "track-a", 0, start.AddMinutes(5)));
    }

    [Fact]
    public void HidesAtThresholdAndRevealsImmediatelyOnVocal()
    {
        var tracker = new OverlayBlankHideTracker();
        var start = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(tracker.Update(true, true, "track-a", 10, start));
        Assert.False(tracker.Update(true, true, "track-a", 10, start.AddSeconds(9.9)));
        Assert.True(tracker.Update(true, true, "track-a", 10, start.AddSeconds(10.0)));
        Assert.False(tracker.Update(true, false, "track-a", 10, start.AddSeconds(10.1)));
        Assert.False(tracker.Update(true, true, "track-a", 10, start.AddSeconds(15.0)));
    }

    [Fact]
    public void InactivePlaybackOrTrackChangeResetsTimer()
    {
        var tracker = new OverlayBlankHideTracker();
        var start = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(tracker.Update(true, true, "track-a", 5, start));
        // Track switch restarts countdown.
        Assert.False(tracker.Update(true, true, "track-b", 5, start.AddSeconds(4.5)));
        Assert.False(tracker.Update(true, true, "track-b", 5, start.AddSeconds(9.0)));
        Assert.True(tracker.Update(true, true, "track-b", 5, start.AddSeconds(9.5)));
        // Pause / unsynced / unavailable timeline clears timer immediately.
        Assert.False(tracker.Update(false, true, "track-b", 5, start.AddSeconds(9.6)));
        Assert.False(tracker.Update(true, true, "track-b", 5, start.AddSeconds(14.0)));
        Assert.False(tracker.Update(true, true, "track-b", 5, start.AddSeconds(18.9)));
        Assert.True(tracker.Update(true, true, "track-b", 5, start.AddSeconds(19.0)));
        tracker.Reset();
        Assert.False(tracker.Update(true, true, "track-b", 5, start.AddSeconds(19.1)));
    }

    [Fact]
    public void SettingsStoreDefaultsLegacyProfileAndPersistsNormalizedValue()
    {
        Directory.CreateDirectory(tempRoot);
        File.WriteAllText(Path.Combine(tempRoot, "settings.json"), """{"OverlayVisible":true}""");
        var store = new SettingsStore(tempRoot);
        var loaded = store.Load();
        Assert.Equal(10, loaded.OverlayBlankHideSeconds);

        loaded.OverlayBlankHideSeconds = 15;
        store.Save(loaded);
        Assert.Equal(15, store.Load().OverlayBlankHideSeconds);

        loaded.OverlayBlankHideSeconds = 0;
        store.Save(loaded);
        Assert.Equal(0, store.Load().OverlayBlankHideSeconds);

        loaded.OverlayBlankHideSeconds = 120;
        store.Save(loaded);
        Assert.Equal(60, store.Load().OverlayBlankHideSeconds);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }
}
