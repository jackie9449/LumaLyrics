using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Screen=System.Windows.Forms.Screen;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyOverlayMonitorsAsync(string directory,Dictionary<string,object?> checks)
    {
        var primary=Screen.PrimaryScreen??Screen.AllScreens.First();
        var screens=Screen.AllScreens;
        var area=primary.WorkingArea;
        var prior=OverlayAppearance.From(settings);
        var priorMonitor=settings.OverlayMonitor;
        var priorPositions=OverlayMonitorLayout.Normalize(settings.OverlayMonitorPlacements);
        var priorLeft=settings.OverlayLeft;var priorTop=settings.OverlayTop;bool priorVisible=overlay.IsVisible,priorLocked=overlay.IsLocked;
        SettingsWindow? panelWindow=null;
        async Task Settle(){overlay.UpdateLayout();await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(100);}
        bool Contained(OverlayWindow window)
        {
            var rect=NativeWindow.Bounds(window);
            return Screen.FromHandle(NativeWindow.Handle(window)).WorkingArea.Contains(rect);
        }
        const string disconnected="test-disconnected-display";
        var fixture=new AppSettings{OverlayLeft=area.Left+25,OverlayTop=area.Top+30,OverlayWidth=500,ReduceMotion=true};
        var floating=new OverlayWindow(this,new PlayerViewModel{Current="窗边的微光",Next="清晨的风"},fixture){Owner=this};
        try
        {
            floating.Show();await Settle();
            checks["overlayMonitors.legacyPositionMigrates"]=fixture.OverlayMonitor==primary.DeviceName &&
                fixture.OverlayMonitorPlacements.ContainsKey(primary.DeviceName) &&
                Math.Abs(fixture.OverlayLeft!.Value-area.Left-25)<=1 && Math.Abs(fixture.OverlayTop!.Value-area.Top-30)<=1;
            var saved=fixture.OverlayMonitorPlacements[primary.DeviceName];
            fixture.OverlayMonitor=disconnected;
            fixture.OverlayMonitorPlacements[disconnected]=new(.2,.7);
            floating.HandleDisplayChanged();await Settle();
            checks["overlayMonitors.disconnectFallbackKeepsPreference"]=fixture.OverlayMonitor==disconnected &&
                fixture.OverlayMonitorPlacements[disconnected]==new OverlayMonitorPlacement(.2,.7) &&
                floating.CurrentMonitor==primary.DeviceName&&Contained(floating);
            floating.Hide();
            checks["overlayMonitors.selectedHiddenWindowRemainsHidden"]=floating.SelectMonitor(primary.DeviceName)&&!floating.IsVisible;
            await Settle();
            checks["overlayMonitors.previousPositionRestored"]=Math.Abs(fixture.OverlayMonitorPlacements[primary.DeviceName].Horizontal-saved.Horizontal)<.01 &&
                Math.Abs(fixture.OverlayMonitorPlacements[primary.DeviceName].Vertical-saved.Vertical)<.01;
            floating.Show();await Settle();
            floating.SetLocked(true,false);
            var second=screens.FirstOrDefault(s=>s.DeviceName!=primary.DeviceName)??primary;
            checks["overlayMonitors.selectionAccepted"]=floating.SelectMonitor(second.DeviceName);
            await Settle();
            checks["overlayMonitors.selectedMonitorContained"]=floating.CurrentMonitor==second.DeviceName&&Contained(floating);
            checks["overlayMonitors.lockAndClickThroughRetained"]=floating.IsLocked&&NativeWindow.IsClickThrough(floating);
            checks["overlayMonitors.unknownDisplayRejected"]=!floating.SelectMonitor(disconnected)&&floating.PreferredMonitor==second.DeviceName;
            checks["overlayMonitors.resetAccepted"]=floating.SelectMonitor(second.DeviceName,true);await Settle();
            var b=NativeWindow.Bounds(floating);var work=second.WorkingArea;
            checks["overlayMonitors.resetCentersCurrentDisplay"]=Math.Abs(b.Left+b.Width/2d-work.Left-work.Width/2d)<=2&&Contained(floating);
            if(screens.Length>1)
            {
                checks["overlayMonitors.actualSecondDisplaySelected"]=floating.CurrentMonitor!=primary.DeviceName&&fixture.OverlayMonitorPlacements.ContainsKey(primary.DeviceName);
                floating.SelectMonitor(primary.DeviceName);await Settle();
                checks["overlayMonitors.actualFirstDisplayRestored"]=floating.CurrentMonitor==primary.DeviceName&&Contained(floating)&&
                    Math.Abs(fixture.OverlayMonitorPlacements[primary.DeviceName].Horizontal-saved.Horizontal)<.02;
            }

            // Actual settings-page entry point; selects and persists the existing single floating window.
            overlay.Show();await Settle();
            panelWindow=new SettingsWindow(coordinator,id=>SelectUiTheme(id,false)){Owner=this,Width=820,Height=640};
            panelWindow.Show();panelWindow.SelectGeneralTab();await Settle();
            var panel=Descendants<OverlayMonitorPanel>(panelWindow).Single();
            var picker=Descendants<ComboBox>(panel).Single();
            checks["overlayMonitors.pickerListsConnectedDisplays"]=picker.Items.Count==screens.Length&&
                Descendants<ComboBox>(panel).Single().SelectedValue is string;
            picker.SelectedValue=primary.DeviceName;
            Descendants<Button>(panel).Single(button=>Equals(button.Content,UiText.T("移动到所选显示器"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            checks["overlayMonitors.actualPickerPersistsSelection"]=settings.OverlayMonitor==primary.DeviceName&&store.Load().OverlayMonitor==primary.DeviceName&&
                store.Load().OverlayMonitorPlacements.ContainsKey(primary.DeviceName);
            panel.BringIntoView();await Settle();VisualVerification.Save(panelWindow,Path.Combine(directory,"overlay-monitor-settings.png"));
        }
        finally
        {
            floating.Close();panelWindow?.Close();
            prior.Apply(settings);settings.OverlayMonitor=priorMonitor;settings.OverlayMonitorPlacements=priorPositions;
            if(priorMonitor is not null)overlay.HandleDisplayChanged();
            else NativeWindow.Place(overlay,priorLeft,priorTop);
            overlay.ApplyStyle();overlay.SetLocked(priorLocked,false);
            if(!priorVisible)overlay.Hide();
            settings.OverlayMonitor=priorMonitor;settings.OverlayMonitorPlacements=priorPositions;settings.OverlayLeft=priorLeft;settings.OverlayTop=priorTop;
            coordinator.SaveSettings();
        }
    }
}
