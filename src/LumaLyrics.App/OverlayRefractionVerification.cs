using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyOverlayRefractionAsync(string directory, Dictionary<string, object?> checks)
    {
        checks["refraction.shaderCompiled"] = LiquidRefractionEngine.IsShaderAvailable;
        checks["refraction.shaderCompileError"] = LiquidRefractionEngine.ShaderCompileError;

        var liquid = OverlayThemes.All.First(t => t.Appearance.Material == "liquid").Appearance with
        {
            Animations = false,
            Width = 620,
            CornerRatio = 0.85,
            GlassIntensity = 0.85,
            Opacity = 0.16,
            LiquidRefraction = true
        };

        // 1. Deterministic real-GPU offscreen optical checks using the exact runtime shaders.
        using (var engine = new LiquidRefractionEngine())
        {
            const int margin = 32;
            const int outW = 480, outH = 160;
            const int srcW = outW + margin * 2, srcH = outH + margin * 2;
            const float radius = 68f;

            // High-contrast checkerboard with vertical split stripe for refraction, dispersion, and blur assertions.
            var checker = BuildCheckerScene(srcW, srcH);
            var outChecker = engine.RenderOffscreenBgra(
                checker, srcW, srcH, outW, outH, margin, margin, radius, 0.2f, 0.15f, liquid, out var checkerLum);

            int cornerAlpha = outChecker[3] + outChecker[(outW - 1) * 4 + 3]
                + outChecker[(outH - 1) * outW * 4 + 3]
                + outChecker[((outH - 1) * outW + outW - 1) * 4 + 3];
            checks["refraction.gpu.clearRoundedCorners"] = cornerAlpha == 0;

            double edgeDiff = 0;
            int edgeCount = 0, maxRbDispersion = 0;
            for (int y = 2; y < 14; y++)
            for (int x = 80; x < outW - 80; x++)
            {
                int oi = (y * outW + x) * 4;
                int si = ((y + margin) * srcW + (x + margin)) * 4;
                if (outChecker[oi + 3] < 240) continue;
                edgeDiff += Math.Abs(outChecker[oi + 2] - checker[si + 2])
                          + Math.Abs(outChecker[oi + 1] - checker[si + 1])
                          + Math.Abs(outChecker[oi] - checker[si]);
                edgeCount++;
                int rb = Math.Abs(outChecker[oi + 2] - outChecker[oi]);
                if (rb > maxRbDispersion) maxRbDispersion = rb;
            }
            edgeDiff /= Math.Max(1, edgeCount * 3);
            double srcCenterVar = PatchVariance(checker, srcW, margin + outW / 3, margin + outH / 3, outW / 3, outH / 3);
            double outCenterVar = PatchVariance(outChecker, outW, outW / 3, outH / 3, outW / 3, outH / 3);

            checks["refraction.gpu.edgeDiff"] = Math.Round(edgeDiff, 2);
            checks["refraction.gpu.maxRbDispersion"] = maxRbDispersion;
            checks["refraction.gpu.centerVarianceRatio"] = Math.Round(outCenterVar / Math.Max(1, srcCenterVar), 4);
            checks["refraction.gpu.edgeRefractsAndDisperses"] = edgeDiff > 6 && maxRbDispersion > 8;
            checks["refraction.gpu.centerSoftened"] = outCenterVar < srcCenterVar * 0.75;

            SaveBgraPng(outChecker, outW, outH, Path.Combine(directory, "refraction-checker.png"));
            SaveSideBySideComparison(checker, srcW, srcH, margin, margin, outChecker, outW, outH,
                Path.Combine(directory, "refraction-comparison.png"));

            // Left-bright / right-dark gradient scene for region luminance adaptation and Fresnel rim checks.
            var gradient = BuildGradientScene(srcW, srcH);
            var outGradient = engine.RenderOffscreenBgra(
                gradient, srcW, srcH, outW, outH, margin, margin, radius, 0.2f, 0.15f, liquid, out var gradLum);
            checks["refraction.gpu.gradientLeftLum"] = Math.Round(gradLum.LeftLuminance, 3);
            checks["refraction.gpu.gradientRightLum"] = Math.Round(gradLum.RightLuminance, 3);
            checks["refraction.gpu.gradientSpread"] = Math.Round(gradLum.Spread, 3);
            checks["refraction.gpu.regionLuminanceAccurate"] =
                gradLum.LeftLuminance > gradLum.RightLuminance + 0.5 && gradLum.Spread > 0.5;

            // Check top-left specular rim highlight is brighter than adjacent interior.
            double rimL = AvgLuminance(outGradient, outW, 120, 1, 200, 1);
            double innerL = AvgLuminance(outGradient, outW, 120, 20, 200, 20);
            checks["refraction.gpu.fresnelRimBrighter"] = rimL > innerL + 4;
            checks["refraction.gpu.rimLum"] = Math.Round(rimL, 1);
            checks["refraction.gpu.innerLum"] = Math.Round(innerL, 1);
            SaveBgraPng(outGradient, outW, outH, Path.Combine(directory, "refraction-gradient.png"));
            _ = checkerLum;
        }

        // 2. Live DesktopGlassHost integration: WDA_EXCLUDEFROMCAPTURE, DXGI capture/render, and automatic fallbacks.
        var lyrics = new PlayerViewModel { Current = "把此刻，轻轻唱成一束光。", Next = "Real-time GPU liquid refraction" };
        var fixture = new AppSettings { ReduceMotion = true };
        var floating = new OverlayWindow(this, lyrics, fixture) { ResizeMode = ResizeMode.NoResize };
        try
        {
            floating.Show();
            floating.PreviewAppearance(liquid);
            NativeWindow.Place(floating, null, null);
            floating.HideHoverControls();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);

            bool hasAffinity = D3D11Native.GetWindowDisplayAffinity(NativeWindow.Handle(floating), out uint fgAffinity)
                && fgAffinity == D3D11Native.WDA_EXCLUDEFROMCAPTURE;
            checks["refraction.live.active"] = floating.UsingLiquidRefraction;
            checks["refraction.live.error"] = floating.RefractionError;
            checks["refraction.live.affinityExcluded"] = floating.DisplayAffinityApplied && hasAffinity;
            checks["refraction.live.renderedFrames"] = floating.RefractionRenderedFrames;
            checks["refraction.live.capturedFrames"] = floating.RefractionCapturedFrames;
            checks["refraction.live.status"] = floating.MaterialStatus;
            checks["refraction.live.activeOrSafeFallback"] =
                floating.UsingLiquidRefraction
                    ? (floating.DisplayAffinityApplied && hasAffinity && floating.RefractionError == null
                        && floating.MaterialStatus == "真·液态光学折射 · 文字保持清晰")
                    : (floating.GlassUsingEffectPipeline && !floating.DisplayAffinityApplied);

            // Simulate DRM black frame -> immediate fallback to Route 1 and restore WDA_NONE.
            floating.SimulateRefractionFallback(LiquidRefractionFallbackReason.DrmBlackFrame);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            D3D11Native.GetWindowDisplayAffinity(NativeWindow.Handle(floating), out uint afterDrmAffinity);
            checks["refraction.fallback.drm"] =
                !floating.UsingLiquidRefraction
                && floating.RefractionFallbackReason == LiquidRefractionFallbackReason.DrmBlackFrame
                && !floating.DisplayAffinityApplied
                && afterDrmAffinity == D3D11Native.WDA_NONE
                && floating.GlassUsingEffectPipeline
                && floating.MaterialStatus == "受保护画面已回退至系统玻璃 · 文字保持清晰";

            // Simulate capture unavailable -> safe fallback without crashing.
            floating.SimulateRefractionFallback(LiquidRefractionFallbackReason.CaptureUnavailable);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            checks["refraction.fallback.capture"] =
                !floating.UsingLiquidRefraction
                && floating.RefractionFallbackReason == LiquidRefractionFallbackReason.CaptureUnavailable
                && floating.GlassUsingEffectPipeline
                && floating.MaterialStatus == "折射不可用，已回退至系统玻璃 · 文字保持清晰";

            // Turning opt-in off restores normal Route 1 cleanly.
            floating.PreviewAppearance(liquid with { LiquidRefraction = false });
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            checks["refraction.fallback.disabled"] =
                !floating.UsingLiquidRefraction
                && floating.RefractionFallbackReason == LiquidRefractionFallbackReason.Disabled
                && !floating.DisplayAffinityApplied
                && floating.GlassUsingEffectPipeline
                && floating.MaterialStatus == "实时圆角背景柔化 · 文字保持清晰";

            // Frost and transparent never enter Route 2.
            var frost = OverlayThemes.All.First(t => t.Appearance.Material == "frost").Appearance with { LiquidRefraction = true, Animations = false };
            floating.PreviewAppearance(frost);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            checks["refraction.fallback.frostStaysRoute1"] = !floating.UsingLiquidRefraction && floating.GlassHostVisible;

            floating.PreviewAppearance(liquid with { Transparent = true });
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            checks["refraction.fallback.transparentStaysRoute1"] = !floating.UsingLiquidRefraction && !floating.GlassHostVisible;
        }
        finally
        {
            floating.Close();
        }
    }

    static byte[] BuildCheckerScene(int width, int height)
    {
        var data = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool cell = ((x / 16) + (y / 16)) % 2 == 0;
            bool stripe = (x % 32) < 2;
            byte b, g, r;
            if (stripe) { r = 250; g = 250; b = 250; }
            else if (cell) { r = 24; g = 42; b = 96; }
            else { r = 235; g = 112; b = 78; }
            int i = (y * width + x) * 4;
            data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255;
        }
        return data;
    }

    static byte[] BuildGradientScene(int width, int height)
    {
        var data = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double t = (double)x / Math.Max(1, width - 1);
            byte v = (byte)Math.Clamp(Math.Round((1 - t) * 245 + t * 15), 0, 255);
            int i = (y * width + x) * 4;
            data[i] = v; data[i + 1] = v; data[i + 2] = v; data[i + 3] = 255;
        }
        return data;
    }

    static double PatchVariance(byte[] bgra, int stridePx, int startX, int startY, int w, int h)
    {
        double sum = 0, sq = 0;
        int n = 0;
        for (int y = startY; y < startY + h; y += 2)
        for (int x = startX; x < startX + w; x += 2)
        {
            int i = (y * stridePx + x) * 4;
            double l = 0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i];
            sum += l; sq += l * l; n++;
        }
        double mean = sum / Math.Max(1, n);
        return Math.Max(0, sq / Math.Max(1, n) - mean * mean);
    }

    static double AvgLuminance(byte[] bgra, int width, int startX, int startY, int endX, int endY)
    {
        double sum = 0;
        int n = 0;
        for (int y = startY; y <= endY; y++)
        for (int x = startX; x <= endX; x++)
        {
            int i = (y * width + x) * 4;
            sum += 0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i];
            n++;
        }
        return sum / Math.Max(1, n);
    }

    static void SaveBgraPng(byte[] bgra, int width, int height, string path)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var bits = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(bgra, y * width * 4, bits.Scan0 + y * bits.Stride, width * 4);
        }
        finally { bmp.UnlockBits(bits); }
        bmp.Save(path, ImageFormat.Png);
    }

    static void SaveSideBySideComparison(byte[] src, int srcW, int srcH, int offX, int offY,
        byte[] dst, int outW, int outH, string path)
    {
        int gap = 16;
        int totalW = outW * 2 + gap;
        var canvas = new byte[totalW * outH * 4];
        for (int i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = 24; canvas[i + 1] = 26; canvas[i + 2] = 32; canvas[i + 3] = 255;
        }
        for (int y = 0; y < outH; y++)
        {
            for (int x = 0; x < outW; x++)
            {
                int si = ((y + offY) * srcW + (x + offX)) * 4;
                int li = (y * totalW + x) * 4;
                canvas[li] = src[si]; canvas[li + 1] = src[si + 1]; canvas[li + 2] = src[si + 2]; canvas[li + 3] = 255;

                int di = (y * outW + x) * 4;
                int ri = (y * totalW + (outW + gap + x)) * 4;
                byte a = dst[di + 3];
                float af = a / 255f;
                // Premultiplied alpha over dark slate background.
                canvas[ri] = (byte)Math.Clamp(dst[di] + 24 * (1 - af), 0, 255);
                canvas[ri + 1] = (byte)Math.Clamp(dst[di + 1] + 26 * (1 - af), 0, 255);
                canvas[ri + 2] = (byte)Math.Clamp(dst[di + 2] + 32 * (1 - af), 0, 255);
                canvas[ri + 3] = 255;
            }
        }
        SaveBgraPng(canvas, totalW, outH, path);
    }
}
