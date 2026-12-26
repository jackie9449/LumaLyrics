using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidDockMetricsTests
{
    [Fact]
    public void NarrowPhoneClearsGestureNavigationAndRoundedCorners()
    {
        var metrics = AndroidDockMetrics.Compute(360, 1, 0, 0, 24, 24, 28, 0, isLandscape: false);

        Assert.True(metrics.ShowDock);
        Assert.True(metrics.HorizontalMarginPx >= 18);
        Assert.True(metrics.BottomMarginPx >= 24 + 8);
        Assert.Equal(360, metrics.DockWidthPx + 2 * metrics.HorizontalMarginPx);
        Assert.Equal(58 + metrics.BottomMarginPx + 16, metrics.ScrollBottomPaddingPx);
        Assert.Equal(58 + metrics.BottomMarginPx + 24, metrics.ScrimHeightPx);
    }

    [Fact]
    public void StandardPhoneCentersDockAndRespectsAsymmetricSafeInsets()
    {
        var metrics = AndroidDockMetrics.Compute(412, 1, 24, 5, 24, 0, 36, 56, isLandscape: false);

        Assert.True(metrics.ShowDock);
        Assert.InRange(metrics.DockWidthPx, 200, 340);
        Assert.True(metrics.HorizontalMarginPx >= Math.Max(20, 24 + 16));
        Assert.Equal(412, metrics.DockWidthPx + 2 * metrics.HorizontalMarginPx);
        Assert.Equal(32, metrics.BottomMarginPx);
    }

    [Fact]
    public void ThreeButtonNavigationReservesRoomForTheMeasuredDockAndScrim()
    {
        var metrics = AndroidDockMetrics.Compute(412, 1, 0, 0, 48, 0, 0, 62, isLandscape: false);

        Assert.True(metrics.ShowDock);
        Assert.Equal(56, metrics.BottomMarginPx);
        Assert.Equal(62 + 56 + 16, metrics.ScrollBottomPaddingPx);
        Assert.Equal(62 + 56 + 24, metrics.ScrimHeightPx);
    }

    [Fact]
    public void WidePortraitWindowCapsTheDockInDp()
    {
        var metrics = AndroidDockMetrics.Compute(1680, 2, 0, 0, 0, 0, 0, 0, isLandscape: false);

        Assert.True(metrics.ShowDock);
        Assert.Equal(2 * 340, metrics.DockWidthPx);
        Assert.Equal((1680 - metrics.DockWidthPx) / 2, metrics.HorizontalMarginPx);
    }

    [Fact]
    public void KeyboardHidesDockAndScrimWhilePreservingScrollClearance()
    {
        var metrics = AndroidDockMetrics.Compute(412, 1, 0, 0, 24, 300, 36, 56, isLandscape: false);

        Assert.Equal(new DockLayoutMetrics(false, 0, 0, 0, 310, 0), metrics);
    }

    [Fact]
    public void LandscapeUsesTheLargerOfNavigationOrKeyboardInsets()
    {
        var navigation = AndroidDockMetrics.Compute(840, 1, 0, 0, 24, 0, 36, 0, isLandscape: true);
        var keyboard = AndroidDockMetrics.Compute(840, 1, 0, 0, 24, 180, 36, 0, isLandscape: true);

        Assert.Equal(new DockLayoutMetrics(false, 0, 0, 0, 34, 0), navigation);
        Assert.Equal(new DockLayoutMetrics(false, 0, 0, 0, 190, 0), keyboard);
    }
}
