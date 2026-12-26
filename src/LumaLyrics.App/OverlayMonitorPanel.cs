using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Screen=System.Windows.Forms.Screen;

namespace LumaLyrics.App;

public partial class MainWindow
{
    internal string? OverlayPreferredMonitor=>overlay.PreferredMonitor;
    internal string? OverlayCurrentMonitor=>overlay.CurrentMonitor;
    internal bool SelectOverlayMonitor(string id,bool reset=false)=>overlay.SelectMonitor(id,reset);
    internal void SaveOverlayMonitorPlacement(OverlayWindow source)
    {
        if(ReferenceEquals(source,overlay) && !quitting)coordinator.SaveSettings();
    }
}

internal sealed class OverlayMonitorPanel : StackPanel
{
    readonly Func<MainWindow?> getMain;
    readonly ComboBox monitors=new(){SelectedValuePath="Tag",MinWidth=140,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new(0,4,0,4)};
    readonly TextBlock status=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,4)};
    readonly Button move=new(){Padding=new(10,6,10,6),Margin=new(0,0,6,6)};
    readonly Button reset=new(){Padding=new(10,6,10,6),Margin=new(0,0,0,6)};
    bool subscribed;
    internal OverlayMonitorPanel(Func<MainWindow?> getMain)
    {
        this.getMain=getMain;Margin=new(0,8,0,8);
        var label=new TextBlock{Text=UiText.T("悬浮歌词显示器"),FontSize=12,FontWeight=FontWeights.SemiBold};
        Children.Add(label);AutomationProperties.SetName(monitors,label.Text);Children.Add(monitors);
        ThemeManager.Bind(status,TextBlock.ForegroundProperty,"MutedBrush");
        Children.Add(status);
        var actions=new WrapPanel();move.Content=UiText.T("移动到所选显示器");reset.Content=UiText.T("恢复所选显示器默认位置");
        actions.Children.Add(move);actions.Children.Add(reset);Children.Add(actions);
        var help=new TextBlock{Text=UiText.T("各显示器分别记忆位置。拔出首选显示器后暂时回退，重新接入时恢复。此处操作立即保存。"),TextWrapping=TextWrapping.Wrap,FontSize=11};
        ThemeManager.Bind(help,TextBlock.ForegroundProperty,"MutedBrush");Children.Add(help);
        move.Click+=(_,_)=>Apply(false);reset.Click+=(_,_)=>Apply(true);
        monitors.DropDownOpened+=(_,_)=>Refresh(keepSelection:true);
        monitors.SelectionChanged+=(_,_)=>move.IsEnabled=reset.IsEnabled=monitors.SelectedValue is string && getMain() is not null;
        Loaded+=(_,_)=>{Refresh(false);if(!subscribed){SystemEvents.DisplaySettingsChanged+=DisplayChanged;subscribed=true;}};
        Unloaded+=(_,_)=>{if(subscribed){SystemEvents.DisplaySettingsChanged-=DisplayChanged;subscribed=false;}};
    }
    static string NameFor(Screen screen)
    {
        string name=screen.DeviceName.Replace(@"\\.\","",StringComparison.Ordinal);
        return $"{name} · {screen.Bounds.Width}×{screen.Bounds.Height}"+(screen.Primary?" · "+UiText.T("主显示器"):"");
    }
    void DisplayChanged(object? sender,EventArgs e)
    {
        if(!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(()=>{if(subscribed)Refresh(true);}));
    }
    void Apply(bool resetPosition)
    {
        if(monitors.SelectedValue is string id)getMain()?.SelectOverlayMonitor(id,resetPosition);
        Refresh(false);
    }
    void Refresh(bool keepSelection)
    {
        var main=getMain();
        var previous=keepSelection?monitors.SelectedValue as string:null;
        var screens=Screen.AllScreens.OrderByDescending(s=>s.Primary).ThenBy(s=>s.DeviceName,StringComparer.OrdinalIgnoreCase).ToArray();
        var preferred=main?.OverlayPreferredMonitor;var active=main?.OverlayCurrentMonitor;
        bool missing=preferred is not null && !screens.Any(s=>string.Equals(s.DeviceName,preferred,StringComparison.OrdinalIgnoreCase));
        monitors.Items.Clear();
        foreach(var screen in screens)
            monitors.Items.Add(new ComboBoxItem{Tag=screen.DeviceName,Content=NameFor(screen)});
        var selection=screens.FirstOrDefault(s=>string.Equals(s.DeviceName,previous??preferred,StringComparison.OrdinalIgnoreCase))
            ??screens.FirstOrDefault(s=>string.Equals(s.DeviceName,active,StringComparison.OrdinalIgnoreCase))??screens.FirstOrDefault();
        monitors.SelectedValue=selection?.DeviceName;
        move.IsEnabled=reset.IsEnabled=selection is not null && main is not null;
        var current=screens.FirstOrDefault(s=>string.Equals(s.DeviceName,active,StringComparison.OrdinalIgnoreCase));
        status.Text=missing?UiText.T("首选显示器未连接，暂用可用显示器。"):
            current is not null?UiText.F($"当前显示器：{NameFor(current)}"):UiText.T("悬浮歌词尚未显示。");
    }
}
