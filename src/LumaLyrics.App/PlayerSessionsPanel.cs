using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LumaLyrics.Core;

namespace LumaLyrics.App;

/// <summary>Settings and diagnostics use the same exact-ID player selection and status.</summary>
internal sealed class PlayerSessionsPanel : StackPanel
{
    readonly PlaybackCoordinator coordinator;
    readonly ComboBox selector=new(){Margin=new(0,0,0,8),HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,LineHeight=20,Margin=new(0,4,0,6)};
    readonly TextBlock capabilities=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,LineHeight=19,Margin=new(0,0,0,5)};
    readonly Button apply,reconnect;
    bool listening,applying;
    string?[] options=[];
    internal ComboBox Selector=>selector;
    internal TextBlock Status=>status;
    internal TextBlock Capabilities=>capabilities;
    internal Button ApplyButton=>apply;
    internal sealed record Option(string? Id,bool Connected)
    {
        public override string ToString()=>Id is null?UiText.T("自动（优先 Apple Music）"):PlayerLabel(Id)+(Connected?"":UiText.T("（未连接）"));
    }
    internal static string PlayerLabel(string id)=>PlaybackSessions.IsApple(id)?"Apple Music · "+id:id;
    internal PlayerSessionsPanel(PlaybackCoordinator coordinator)
    {
        this.coordinator=coordinator;Margin=new(0,0,0,16);
        var heading=new TextBlock{Text=UiText.T("播放器管理"),Margin=new(0,0,0,8)};heading.SetResourceReference(StyleProperty,"AppSectionTitle");Children.Add(heading);
        var hint=new TextBlock{Text=UiText.T("自动模式优先 Apple Music；否则跟随 Windows 当前媒体会话。固定播放器退出后保持等待，不会把控制发送给其他播放器。"),TextWrapping=TextWrapping.Wrap,FontSize=12,LineHeight=20,Margin=new(0,0,0,8)};
        ThemeManager.Bind(hint,TextBlock.ForegroundProperty,"MutedBrush");Children.Add(hint);
        AutomationProperties.SetName(selector,UiText.T("播放器来源"));Children.Add(selector);
        var actions=new WrapPanel();Children.Add(actions);
        apply=DialogUi.Button(actions,UiText.T("使用所选来源"),()=>_=ApplyAsync());apply.SetResourceReference(StyleProperty,"PrimaryButton");
        reconnect=DialogUi.Button(actions,UiText.T("重新连接"),()=>_=ReconnectAsync());
        ThemeManager.Bind(status,TextBlock.ForegroundProperty,"TextBrush");Children.Add(status);
        ThemeManager.Bind(capabilities,TextBlock.ForegroundProperty,"MutedBrush");Children.Add(capabilities);
        Loaded+=(_,_)=>Attach();Unloaded+=(_,_)=>Detach();
        Refresh(resetChoice:true);
    }
    void Attach()
    {
        if(listening)return;listening=true;coordinator.Updated+=RefreshStatus;coordinator.Source.SessionsUpdated+=SessionsChanged;Refresh(true);
    }
    void Detach()
    {
        if(!listening)return;listening=false;coordinator.Updated-=RefreshStatus;coordinator.Source.SessionsUpdated-=SessionsChanged;
    }
    void SessionsChanged()=>Dispatcher.BeginInvoke(()=>{if(listening)Refresh(false);});
    void RefreshStatus(){if(listening)Refresh(false);}
    void Refresh(bool resetChoice)
    {
        string? pref=PlaybackSessions.NormalizePreference(coordinator.Settings.PreferredSession);
        string? selected=resetChoice?pref:(selector.SelectedItem as Option)?.Id;
        var ids=coordinator.Source.SessionIds;
        var values=Options(ids,pref,selected);
        // Replace item collection only when membership changes, not on every media tick.
        var newIds=values.Select(o=>o.Id).ToArray();
        if(!options.SequenceEqual(newIds) || selector.Items.Cast<Option>().Where(o=>o.Id is not null).Any(o=>o.Connected!=ids.Contains(o.Id!,StringComparer.Ordinal)))
        {
            options=newIds;selector.ItemsSource=values;
            selector.SelectedItem=values.FirstOrDefault(o=>o.Id==selected)??values[0];
        }
        else if(resetChoice)selector.SelectedItem=selector.Items.Cast<Option>().FirstOrDefault(o=>o.Id==selected);
        var snapshot=coordinator.Snapshot;
        status.Text=snapshot is not null?UiText.T("当前播放器")+ "： "+PlayerLabel(snapshot.SessionId):
            pref is not null?UiText.T("等待固定播放器")+ "： "+PlayerLabel(pref):UiText.T("等待可用播放器");
        capabilities.Text=CapabilityText(snapshot,pref);
    }
    internal static IReadOnlyList<Option> Options(IReadOnlyList<string> ids,string? preferred,string? draft)
    {
        var rows=new List<Option>{new(null,true)};
        foreach(string id in ids.Cast<string?>().Append(preferred).Append(draft).OfType<string>().Where(id=>!string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            rows.Add(new(id,ids.Contains(id,StringComparer.Ordinal)));
        return rows;
    }
    internal static string CapabilityText(PlaybackSnapshot? snapshot,string? preferred)
    {
        if(snapshot is null)return UiText.T("连接后按播放器实际提供的控制能力启用按钮。");
        var list=new List<string>();
        if(snapshot.CanPlay)list.Add(UiText.T("播放"));
        if(snapshot.CanPause)list.Add(UiText.T("暂停"));
        if(snapshot.CanPrevious)list.Add(UiText.T("上一首"));
        if(snapshot.CanNext)list.Add(UiText.T("下一首"));
        if(PlaybackSeeking.Available(snapshot))list.Add(UiText.T("进度跳转"));
        var transport=list.Count>0?string.Join(" · ",list):UiText.T("仅媒体信息");
        var native=PlaybackSessions.IsApple(snapshot.SessionId)&&PlaybackSessions.NativeAppleAllowed(preferred,snapshot.SessionId)?
            UiText.T("Apple Music 原生功能需通过本机核验。"):UiText.T("此播放器不提供 Apple Music 原生队列、资料库播放或原词校对。");
        return UiText.T("系统媒体能力")+"： "+transport+"\n"+native;
    }
    internal async Task ApplyAsync()
    {
        if(applying || selector.SelectedItem is not Option option)return;
        applying=true;apply.IsEnabled=reconnect.IsEnabled=false;
        string? failure=null;
        try{await coordinator.SelectPlayerAsync(option.Id);}
        catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException)
        {failure=UiText.T("未能保存播放器选择，已保留原设置。");}
        finally{applying=false;apply.IsEnabled=reconnect.IsEnabled=true;if(listening){Refresh(true);if(failure is not null)status.Text=failure;}}
    }
    async Task ReconnectAsync()
    {
        if(applying)return;
        applying=true;apply.IsEnabled=reconnect.IsEnabled=false;
        try{await coordinator.ReconnectAsync();}
        finally{applying=false;apply.IsEnabled=reconnect.IsEnabled=true;if(listening)Refresh(false);}
    }
}
