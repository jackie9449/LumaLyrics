using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

internal sealed partial class MusicLibraryView
{
    readonly Func<CancellationToken,Task<MusicQueueSnapshot>>? readQueue;
    readonly Func<MusicLibrarySong,CancellationToken,Task<LibraryPlayResult>>? insertNext;
    readonly Func<MusicQueueSelection,CancellationToken,Task<LibraryPlayResult>>? playQueue;
    readonly Func<MusicQueueMove,CancellationToken,Task<LibraryPlayResult>>? reorderQueue;
    readonly Button queueTab=new(){Content=UiText.T("播放列表"),Padding=new(14,8,14,8),Margin=new(0,0,6,0)};
    readonly DispatcherTimer queuePoll=new(){Interval=TimeSpan.FromSeconds(15)};
    readonly CancellationTokenSource queueLifetime=new();
    readonly RequestVersion queueVersions=new();
    CancellationTokenSource? queueReading;
    Task insertTail=Task.CompletedTask;
    FrameworkElement browseBody=null!,browseFilters=null!;
    PlaybackQueueView queuePanel=null!;
    bool showingQueue;
    Window? queueOwner;
    Action? invalidateSharedQueue;
    Func<bool>? sharedQueueBusy;
    bool QueueActive=>!disposed && showingQueue && IsVisible && (queueOwner is null || queueOwner.IsVisible && queueOwner.WindowState!=WindowState.Minimized);
    bool QueueBusy=>sharedQueueBusy?.Invoke()==true;
    internal bool IsQueueVisible=>showingQueue;
    internal PlaybackQueueView QueuePanel=>queuePanel;
    internal Task? ActiveQueueRefresh {get;private set;}
    void SetupQueueNavigation(Grid root,Grid heading,Grid filters,Grid body)
    {
        browseBody=body;browseFilters=filters;
        queuePanel=new(HideQueue,()=>{invalidateSharedQueue?.Invoke();ActiveQueueRefresh=RefreshQueueAsync();},play:playQueue,activate:activate,reorder:reorderQueue);Grid.SetRow(queuePanel,2);root.Children.Add(queuePanel);
        AppMotion.SetRevealOnChange(queuePanel,true);
        queuePanel.PlaybackStarting+=()=>{playing?.Cancel();requests.Next();queueReading?.Cancel();queueVersions.Next();ActiveQueueRefresh=null;queuePanel.CancelLoading();};queuePanel.PlaybackStarted+=task=>ActivePlayback=task;queuePanel.PlaybackCompleted+=RefreshVisibleQueue;
        if(readQueue is not null)
        {
            heading.Children.OfType<WrapPanel>().Single().Children.Insert(2,queueTab);
            AutomationProperties.SetName(queueTab,UiText.T("查看当前播放列表"));queueTab.Click+=(_,_)=>{if(showingQueue)HideQueue();else ShowQueue();};
        }
        queuePoll.Tick+=(_,_)=>{if(QueueActive && ActiveQueueRefresh?.IsCompleted!=false && insertTail.IsCompleted)ActiveQueueRefresh=RefreshQueueAsync();};
        IsVisibleChanged+=(_,_)=>QueueVisibilityChanged();
    }
    internal void ConfigureQueueSharing(Window owner,Action invalidate,Func<bool> busy)
    {
        queueOwner=owner;invalidateSharedQueue=invalidate;sharedQueueBusy=busy;
        owner.StateChanged+=QueueOwnerStateChanged;owner.IsVisibleChanged+=QueueOwnerVisibilityChanged;
    }
    void QueueOwnerStateChanged(object? sender,EventArgs e)=>QueueVisibilityChanged();
    void QueueOwnerVisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)=>QueueVisibilityChanged();
    void QueueVisibilityChanged()
    {
        if(disposed)return;
        if(QueueActive){queuePoll.Start();if(ActiveQueueRefresh?.IsCompleted!=false)ActiveQueueRefresh=RefreshQueueAsync();}
        else{queuePoll.Stop();CancelQueueRead();queuePanel.CancelLoading();}
    }
    void CancelQueueRead(){queueReading?.Cancel();queueVersions.Next();ActiveQueueRefresh=null;}
    internal void SharedQueueInvalidated(bool contextChanged)
    {
        if(disposed || invalidateSharedQueue is null)return;
        CancelQueueRead();
        if(contextChanged)queuePanel.Apply(MusicQueueSnapshot.Unavailable(UiText.T("连接 Apple Music 后显示播放列表")));
        if(QueueActive)
        {
            if(QueueBusy && !queuePanel.IsSelecting){queuePanel.WaitingForSelection();queuePoll.Interval=TimeSpan.FromMilliseconds(300);queuePoll.Start();}
            else RefreshVisibleQueue();
        }
    }
    internal void ShowQueue()
    {
        if(disposed || readQueue is null)return;showingQueue=true;UpdateQueueSurface();QueueVisibilityChanged();
    }
    internal void HideQueue()
    {
        if(!showingQueue)return;showingQueue=false;queuePoll.Stop();CancelQueueRead();queuePanel.CancelLoading();UpdateQueueSurface();Filter();
    }
    void UpdateQueueSurface()
    {
        browseBody.Visibility=browseFilters.Visibility=showingQueue?Visibility.Collapsed:Visibility.Visible;queuePanel.Visibility=showingQueue?Visibility.Visible:Visibility.Collapsed;
        queueTab.SetResourceReference(Control.BackgroundProperty,showingQueue?"AccentSoftBrush":"ControlBrush");queueTab.SetResourceReference(Control.ForegroundProperty,showingQueue?"AccentBrush":"MutedBrush");
        AppMotion.SetIsSelected(queueTab,showingQueue);
        if(showingQueue){count.Text=UiText.T("正在播放与接下来播放");playSelected.Visibility=Visibility.Collapsed;foreach(var tab in new[]{albumsTab,songsTab,playlistsTab}){AppMotion.SetIsSelected(tab,false);tab.SetResourceReference(Control.BackgroundProperty,"ControlBrush");tab.SetResourceReference(Control.ForegroundProperty,"MutedBrush");}}
    }
    async Task RefreshQueueAsync()
    {
        if(!QueueActive || readQueue is null || queuePanel.IsSelecting)return;
        if(QueueBusy || !insertTail.IsCompleted)
        {
            queuePanel.WaitingForSelection();queuePoll.Interval=TimeSpan.FromMilliseconds(300);queuePoll.Start();return;
        }
        queuePoll.Interval=TimeSpan.FromSeconds(15);
        queueReading?.Cancel();queueReading?.Dispose();queueReading=CancellationTokenSource.CreateLinkedTokenSource(queueLifetime.Token);var token=queueReading.Token;var version=queueVersions.Next();queuePanel.Loading();
        try
        {
            var snapshot=await readQueue(token);token.ThrowIfCancellationRequested();
            if(QueueActive && !QueueBusy && queueVersions.IsCurrent(version))queuePanel.Apply(snapshot);
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or TimeoutException)
        {if(QueueActive && !QueueBusy && queueVersions.IsCurrent(version))queuePanel.Apply(MusicQueueSnapshot.Unavailable(UiText.T("播放列表暂不可用，请稍后刷新。")));}
        finally{if(!disposed && queueVersions.IsCurrent(version)){if(QueueBusy){queuePanel.WaitingForSelection();queuePoll.Interval=TimeSpan.FromMilliseconds(300);}else queuePanel.CancelLoading();}}
    }
    void RefreshVisibleQueue(){if(QueueActive && ActiveQueueRefresh?.IsCompleted!=false && insertTail.IsCompleted)ActiveQueueRefresh=RefreshQueueAsync();}
    void BeginInsert(MusicRow row)
    {
        if(disposed || insertNext is null || !RequireNativePlayback())return;
        if(!row.Song.CanPlay){status.Text=UiText.T("这首歌的录音信息不完整，暂时无法插播。");return;}
        var request=requests.Next();status.Text=UiText.T("正在加入插播 · ")+row.Song.Title;
        // Every accepted click is retained. Cancelling earlier insertions would silently
        // lose tracks when several different songs are queued in quick succession.
        insertTail=InsertAfterAsync(insertTail,row.Song,request,nativePreferenceToken?.Invoke()??default);ActivePlayback=insertTail;
    }
    async Task InsertAfterAsync(Task previous,MusicLibrarySong song,long request,CancellationToken preferenceToken)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(queueLifetime.Token,preferenceToken);var token=linked.Token;
        try
        {
            await previous;token.ThrowIfCancellationRequested();var result=await insertNext!(song,token);
            if(!disposed && requests.IsCurrent(request)){status.Text=UiText.Status(result.Message);if(result.Confirmed && result.ActivateWindow)activate();}
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or TimeoutException)
        {if(!disposed && requests.IsCurrent(request))status.Text=UiText.T("插播失败，请确认 Apple Music 可用后重试。");}
        finally{if(!disposed && showingQueue)ActiveQueueRefresh=RefreshQueueAsync();}
    }
    void DisposeQueue(){if(queueOwner is not null){queueOwner.StateChanged-=QueueOwnerStateChanged;queueOwner.IsVisibleChanged-=QueueOwnerVisibilityChanged;queueOwner=null;}queuePoll.Stop();queueLifetime.Cancel();queueReading?.Cancel();queueReading?.Dispose();queueReading=null;queueLifetime.Dispose();queuePanel.Dispose();}
    static bool IsSongAction(DependencyObject? node)
    {
        while(node is not null){if(node is Button)return true;if(node is ListBoxItem)return false;node=VisualTreeHelper.GetParent(node);}return false;
    }
}
