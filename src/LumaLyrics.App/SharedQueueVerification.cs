using System.Windows;
using System.Windows.Controls;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifySharedQueueAsync(Dictionary<string,object?> checks)
    {
        using var shared=new SharedQueueSnapshots();
        var track=new Track("原创当前","浮光工作室","自作示例",180000);
        var repeated=new Track("原创待播","浮光工作室","自作示例",200000);
        var other=new Track("海面","浮光工作室","自作示例",220000);
        MusicQueueSnapshot Snapshot(string title)=>new(track,[new(repeated,Inserted:true),new(other with{Title=title}),new(repeated)],true,true,DateTimeOffset.UtcNow,"原创实际队列");
        string context="apple-fixture-0";bool busy=false;
        int reads=0;CancellationToken native=default;
        TaskCompletionSource<MusicQueueSnapshot> pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<MusicQueueSnapshot> Read(CancellationToken token)=>shared.ReadAsync(context,nativeToken=>{reads++;native=nativeToken;return pending.Task;},token);
        var songs=new[]{new MusicLibrarySong("fixture","1",track),new MusicLibrarySong("fixture","2",repeated),new MusicLibrarySong("fixture","3",other)};
        Task<MusicLibraryResult> Library(CancellationToken _)=>Task.FromResult(new MusicLibraryResult(songs,""));
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new(){Width=new(300)});grid.ColumnDefinitions.Add(new());
        var host=new Border();grid.Children.Add(host);
        var window=new Window{Owner=this,Title="双队列共享回归",Width=1120,Height=700,ShowInTaskbar=false,Content=grid};
        using var sidebar=new PlaybackQueueSidebar(window,host,Read,Library,()=>{},()=>busy,invalidateShared:shared.Invalidate);
        host.Child=sidebar.View;
        using var browser=new MusicLibraryView(Library,(_,_)=>Task.FromResult(new LibraryPlayResult(true,"原创播放")),()=>{},()=>{},()=>{},vm,()=>{},()=>{},()=>{},readQueue:Read);
        browser.ConfigureQueueSharing(window,shared.Invalidate,()=>busy);Grid.SetColumn(browser,1);grid.Children.Add(browser);
        try
        {
            window.Show();await browser.EnsureLoadedAsync();browser.ShowQueue();sidebar.Enable();
            var left=sidebar.ActiveRefresh!;var right=browser.ActiveQueueRefresh!;
            checks["sharedQueue.twoReadersCoalesced"]=reads==1 && !left.IsCompleted && !right.IsCompleted;
            pending.SetResult(Snapshot("海面"));await Task.WhenAll(left,right);window.UpdateLayout();
            checks["sharedQueue.sameActualSnapshot"]=ReferenceEquals(sidebar.View.Snapshot,browser.QueuePanel.Snapshot);
            checks["sharedQueue.duplicateOccurrencesRemainInBothViews"]=sidebar.View.Snapshot?.Upcoming.Count==3 && browser.QueuePanel.UpcomingList.Items.Cast<PlaybackQueueView.QueueRow>().Select(r=>r.Title).SequenceEqual(new[]{"原创待播","海面","原创待播"});
            host.Visibility=Visibility.Collapsed;browser.HideQueue();host.Visibility=Visibility.Visible;await sidebar.ActiveRefresh!;
            browser.ShowQueue();await browser.ActiveQueueRefresh!;
            checks["sharedQueue.quickReentryUsesSharedCache"]=reads==1 && ReferenceEquals(sidebar.View.Snapshot,browser.QueuePanel.Snapshot);
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var button=browser.QueuePanel.RefreshButton;button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            pending.SetResult(Snapshot("真实刷新"));await browser.ActiveQueueRefresh!;await sidebar.RefreshAsync();
            checks["sharedQueue.explicitRefreshInvalidatesCache"]=reads==2 && ReferenceEquals(sidebar.View.Snapshot,browser.QueuePanel.Snapshot) && sidebar.View.Snapshot?.Upcoming[1].Track.Title=="真实刷新";

            shared.Invalidate();pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            left=sidebar.RefreshAsync();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));right=browser.ActiveQueueRefresh!;
            // The explicit refresh above intentionally retires the old shared
            // flight. Rejoin without forcing another manual refresh.
            await left;
            left=sidebar.RefreshAsync();
            var capturedNative=native;
            host.Visibility=Visibility.Collapsed;await left;
            checks["sharedQueue.leavingSidebarKeepsLibraryReadAlive"]=!capturedNative.IsCancellationRequested && !right.IsCompleted;
            pending.SetResult(Snapshot("另一页"));await right;
            checks["sharedQueue.remainingViewReceivesResult"]=browser.QueuePanel.Snapshot?.Upcoming[1].Track.Title=="另一页";

            // Handoff: old native reads that ignore their token may finish, but
            // not populate either queue. No passive provider runs while busy.
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));var old=browser.ActiveQueueRefresh!;var oldPending=pending;
            busy=true;shared.Invalidate();sidebar.SharedQueueInvalidated(false);browser.SharedQueueInvalidated(false);await old;
            int before=reads;await Task.Delay(350);
            checks["sharedQueue.handoffDefersPassiveReads"]=reads==before;
            busy=false;context="apple-fixture-1";shared.ObserveContext(context);pending=new(TaskCreationOptions.RunContinuationsAsynchronously);browser.SharedQueueInvalidated(true);
            var newest=browser.ActiveQueueRefresh!;pending.SetResult(Snapshot("新会话"));await newest;
            oldPending.SetResult(Snapshot("过期"));await Task.Delay(30);
            checks["sharedQueue.lateOldContextCannotPublish"]=browser.QueuePanel.Snapshot?.Upcoming[1].Track.Title=="新会话";
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));var minimizing=browser.ActiveQueueRefresh!;capturedNative=native;window.WindowState=WindowState.Minimized;await minimizing;
            checks["sharedQueue.minimizationStopsLastConsumer"]=capturedNative.IsCancellationRequested;
            pending.SetResult(Snapshot("关闭"));
        }
        finally{browser.Dispose();sidebar.Dispose();window.Close();}
    }
}
