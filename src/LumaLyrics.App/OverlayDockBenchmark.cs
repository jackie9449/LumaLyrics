using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Drawing = System.Drawing;

namespace LumaLyrics.App;

public partial class MainWindow
{
    // All text, icons and rectangles are synthetic. The only screen read is inside the
    // fixture's bounds, after its four magenta guard pixels are confirmed. No recording
    // of the user's desktop, and no capture exclusion changes outside verification.
    async Task VerifyDockBenchmarkAsync(string directory, Dictionary<string,object?> checks)
    {
        const int fixtureW=900,fixtureH=420, left=80, top=115;
        var appearance=OverlayThemes.All.First(t=>t.Appearance.Material=="liquid").Appearance with
        {
            Width=620,FontSize=30,Opacity=.16,GlassIntensity=.76,CornerRatio=1,
            LiquidRefraction=true,Animations=false,AdaptiveContrast=false,Shadow=false
        };
        var canvas=new Canvas{Background=Brushes.WhiteSmoke,Width=fixtureW,Height=fixtureH,ClipToBounds=true};
        void Rect(double x,double y,double w,double h,Brush fill)
        {
            var r=new System.Windows.Shapes.Rectangle{Width=w,Height=h,Fill=fill};
            Canvas.SetLeft(r,x);Canvas.SetTop(r,y);canvas.Children.Add(r);
        }
        void Label(string s,double x,double y,double font,Brush color,bool bold=false)
        {
            var t=new TextBlock{Text=s,FontSize=font,Foreground=color,FontWeight=bold?FontWeights.Bold:FontWeights.Normal};
            Canvas.SetLeft(t,x);Canvas.SetTop(t,y);canvas.Children.Add(t);
        }
        // Screenshot guard and asymmetric source elements.
        Rect(0,0,fixtureW,10,Brushes.Magenta);Rect(0,fixtureH-10,fixtureW,10,Brushes.Magenta);
        Rect(0,0,10,fixtureH,Brushes.Magenta);Rect(fixtureW-10,0,10,fixtureH,Brushes.Magenta);
        Label("GLASS / HIGH CONTRAST TEST",25,22,28,Brushes.Black,true);
        Label("Settings ·  Account ·  Music",left+105,top-18,25,Brushes.Black,true);
        Label("outline",left+90,top+34,30,Brushes.Black);
        Label("DATABASE",left+370,top+74,24,Brushes.Black,true);
        // A single 2-DIP stripe exposes both the unwarped copy and warped copy.
        const int stripeLocalX=25;
        Rect(left+stripeLocalX,top-20,2,180,Brushes.Black);
        for(int i=0;i<4;i++){
            Rect(left+545+(i%2)*22,top+45+(i/2)*22,17,17,Brushes.Black);
            Rect(left+55+(i%2)*22,top+100+(i/2)*22,17,17,Brushes.DarkBlue);
        }
        Label("Original source behind the real floating window",25,fixtureH-65,20,Brushes.Black);
        var dot=new System.Windows.Shapes.Rectangle{Width=30,Height=18,Fill=Brushes.Crimson};
        Canvas.SetTop(dot,top+8);Canvas.SetLeft(dot,left+130);canvas.Children.Add(dot);
        var scene=new Window{Owner=this,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            Width=fixtureW,Height=fixtureH,Topmost=true,ShowInTaskbar=false,Left=24,Top=36,Content=canvas};
        var fixture=new AppSettings{OverlayLeft=scene.Left+left,OverlayTop=scene.Top+top,ReduceMotion=true};
        appearance.Apply(fixture);
        var vm=new PlayerViewModel{Current="Glass sample",Next="Optical dock"};
        scene.Show();scene.Activate();
        var floating=new OverlayWindow(this,vm,fixture){Owner=scene,ResizeMode=ResizeMode.NoResize};
        var timings=new List<double>();
        var presents=new List<long>();
        var compositionIntervals=new List<double>();
        var renderingTime=TimeSpan.Zero;
        EventHandler? fastMotion=null;
        EventHandler rendering=(_,e)=>{
            var r=(RenderingEventArgs)e;
            if(renderingTime!=TimeSpan.Zero && renderingTime!=r.RenderingTime)
                compositionIntervals.Add((r.RenderingTime-renderingTime).TotalMilliseconds);
            renderingTime=r.RenderingTime;
        };
        try {

            floating.Show();floating.PreviewAppearance(appearance);
            floating.Left=scene.Left+left;floating.Top=scene.Top+top;
            floating.UpdateLayout();floating.HideHoverControls();
            await Task.Delay(900);
            checks["benchmark.liveActive"]=floating.UsingLiquidRefraction;
            checks["benchmark.capturedFramesInitial"]=floating.RefractionCapturedFrames;
            checks["benchmark.opacity"]=floating.GlassHostOpacity;
            floating.SetVerificationFrameTiming(v=>timings.Add(v),p=>presents.Add(p));
            long beforeRender=floating.RefractionRenderedFrames,beforeCapture=floating.RefractionCapturedFrames;
            await Task.Delay(1200);
            checks["benchmark.idleDraws"]=floating.RefractionRenderedFrames-beforeRender;
            checks["benchmark.staticDoesNotRepublish"]=floating.RefractionRenderedFrames-beforeRender<=2;
            checks["benchmark.idleCaptures"]=floating.RefractionCapturedFrames-beforeCapture;
            checks["benchmark.uniqueInitialAndIdle"]=floating.RefractionUniqueFrames;
            timings.Clear();presents.Clear();
            beforeRender=floating.RefractionRenderedFrames;beforeCapture=floating.RefractionCapturedFrames;
            CompositionTarget.Rendering+=rendering;
            var watch=Stopwatch.StartNew();
            var motionDeadline=4000;
            int changes=0;
            var timer=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(16)};
            timer.Tick+=(_,_)=>{Canvas.SetLeft(dot,left+130+watch.ElapsedMilliseconds%280);changes++;};
            timer.Start();
            await Task.Delay(motionDeadline);
            timer.Stop();
            CompositionTarget.Rendering-=rendering;
            checks["benchmark.motionElapsedMs"]=watch.ElapsedMilliseconds;
            checks["benchmark.motionSourceUpdates"]=changes;
            checks["benchmark.motionPresentCount"]=floating.RefractionRenderedFrames-beforeRender;
            checks["benchmark.motionFasterThanAndroidCaptureCooldown"]=floating.RefractionRenderedFrames-beforeRender>=80;
            checks["benchmark.motionCaptureCount"]=floating.RefractionCapturedFrames-beforeCapture;
            checks["benchmark.frameWorkMedianMs"]=Percentile(timings,.5);
            checks["benchmark.frameWorkP95Ms"]=Percentile(timings,.95);
            checks["benchmark.frameWorkMaxMs"]=Percentile(timings,1);
            var presentIntervals=presents.Zip(presents.Skip(1),(a,b)=>Stopwatch.GetElapsedTime(a,b).TotalMilliseconds).ToList();
            checks["benchmark.presentIntervalMedianMs"]=Percentile(presentIntervals,.5);
            checks["benchmark.presentIntervalP95Ms"]=Percentile(presentIntervals,.95);
            checks["benchmark.presentIntervalMaxMs"]=Percentile(presentIntervals,1);
            checks["benchmark.uiFrameMedianMs"]=Percentile(compositionIntervals,.5);
            checks["benchmark.uiFrameP95Ms"]=Percentile(compositionIntervals,.95);
            checks["benchmark.uiFrameMaxMs"]=Percentile(compositionIntervals,1);
            // Drive a separate source using the monitor's real WPF rendering
            // cadence, not another 16ms timer. Report input and accepted DXGI frames.
            long fastBefore=floating.RefractionRenderedFrames;long fastCaptures=floating.RefractionCapturedFrames;
            int fastChanges=0;
            var fastWatch=Stopwatch.StartNew();var lastFastTime=TimeSpan.Zero;
            fastMotion=(_,e)=>{
                var frame=((RenderingEventArgs)e).RenderingTime;
                if(lastFastTime==frame)return;
                lastFastTime=frame;Canvas.SetLeft(dot,left+130+fastWatch.ElapsedMilliseconds%280);fastChanges++;
            };
            CompositionTarget.Rendering+=fastMotion;
            await Task.Delay(3000);
            CompositionTarget.Rendering-=fastMotion;fastMotion=null;
            checks["benchmark.fastSourceElapsedMs"]=fastWatch.ElapsedMilliseconds;
            checks["benchmark.fastSourceUpdates"]=fastChanges;
            checks["benchmark.fastSourcePresentCount"]=floating.RefractionRenderedFrames-fastBefore;
            checks["benchmark.fastSourceCaptureCount"]=floating.RefractionCapturedFrames-fastCaptures;
            Canvas.SetLeft(dot,left+130);
            // Relocate and resize real HWNDs, then restore the same screenshot geometry.
            int movePresentStart=(int)floating.RefractionRenderedFrames;
            floating.Left+=14;await Task.Delay(100);
            floating.Left-=14;await Task.Delay(150);
            floating.PreviewAppearance(appearance with{Width=640});await Task.Delay(150);
            floating.PreviewAppearance(appearance);floating.Left=scene.Left+left;floating.Top=scene.Top+top;
            floating.HideHoverControls();
            await Task.Delay(400);
            checks["benchmark.dragResizeKeepsLens"]=floating.UsingLiquidRefraction && floating.RefractionRenderedFrames>movePresentStart &&
                floating.GlassHostOpacity>.99 && floating.RefractionError is null;
            floating.FreezeForSyntheticCapture();
            await Task.Delay(180);
            // Guard both geometry and foreground. Never persist an obscured fixture.
            var root=NativeWindow.Bounds(scene);
            var overlay=NativeWindow.Bounds(floating);
            checks["benchmark.overlayInsideFixture"]=root.Contains(overlay);
            bool unobstructed=Unobstructed(scene,floating,root);
            checks["benchmark.fixtureUnobstructed"]=unobstructed;
            if(root.Contains(overlay) && floating.UsingLiquidRefraction && unobstructed){
                using var image=new Drawing.Bitmap(root.Width,root.Height);
                using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(root.Left,root.Top,0,0,image.Size);
                bool magenta(int x,int y){var c=image.GetPixel(x,y);return c.R>240 && c.B>240 && c.G<20;}
                bool guard=magenta(4,4)&&magenta(root.Width-5,4)&&magenta(4,root.Height-5)&&magenta(root.Width-5,root.Height-5);
                checks["benchmark.screenFixtureGuard"]=guard;
                if(guard){
                    image.Save(Path.Combine(directory,"dock-live-composite.png"),Drawing.Imaging.ImageFormat.Png);
                    var dpi=VisualTreeHelper.GetDpi(scene);
                    int localY=overlay.Top-root.Top+overlay.Height/2;
                    int stripeX=(int)Math.Round((left+stripeLocalX+1)*dpi.DpiScaleX);
                    int stripeLo=Math.Max(0,stripeX-(int)(8*dpi.DpiScaleX));
                    int stripeHi=Math.Min(image.Width-1,stripeX+(int)(38*dpi.DpiScaleX));
                    var profile=new List<int>();
                    for(int x=stripeLo;x<=stripeHi;x++) {
                        int sum=0;
                        for(int y=localY-3;y<=localY+3;y++){var c=image.GetPixel(x,y);sum+=(c.R+c.G+c.B)/3;}
                        profile.Add(sum/7);
                    }
                    checks["benchmark.stripeX"]=stripeX-stripeLo;
                    checks["benchmark.stripeProfile"]=profile;
                    int index=stripeX-stripeLo;
                    double originalDip=profile.Skip(index-5).Take(3).Average()-profile.Skip(index-1).Take(3).Average();
                    checks["benchmark.unwarpedStripeGhostContrast"]=Math.Round(originalDip,3);
                    checks["benchmark.unwarpedStripeGhostRemoved"]=originalDip<5;
                    checks["benchmark.oneOpaqueLens"]=floating.GlassHostOpacity>.999;
                }
            }
        }
        finally {if(fastMotion is not null)CompositionTarget.Rendering-=fastMotion;CompositionTarget.Rendering-=rendering;floating.Close();scene.Close();}
        static bool Unobstructed(Window scene,OverlayWindow overlay,Drawing.Rectangle region)
        {
            nint sceneHandle=NativeWindow.Handle(scene),overlayHandle=NativeWindow.Handle(overlay);
            for(nint h=DockBenchmarkGetTopWindow(0);h!=0;h=DockBenchmarkGetWindow(h,2))
            {
                if(h==sceneHandle)return true; // All windows from here down are hidden by fixture.
                if(h==overlayHandle || h==overlay.GlassHostHandle || !DockBenchmarkIsWindowVisible(h))continue;
                if(DockBenchmarkDwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked!=0)continue;
                if(D3D11Native.GetWindowRect(h,out var r) && region.IntersectsWith(
                    Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom)))return false;
            }
            return false;
        }
        static double Percentile(List<double> v,double p){if(v.Count==0)return -1;v.Sort();return Math.Round(v[(int)Math.Clamp(Math.Ceiling(v.Count*p)-1,0,v.Count-1)],3);}
    }

    [DllImport("user32.dll",EntryPoint="GetTopWindow")] static extern nint DockBenchmarkGetTopWindow(nint h);
    [DllImport("user32.dll",EntryPoint="GetWindow")] static extern nint DockBenchmarkGetWindow(nint h,uint command);
    [DllImport("user32.dll",EntryPoint="IsWindowVisible")] static extern bool DockBenchmarkIsWindowVisible(nint h);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] static extern int DockBenchmarkDwmGetWindowAttribute(nint h,int attribute,out int value,int size);
}
