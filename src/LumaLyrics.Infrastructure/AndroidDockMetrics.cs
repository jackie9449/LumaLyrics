namespace LumaLyrics.Infrastructure;

public sealed record DockLayoutMetrics(
    bool ShowDock,
    int DockWidthPx,
    int HorizontalMarginPx,
    int BottomMarginPx,
    int ScrollBottomPaddingPx,
    int ScrimHeightPx);

public static class AndroidDockMetrics
{
    public static DockLayoutMetrics Compute(int screenWidthPx, float density, int safeLeftPx, int safeRightPx,
        int navBottomPx, int imeBottomPx, int bottomCornerRadiusPx, int dockHeightPx, bool isLandscape)
    {
        int Dp(float dp) => (int)Math.Round(dp * Math.Max(.5f, density));

        bool keyboardOpen = imeBottomPx > navBottomPx;
        if (isLandscape)
            return new(false, 0, 0, 0, Math.Max(navBottomPx, imeBottomPx) + Dp(10), 0);
        if (keyboardOpen)
            return new(false, 0, 0, 0, imeBottomPx + Dp(10), 0);

        int cornerSafe = bottomCornerRadiusPx > 0
            ? Math.Max(Dp(20), (int)Math.Round(bottomCornerRadiusPx * .55f))
            : Dp(20);
        int minSide = Math.Max(Math.Max(safeLeftPx, safeRightPx) + Dp(16), cornerSafe);
        int available = Math.Max(Dp(200), screenWidthPx - minSide * 2);
        int dockWidth = Math.Min(available, Dp(340));
        int horizontalMargin = Math.Max(minSide, (screenWidthPx - dockWidth) / 2);
        int bottomMargin = Math.Max(navBottomPx, Dp(10)) + Dp(8);
        int dockHeight = dockHeightPx > 0 ? dockHeightPx : Dp(58);
        return new(true, dockWidth, horizontalMargin, bottomMargin, dockHeight + bottomMargin + Dp(16),
            dockHeight + bottomMargin + Dp(24));
    }
}
