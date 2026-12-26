using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Bitmap = System.Drawing.Bitmap;

namespace LumaLyrics.App;

public partial class MainWindow
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(nint window, nint dc, uint flags);

    async Task VerifyOverlayBackdropAsync(string directory, Dictionary<string, object?> checks)
    {
        var tile = new DrawingGroup();
        using (var dc = tile.Open())
        {
            dc.DrawRectangle(Brushes.CornflowerBlue, null, new Rect(0, 0, 12, 12));
            dc.DrawRectangle(Brushes.Coral, null, new Rect(0, 0, 6, 6));
            dc.DrawRectangle(Brushes.Coral, null, new Rect(6, 6, 6, 6));
        }
        var checker = new DrawingBrush(tile) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 12, 12) };
        var scene = new Window { Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Width = Math.Min(960, SystemParameters.WorkArea.Width), Height = 350, Topmost = true,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = checker };
        var lyrics = new PlayerViewModel { Current = "把此刻，轻轻唱成一束光。", Next = "微风の歌  ·  바람  ·  Moonlight" };
        var fixture = new AppSettings { ReduceMotion = true };
        var floating = new OverlayWindow(this, lyrics, fixture) { ResizeMode = ResizeMode.NoResize };
        var surface = floating.LyricSurface;
        var line = surface.CurrentLine;
        OverlayAppearance Preset(string material) => OverlayThemes.All.First(t => t.Appearance.Material == material).Appearance
            with { Animations = false, Width = Math.Min(760, scene.Width - 60), CornerRatio = .8 };
        var liquid = Preset("liquid");
        var frost = Preset("frost");
        async Task Settle()
        {
            floating.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(120);
        }
        async Task Show(OverlayAppearance a, Brush background)
        {
            scene.Background = background;
            floating.PreviewAppearance(a);
            NativeWindow.Place(floating, null, null);
            floating.HideHoverControls();
            await Settle();
        }

        Bitmap? Capture()
        {
            var bounds = NativeWindow.Bounds(floating);
            if (!NativeWindow.Bounds(scene).Contains(bounds))
            {
                checks["backdrop.captureError"] = "Overlay outside fixture bounds";
                return null;
            }
            var image = new Bitmap(bounds.Width, bounds.Height);
            try
            {
                using (var g = System.Drawing.Graphics.FromImage(image))
                    g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, image.Size);
                return image;
            }
            catch (Win32Exception ex)
            {
                image.Dispose();
                checks["backdrop.captureError"] = $"CopyFromScreen {ex.NativeErrorCode}: {ex.Message}";
                return null;
            }
        }

        // A non-interactive desktop may deny screen DCs. Print only our own layered HWND
        // over the fixture brush for glyph inspection. Never use this for DWM measurements.
        var foregroundOnly = new List<string>();
        checks["backdrop.foregroundOnlyCaptures"] = foregroundOnly;
        async Task<Bitmap?> SaveFrame(string name)
        {
            var image = Capture();
            if (image == null)
            {
                var previous = floating.Background;
                try
                {
                    floating.Background = scene.Background;
                    await Settle();
                    // WPF throttles presentation on inactive desktops.
                    await Task.Delay(650);
                    var size = NativeWindow.Bounds(floating).Size;
                    image = new Bitmap(size.Width, size.Height);
                    bool printed;
                    using (var graphics = System.Drawing.Graphics.FromImage(image))
                    {
                        var dc = graphics.GetHdc();
                        try { printed = PrintWindow(NativeWindow.Handle(floating), dc, 2); }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    if (!printed) { image.Dispose(); return null; }
                    foregroundOnly.Add(name);
                }
                finally { floating.Background = previous; await Settle(); }
            }
            image.Save(Path.Combine(directory, $"backdrop-{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
            return image;
        }

        async Task<bool> Measure(OverlayAppearance a)
        {
            string key = "backdrop." + a.Material;
            await Show(a with { AdaptiveContrast = false }, checker);
            checks[key + "UsesEffectPipeline"] = floating.GlassHostVisible && floating.GlassUsingEffectPipeline;
            checks[key + "BlurAmount"] = floating.GlassBlurAmount;
            checks[key + "Saturation"] = floating.GlassSaturation;
            checks["backdrop.effectError"] = floating.GlassEffectError ?? checks.GetValueOrDefault("backdrop.effectError");
            using var composed = a.Material == "frost" ? await SaveFrame("frost-color") : Capture();
            if (composed == null || foregroundOnly.Contains("frost-color")) return false;
            try
            {
                // Measure the native substrate independently of foreground text and material tint.
                surface.Opacity = 0;
                floating.Opacity = 0;
                await Settle();
                using var behind = Capture();
                if (behind == null) return false;
                var original = Interior(behind);
                int w = behind.Width, h = behind.Height;
                int cornerDelta = new[] { (2, 2), (w-3, 2), (2, h-3), (w-3, h-3) }.Max(p =>
                {
                    var c = composed.GetPixel(p.Item1, p.Item2);
                    var b = behind.GetPixel(p.Item1, p.Item2);
                    return Math.Max(Math.Abs(c.R-b.R), Math.Max(Math.Abs(c.G-b.G), Math.Abs(c.B-b.B)));
                });
                floating.Opacity = 1;
                await Settle();
                double varianceRatio = 0, sceneColorDelta = 0;
                for (int frame = 0; frame < 4; frame++)
                {
                    if (frame > 0) await Task.Delay(50);
                    using var substrate = Capture();
                    if (substrate == null) return false;
                    var result = Interior(substrate);
                    varianceRatio = Math.Max(varianceRatio, result.Variance / Math.Max(1, original.Variance));
                    sceneColorDelta = Math.Max(sceneColorDelta, result.Mean.Zip(original.Mean, (x,y) => Math.Abs(x-y)).Max());
                }
                checks[key + ".varianceRatio"] = varianceRatio;
                checks[key + ".sceneColorDelta"] = sceneColorDelta;
                checks[key + ".cornerDelta"] = cornerDelta;
                return floating.BlurAccepted && original.Variance > 100 && varianceRatio < .35 && sceneColorDelta < 24 && cornerDelta <= 3;
            }
            finally { floating.Opacity = surface.Opacity = 1; await Settle(); }
        }

        static (double[] Mean, double Variance) Interior(Bitmap bitmap)
        {
            var sums = new double[3];
            double squares = 0;
            int n = 0;
            for (int y = bitmap.Height/3; y < bitmap.Height*2/3; y += 2)
            for (int x = bitmap.Width/3; x < bitmap.Width*2/3; x += 2)
            {
                var c = bitmap.GetPixel(x,y);
                sums[0] += c.R; sums[1] += c.G; sums[2] += c.B;
                squares += c.R*c.R + c.G*c.G + c.B*c.B;
                n++;
            }
            var mean = sums.Select(v => v/n).ToArray();
            return (mean, Math.Max(0, squares/n - mean.Sum(v => v*v)));
        }

        try
        {
            scene.Show();
            floating.Owner = scene;
            floating.Show();
            await Settle();
            checks["outline.shaderCompiled"] = ContrastOutlineEffect.IsAvailable;
            checks["outline.compileError"] = ContrastOutlineEffect.CompileError;
            bool liquidOk = await Measure(liquid);
            float blur = floating.GlassBlurAmount, saturation = floating.GlassSaturation;
            bool frostOk = await Measure(frost);
            checks["backdrop.distinctBlurProfiles"] = blur < floating.GlassBlurAmount && saturation > floating.GlassSaturation;
            checks["backdrop.liquidAndFrostPassNativeBlurAndColor"] = liquidOk && frostOk;

            // Inject both Paint outcomes deterministically, independent of the ambient sampler's timer.
            foreach (bool darkText in new[] { false, true })
            {
                await Show(liquid with { AdaptiveContrast = false }, darkText ? Brushes.White : Brushes.Black);
                surface.Apply(OverlayContrast.Paint(liquid, darkText), true);
                await Settle();
                using var capture = await SaveFrame(darkText ? "liquid-light" : "liquid-dark");
                checks[darkText ? "outline.liquidDarkAdaptiveTextProtected" : "outline.liquidLightTextProtected"] =
                    line.Effect is ContrastOutlineEffect effect && effect.OutlineColor == (darkText ? Colors.White : Colors.Black);
            }
            bool unchanged = true;
            foreach (var material in new[] { "paper", "material", "frost" })
            {
                await Show(Preset(material), checker);
                unchanged &= line.Effect is not ContrastOutlineEffect;
            }
            checks["outline.otherMaterialsUntouched"] = unchanged;

            long samples = OverlayAmbientContrast.SampleCount;
            var clear = liquid with { Transparent = true, Color = "#FFFFFF", TwoLines = false };
            await Show(clear, Brushes.White);
            using var light = await SaveFrame("transparent-light");
            scene.Background = Brushes.Black;
            await Settle();
            await Task.Delay(1100);
            using var dark = await SaveFrame("transparent-dark");
            var bitmap = VisualVerification.Render(surface, true);
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
            var bytes = new byte[width * height * 4];
            bitmap.CopyPixels(bytes, width*4, 0);
            bool clearCorners = new[] { 0, width-1, width*(height-1), width*height-1 }.All(i => bytes[4*i+3] == 0);
            // RenderTargetBitmap is software-only. Measure PS 3.0 on the real window:
            // dark on white next to the same bright glyph on black identifies exterior ink.
            int edges = 0;
            if (light != null && dark != null && light.Size == dark.Size &&
                light.GetPixel(12, light.Height/2).R == 255 && dark.GetPixel(12, dark.Height/2).R == 0)
            {
                for (int y = 3; y < light.Height-3; y++)
                for (int x = 3; x < light.Width-3; x++)
                    if (light.GetPixel(x,y).R < 120 && dark.GetPixel(x,y).R < 48 &&
                        (dark.GetPixel(x-2,y).R > 180 || dark.GetPixel(x+2,y).R > 180 ||
                         dark.GetPixel(x,y-2).R > 180 || dark.GetPixel(x,y+2).R > 180)) edges++;
            }
            checks["outline.transparentClearCorners"] = clearCorners;
            checks["outline.transparentDarkEdgePixels"] = edges;
            checks["outline.transparentUsesShader"] = line.Effect is ContrastOutlineEffect;
            checks["outline.transparentHostHidden"] = !floating.GlassHostVisible;
            checks["outline.transparentSampleDelta"] = OverlayAmbientContrast.SampleCount - samples;
            checks["outline.transparentStaticProtectionNoSampling"] = !floating.GlassHostVisible &&
                OverlayAmbientContrast.SampleCount == samples && line.Effect is ContrastOutlineEffect && clearCorners && edges > 0;
        }
        finally { floating.Close(); scene.Close(); }
    }
}
