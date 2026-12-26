using System.Windows;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Screen=System.Windows.Forms.Screen;
using Rectangle=System.Drawing.Rectangle;

namespace LumaLyrics.App;

public partial class OverlayWindow
{
    bool allowCrossMonitorMove,changingMonitor,restoringMonitor;
    Rectangle? monitorMoveArea;
    DispatcherOperation? monitorRestore;
    Rectangle rememberedWorkArea,gestureOrigin;
    string? rememberedScreen;

    static OverlayMonitorInfo Info(Screen screen)=>new(screen.DeviceName,Box(screen.WorkingArea),screen.Primary);
    static Screen? FindScreen(string? id)=>Screen.AllScreens.FirstOrDefault(screen=>OverlayMonitorLayout.SameMonitor(screen.DeviceName,id));
    internal string? PreferredMonitor=>settings.OverlayMonitor;
    internal string? CurrentMonitor=>NativeWindow.Handle(this)!=0?Screen.FromHandle(NativeWindow.Handle(this)).DeviceName:null;

    Screen? TargetMonitor()
    {
        var monitors=Screen.AllScreens;
        var selected=OverlayMonitorLayout.Resolve(monitors.Select(Info).ToArray(),settings.OverlayMonitor,CurrentMonitor);
        return selected is { } info?monitors.FirstOrDefault(s=>OverlayMonitorLayout.SameMonitor(s.DeviceName,info.Id)):null;
    }
    OverlayMonitorPlacement? PositionFor(Screen screen)=>settings.OverlayMonitorPlacements.GetValueOrDefault(screen.DeviceName);

    void InitializeMonitorPlacement(double? left,double? top)
    {
        settings.OverlayMonitorPlacements=OverlayMonitorLayout.Normalize(settings.OverlayMonitorPlacements);
        if(!string.IsNullOrWhiteSpace(settings.OverlayMonitor) && TargetMonitor() is { } target)
        {
            RestoreOnMonitor(target,PositionFor(target),save:false);return;
        }
        // Migrate the old absolute pixel coordinates exactly once.
        NativeWindow.Place(this,left,top,true,DefaultBottomInset());
        var screen=Screen.FromHandle(NativeWindow.Handle(this));
        settings.OverlayMonitor=screen.DeviceName;
        CaptureMonitor(screen);
    }
    void CaptureMonitor(Screen screen)
    {
        if(NativeWindow.Handle(this)==0)return;
        rememberedScreen=screen.DeviceName;rememberedWorkArea=screen.WorkingArea;
        settings.OverlayMonitorPlacements[screen.DeviceName]=OverlayMonitorLayout.Capture(Box(NativeWindow.Bounds(this)),Box(rememberedWorkArea));
        var bounds=NativeWindow.Bounds(this);settings.OverlayLeft=bounds.Left;settings.OverlayTop=bounds.Top;
    }
    void RememberMonitorPlacement()
    {
        if(changingMonitor || restoringMonitor || interactiveMove || placingStyle || constraining || closed || !placed || NativeWindow.Handle(this)==0)return;
        var screen=Screen.FromHandle(NativeWindow.Handle(this));
        // OS-driven moves/topology changes must not overwrite a disconnected screen's saved placement.
        if(!OverlayMonitorLayout.SameMonitor(screen.DeviceName,settings.OverlayMonitor) ||
           !OverlayMonitorLayout.SameMonitor(screen.DeviceName,rememberedScreen) || screen.WorkingArea!=rememberedWorkArea)return;
        CaptureMonitor(screen);
    }
    void CaptureIntentionalMonitorPlacement()
    {
        if(closed || NativeWindow.Handle(this)==0)return;
        CancelMonitorRestore();
        var screen=Screen.FromHandle(NativeWindow.Handle(this));
        settings.OverlayMonitor=screen.DeviceName;
        CaptureMonitor(screen);owner.SaveOverlayMonitorPlacement(this);
    }
    void CancelMonitorRestore()
    {
        monitorRestore?.Abort();monitorRestore=null;restoringMonitor=false;
    }
    internal bool SelectMonitor(string id,bool reset=false)
    {
        if(closed || FindScreen(id) is not { } target)return false;
        CancelMonitorRestore();
        if(NativeWindow.Handle(this)!=0 && CurrentMonitor is { } current &&
           OverlayMonitorLayout.SameMonitor(current,settings.OverlayMonitor) && FindScreen(current) is { } old &&
           OverlayMonitorLayout.SameMonitor(current,rememberedScreen) && old.WorkingArea==rememberedWorkArea)
            CaptureMonitor(old);
        settings.OverlayMonitor=target.DeviceName;
        if(reset)settings.OverlayMonitorPlacements.Remove(target.DeviceName);
        if(NativeWindow.Handle(this)==0){owner.SaveOverlayMonitorPlacement(this);return true;}
        RestoreOnMonitor(target,PositionFor(target),save:true);
        // Persist the preference even if the app closes before deferred DPI/layout correction.
        owner.SaveOverlayMonitorPlacement(this);
        return true;
    }
    void ResetMonitorPosition()
    {
        if(NativeWindow.Handle(this)==0)
        {
            settings.OverlayLeft=null;settings.OverlayTop=null;
            if(settings.OverlayMonitor is { } id)settings.OverlayMonitorPlacements.Remove(id);
            owner.SaveOverlayMonitorPlacement(this);return;
        }
        var screen=Screen.FromHandle(NativeWindow.Handle(this));
        SelectMonitor(screen.DeviceName,reset:true);
    }
    internal void HandleDisplayChanged()
    {
        if(closed || !placed || NativeWindow.Handle(this)==0 || interactiveMove)return;
        if(TargetMonitor() is not { } target)return;
        if(OverlayMonitorLayout.SameMonitor(target.DeviceName,rememberedScreen) &&
           OverlayMonitorLayout.SameMonitor(target.DeviceName,CurrentMonitor) &&
           target.WorkingArea==rememberedWorkArea)
        {
            EnsureVisibleBounds();return;
        }
        RestoreOnMonitor(target,PositionFor(target),save:false);
    }
    void RestoreOnMonitor(Screen target,OverlayMonitorPlacement? placement,bool save)
    {
        bool defer=!OverlayMonitorLayout.SameMonitor(target.DeviceName,CurrentMonitor) || target.WorkingArea!=rememberedWorkArea;
        CancelMonitorRestore();restoringMonitor=true;
        HideHoverControls();StopHeightTransition();StopContrastSampling();
        PlaceOnMonitor(target,placement);
        if(!defer){FinishMonitorPlacement(target,save);restoringMonitor=false;return;}
        // Per-monitor DPI change can enqueue WPF layout after the native move. Reapply the same
        // relative placement using the final physical dimensions, without raising/activating the window.
        monitorRestore=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            monitorRestore=null;
            try
            {
                if(closed || interactiveMove)return;
                if(FindScreen(target.DeviceName) is not { } available){HandleDisplayChanged();return;}
                PlaceOnMonitor(available,placement);
                FinishMonitorPlacement(available,save);
            }
            finally
            {
                // If the target vanished, HandleDisplayChanged may have queued another restore.
                if(monitorRestore is null)restoringMonitor=false;
            }
        }));
    }
    void FinishMonitorPlacement(Screen target,bool save)
    {
        rememberedScreen=target.DeviceName;rememberedWorkArea=target.WorkingArea;
        if(OverlayMonitorLayout.SameMonitor(target.DeviceName,settings.OverlayMonitor))
            CaptureMonitor(target);
        else
        {
            // Fallback screen is temporary. Keep the preferred display and its saved position intact.
            var bounds=NativeWindow.Bounds(this);settings.OverlayLeft=bounds.Left;settings.OverlayTop=bounds.Top;
        }
        if(save)owner.SaveOverlayMonitorPlacement(this);
    }
    void PlaceOnMonitor(Screen target,OverlayMonitorPlacement? placement)
    {
        changingMonitor=true;monitorMoveArea=target.WorkingArea;
        try
        {
            var area=target.WorkingArea;
            var bounds=NativeWindow.Bounds(this);
            NativeWindow.PlaceWithin(this,OverlayMonitorLayout.Restore(bounds.Width,bounds.Height,Box(area),placement,DefaultBottomInset()),area);
            EnsureVisibleBounds();
            // Desired appearance width is kept across small displays; the window itself fits the selected work area.
            Width=Math.Clamp(CurrentAppearance.Width,MinWidth,MaxWidth);
            UpdateLayout();
            bounds=NativeWindow.Bounds(this);
            NativeWindow.PlaceWithin(this,OverlayMonitorLayout.Restore(bounds.Width,bounds.Height,Box(area),placement,DefaultBottomInset()),area);
            RoundRegion();RefreshPopupPlacement();backdrop.Refresh();UpdateAdaptiveText();
        }
        finally{monitorMoveArea=null;changingMonitor=false;}
    }
}
