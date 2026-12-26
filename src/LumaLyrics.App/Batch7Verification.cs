using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyBatch7Async(string directory,Dictionary<string,object?> checks)
    {
        string? oldSource=settings.LibraryPath;bool online=settings.OnlineLookup,auto=settings.AutoPrefetchLibrary;
        var a=new Track("Own B7 first","Own artist","Own Album",10000);
        var b=a with{Title="Own B7 second"};var other=a with{Title="Own B7 outside",Album="Other album"};
        const string raw="[00:01]Own first line\n[00:04]Own second line\n[00:08]Own last line";
        var called=new ConcurrentQueue<Track>();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SettingsWindow? preferences=null;string theme=settings.UiTheme;
        try
        {
            settings.AutoPrefetchLibrary=false;settings.OnlineLookup=true;
            string fixtureDirectory=Path.Combine(coordinator.DataRoot,"batch7-fixture"); Directory.CreateDirectory(fixtureDirectory);
            string source=Path.Combine(fixtureDirectory,"Library.musicdb");
            WriteBatchLibrary(source,[a,b,other]);settings.LibraryPath=source;
            using(var repo=new LyricsRepository(Path.Combine(coordinator.DataRoot,"lyrics.db")))
            {
                var native=new AppleMusicLibraryReader().Read(source);repo.SyncLibrary(native);
                var member=native.Tracks.Single(t=>t.Track==other);
                repo.RecordLookupFailure(other,"Own missing",false,true,true,new(native.Path,member.PersistentId,other));
            }
            coordinator.WorkspaceOriginalProvider=new BatchPrefetchProvider(async (track,token)=>
            {
                called.Enqueue(track);started.TrySetResult();await release.Task.WaitAsync(token);
                return [new LyricsCandidate(123,track,raw,null,false)];
            });
            coordinator.SetTranslationVerificationSnapshot(a,1000);RefreshBackgroundTasks();UpdateLayout();
            checks["batch7.precacheButtonEnabled"]=AlbumPrecacheButton.IsEnabled;
            var before=TranslationJobExchange.ReadJobs(coordinator.DataRoot).Count;
            AlbumPrecacheButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(8));await WaitAsync(()=>BackgroundTaskBar.IsVisible && coordinator.WorkspaceBusy);
            checks["batch7.runningProgressAndButtonGuard"]=BackgroundTaskBar.IsVisible && !AlbumPrecacheButton.IsEnabled;
            Width=820;Height=640;UpdateLayout();
            var bounds=AlbumPrecacheButton.TransformToAncestor(this).TransformBounds(new Rect(AlbumPrecacheButton.RenderSize));
            checks["batch7.precacheButtonFits"]=bounds.Right<=ActualWidth+1;
            VisualVerification.Save(this,Path.Combine(directory,"batch7-playback-820.png"));
            release.TrySetResult();
            await WaitAsync(()=>!coordinator.WorkspaceBusy && !coordinator.AlbumPrecachePreparing);
            await WaitAsync(()=>!BackgroundTaskBar.IsVisible);
            checks["batch7.albumOnly"]=called.ToHashSet().SetEquals([a,b]) && !called.Contains(other);
            checks["batch7.noAgentJobs"]=TranslationJobExchange.ReadJobs(coordinator.DataRoot).Count==before;
            using(var repo=new LyricsRepository(Path.Combine(coordinator.DataRoot,"lyrics.db"),true))
            {checks["batch7.outsideIntact"]=repo.HasFailure(other) && repo.FindReadOnly(other) is null; checks["batch7.cachedAlbumOriginals"]=repo.FindReadOnly(a)?.Raw==raw && repo.FindReadOnly(b)?.Raw==raw;}
            preferences=new(coordinator,id=>SelectUiTheme(id,false)){Owner=this,Width=820,Height=640};
            preferences.Show();preferences.SelectLibrarySongs();var panel=preferences.Library.Songs;
            await panel.Reload(true);await WaitAsync(()=>panel.SongList.Items.Count==3);
            var firstRow=panel.SongList.Items.Cast<LibraryManagedSong>().Single(r=>r.Track==a);
            panel.SelectKeys([firstRow.Key]);panel.RetryFilter.SelectedIndex=1;panel.CoverFilter.SelectedIndex=1;
            checks["batch7.indexRetainsHiddenSelection"]=panel.SelectedSongs.Count==1 && panel.SelectedSongs[0].Key==firstRow.Key && panel.SongList.SelectedItems.Count==0;
            panel.SelectKeys([]);
            checks["batch7.filtersCombine"]=panel.SongList.Items.Count==1 && ((LibraryManagedSong)panel.SongList.Items[0]).Track==other;
            preferences.UpdateLayout();
            var row=(ListBoxItem)panel.SongList.ItemContainerGenerator.ContainerFromIndex(0);
            var menu=row.ContextMenu!;menu.PlacementTarget=row;menu.IsOpen=true;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var command=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Tag,"ResetSongRetry"));
            checks["batch7.resetMenuEnabled"]=command.IsEnabled;
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitAsync(()=>panel.SongList.Items.Count==0);
            checks["batch7.cooldownFilterRefresh"]=panel.SongList.Items.Count==0;
            panel.RetryFilter.SelectedIndex=0;await WaitAsync(()=>panel.SongList.Items.Count==3);
            using(var repo=new LyricsRepository(Path.Combine(coordinator.DataRoot,"lyrics.db"),true))checks["batch7.cooldownCleared"]=!repo.HasFailure(other);
            foreach(var t in AppThemes.All)
            {
                SelectUiTheme(t.Id,false);preferences.Width=640;preferences.Height=520;preferences.UpdateLayout();await Task.Delay(60);
                var filters=new[]{panel.OriginalFilter,panel.ChineseFilter,panel.CoverFilter,panel.RetryFilter};
                var selectionButtons=Descendants<Button>(panel).Where(b=>Equals(b.Content,UiText.T("全选当前筛选"))||Equals(b.Content,UiText.T("清空选择"))).ToArray();
                bool buttonsFit=selectionButtons.Length==2&&selectionButtons.All(b=>b.TransformToAncestor(panel).TransformBounds(new Rect(b.RenderSize)).Bottom<=panel.ActualHeight+1);
                panel.PreciseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);panel.PreciseContent.UpdateLayout();
                checks["batch7.filtersFit."+t.Id]=panel.PrecisePopup.IsOpen && filters.All(f=>f.IsVisible && f.ActualWidth>100 && f.TransformToAncestor(panel.PreciseContent).TransformBounds(new Rect(f.RenderSize)).Right<=panel.PreciseContent.ActualWidth+1) && panel.SongList.ActualHeight>=48 && buttonsFit;
                VisualVerification.Save(panel.PreciseContent,Path.Combine(directory,$"batch7-filter-popup-{t.Id}.png"));
                panel.PrecisePopup.IsOpen=false;
                VisualVerification.Save(preferences,Path.Combine(directory,$"batch7-filters-{t.Id}.png"));
            }
        }
        finally
        {
            release.TrySetResult();coordinator.PauseWorkspace();coordinator.WorkspaceOriginalProvider=null;preferences?.Close();
            settings.LibraryPath=oldSource;settings.OnlineLookup=online;settings.AutoPrefetchLibrary=auto;
            coordinator.SetTranslationVerificationSnapshot(null,0);SelectUiTheme(theme,false);
        }
        static async Task WaitAsync(Func<bool> condition)
        {
            var until=Environment.TickCount64+10000;
            while(!condition() && Environment.TickCount64<until)await Task.Delay(30);
            if(!condition())throw new TimeoutException("Batch 7 fixture did not reach the expected state.");
        }
    }
}
