using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyOverlayEnhancementsAsync(string directory,Dictionary<string,object?> checks)
    {
        Directory.CreateDirectory(directory);
        var fixture=new AppSettings{OverlayLeft=140,OverlayTop=220,ReduceMotion=false};
        OverlayThemes.All[0].Appearance.Apply(fixture);
        var text=new PlayerViewModel{Current="短句",Next="下一句",CanPlay=true,CanNext=true,CanPrevious=true,IsPlaying=true};
        double simulatedOffset=0;int adjustCalls=0;bool offsetAvailable=true;
        var floating=new OverlayWindow(this,text,fixture,_=>Task.CompletedTask,
            ()=>(offsetAvailable,simulatedOffset),
            delta=>{adjustCalls++;simulatedOffset=delta.HasValue?Math.Clamp(simulatedOffset+delta.Value,-30000,30000):0;})
            {Owner=this};
        async Task Settle(int ms=90){floating.UpdateLayout();await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(ms);}
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void CaptureControls(string file)
        {
            FrameworkElement[] views=[floating.Toolbar,floating.LyricSurface];var scale=VisualTreeHelper.GetDpi(floating);
            var points=views.Select(v=>v.PointToScreen(new())).ToArray();double left=points.Min(p=>p.X),top=points.Min(p=>p.Y);
            var canvas=new Canvas{Background=new SolidColorBrush(Color.FromRgb(24,37,45))};double width=0,height=0;
            for(int i=0;i<views.Length;i++)
            {
                var view=views[i];double x=20+(points[i].X-left)/scale.DpiScaleX,y=20+(points[i].Y-top)/scale.DpiScaleY;
                var image=new Image{Source=VisualVerification.Render(view),Width=view.ActualWidth,Height=view.ActualHeight};
                Canvas.SetLeft(image,x);Canvas.SetTop(image,y);canvas.Children.Add(image);
                width=Math.Max(width,x+view.ActualWidth+20);height=Math.Max(height,y+view.ActualHeight+20);
            }
            canvas.Width=width;canvas.Height=height;canvas.Measure(new Size(width,height));canvas.Arrange(new Rect(0,0,width,height));
            VisualVerification.Save(canvas,Path.Combine(directory,file));
        }

        try
        {
            // 1. Offset panel default collapsed, expand, adjust, reset, narrow layout.
            floating.Show();floating.ApplyStyle();floating.SetLocked(false,false);await Settle();
            floating.ShowHoverControls();await Settle();
            checks["overlayOffset.defaultCollapsed"]=floating.OffsetPanel.Visibility==Visibility.Collapsed && floating.OffsetToggle.IsChecked!=true;
            floating.OffsetToggle.IsChecked=true;await Settle();
            checks["overlayOffset.expandsPanel"]=floating.OffsetPanel.Visibility==Visibility.Visible && floating.OffsetReadout.Text=="0.0s";
            Click(floating.OffsetForward500);Click(floating.OffsetBack100);await Settle();
            checks["overlayOffset.adjustsAndFormats"]=adjustCalls==2 && Math.Abs(simulatedOffset-400)<.1 && floating.OffsetReadout.Text=="+0.4s" && floating.ToolbarPopup.IsOpen;
            var monitor=System.Windows.Forms.Screen.FromHandle(NativeWindow.Handle(floating)).WorkingArea;
            var dpi=VisualTreeHelper.GetDpi(floating);
            var work=new Rect(monitor.Left,monitor.Top,monitor.Width,monitor.Height);
            Rect ScreenBounds(FrameworkElement el)=>new(el.PointToScreen(new()),new Size(el.ActualWidth*dpi.DpiScaleX,el.ActualHeight*dpi.DpiScaleY));
            var bar820=ScreenBounds(floating.Toolbar);var lyric820=ScreenBounds(floating.LyricSurface);
            checks["overlayOffset.wide820ContainedAndClear"]=work.Contains(bar820) && !bar820.IntersectsWith(lyric820) && LabelsFit(floating.OffsetPanel);
            CaptureControls("overlay-toolbar-offset-820.png");
            Click(floating.OffsetReset);await Settle();
            checks["overlayOffset.resetClearsOffset"]=simulatedOffset==0 && floating.OffsetReadout.Text=="0.0s";

            offsetAvailable=false;floating.RefreshOffsetDisplay();await Settle();
            checks["overlayOffset.disabledWithoutBinding"]=!floating.OffsetBack500.IsEnabled && !floating.OffsetReset.IsEnabled;
            offsetAvailable=true;floating.RefreshOffsetDisplay();await Settle();

            fixture.OverlayWidth=360;floating.ApplyStyle();NativeWindow.Place(floating,monitor.Left+12,monitor.Top+12);await Settle();
            floating.ShowHoverControls();floating.OffsetToggle.IsChecked=true;await Settle();
            var bar360=ScreenBounds(floating.Toolbar);var lyric360=ScreenBounds(floating.LyricSurface);
            checks["overlayOffset.narrow360ContainedAndClear"]=work.Contains(bar360) && !bar360.IntersectsWith(lyric360) && LabelsFit(floating.OffsetPanel);
            CaptureControls("overlay-toolbar-offset-360.png");
            floating.HideHoverControls();await Settle();
            checks["overlayOffset.hideCollapsesPanel"]=floating.OffsetPanel.Visibility==Visibility.Collapsed && floating.OffsetToggle.IsChecked!=true;

            // 2. Height easing animation & reduced-motion immediacy.
            (OverlayThemes.All[0].Appearance with{Width=460,FontSize=32,Animations=true,TransitionMs=220,TwoLines=true}).Apply(fixture);
            fixture.ReduceMotion=false;floating.ApplyStyle();await Settle(120);
            double shortH=floating.ActualHeight;
            text.Current="第一行长歌词会在窄窗口内自动换行显示出来\n第二行也继续延伸\n第三行完成高度变化";
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
            bool sawAnimating=false,sawIntermediate=false;
            var watch=Stopwatch.StartNew();
            while(watch.Elapsed<TimeSpan.FromMilliseconds(600))
            {
                if(floating.IsHeightAnimating){sawAnimating=true;if(floating.ActualHeight>shortH+2)sawIntermediate=true;}
                await Task.Delay(16);
            }
            await Settle(80);
            double tallH=floating.ActualHeight;
            checks["overlayHeight.animatesWhenEnabled"]=tallH>shortH+20 && !floating.IsHeightAnimating && (!SystemParameters.ClientAreaAnimation || (sawAnimating && sawIntermediate));
            checks["overlayHeight.noWindowClockLeak"]=!floating.HasAnimatedProperties;

            // Interrupt mid-transition via ApplyStyle.
            text.Current="短句";
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
            floating.ApplyStyle();await Settle(60);
            checks["overlayHeight.interruptCleansState"]=!floating.IsHeightAnimating && floating.SizeToContent==SizeToContent.Height;

            fixture.ReduceMotion=true;floating.ApplyStyle();await Settle(80);
            double reducedStart=floating.ActualHeight;
            text.Current="减少动画模式直接切换高度\n第二行测试\n第三行测试";
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
            checks["overlayHeight.reducedMotionImmediate"]=!floating.IsHeightAnimating && floating.SizeToContent==SizeToContent.Height;
            await Settle(80);
            checks["overlayHeight.reducedMotionResized"]=floating.ActualHeight>reducedStart+20;

            // 3. Blank-interval auto hide & appearance-editing override.
            floating.SetBlankHidden(true);await Settle(60);
            checks["overlayBlankHide.suppressesSurfaceAndHost"]=floating.BlankHidden && floating.LyricSurface.Visibility==Visibility.Hidden && !floating.GlassHostVisible && !floating.ToolbarPopup.IsOpen && !floating.InstrumentalSuppressed;
            floating.BeginAppearanceEditing();await Settle(60);
            checks["overlayBlankHide.editingOverridesSuppression"]=floating.LyricSurface.Visibility==Visibility.Visible;
            floating.EndAppearanceEditing();await Settle(60);
            checks["overlayBlankHide.endEditingRestoresSuppression"]=floating.LyricSurface.Visibility==Visibility.Hidden;
            floating.SetBlankHidden(false);await Settle(60);
            checks["overlayBlankHide.recoversImmediately"]=!floating.BlankHidden && floating.LyricSurface.Visibility==Visibility.Visible;

            // 4. Settings general tab persists OverlayBlankHideSeconds.
            int originalBlank=settings.OverlayBlankHideSeconds;
            SettingsClicked(this,new());await Settle();
            settingsWindow!.SelectGeneralTab();await Settle();
            var blankCombo=Descendants<ComboBox>(embeddedPageHost).Single(c=>AutomationProperties.GetName(c)==UiText.T("短暂器乐段隐藏阈值"));
            blankCombo.SelectedValue=15;await Settle();
            var saveButton=Descendants<Button>(embeddedPageHost).Single(b=>Equals(b.Content,UiText.T("保存常规设置")));
            Click(saveButton);await Settle();
            checks["overlayBlankHide.settingsSavesThreshold"]=settings.OverlayBlankHideSeconds==15 && store.Load().OverlayBlankHideSeconds==15;
            settings.OverlayBlankHideSeconds=originalBlank;store.Save(settings);
        }
        finally
        {
            floating.Close();
            ShowLyricsPage();
        }
    }
}
