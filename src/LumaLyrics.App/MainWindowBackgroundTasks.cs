using System.Windows;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    sealed record TaskStatus(string Name,string Detail,double? Fraction);
    static double? TaskRatio(int processed,int total)=>total>0?Math.Clamp((double)processed/total,0,1):null;
    void RefreshBackgroundTasks()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(RefreshBackgroundTasks);return;}
        if(quitting)return;
        var tasks=new List<TaskStatus>();
        var lib=coordinator.LibraryStatus;var art=coordinator.ArtworkStatus;var tr=coordinator.TranslationProgress;
        if(lib.Running)tasks.Add(new(UiText.T("后台原词预缓存"),UiText.Status(lib.ToString()),TaskRatio(lib.Total-lib.Pending,lib.Total)));
        if(art.Running)tasks.Add(new(UiText.T("后台封面预缓存"),UiText.Status(art.ToString()),TaskRatio(art.Cached+art.Unavailable+art.Errors,art.Total)));
        if(tr.Running)tasks.Add(new(UiText.T("后台译文准备"),UiText.Status(tr.ToString()),TaskRatio(tr.Total-tr.Pending,tr.Total)));
        if(coordinator.WorkspaceBusy || coordinator.AlbumPrecachePreparing)
            tasks.Add(new(UiText.T("选定歌曲准备"),UiText.Status(coordinator.AlbumPrecachePreparing?"正在确认当前专辑…":coordinator.WorkspaceMessage),coordinator.AlbumPrecachePreparing?null:TaskRatio(coordinator.WorkspaceHandledCount,coordinator.WorkspaceTotalCount)));
        if(coordinator.AlbumApply.Progress is {Running:true} album)tasks.Add(new(UiText.T("整专辑来源应用"),UiText.Status(AlbumApplyProgressText.Text),TaskRatio(album.Completed,album.Total)));
        if(coordinator.OfflineBusy)
        {
            var p=coordinator.OfflineProgress;
            tasks.Add(new(UiText.T("离线机翻"),UiText.Status(coordinator.OfflineMessage),p is null?null:TaskRatio(p.Total-p.Pending,p.Total)));
        }
        BackgroundTaskBar.Visibility=tasks.Count>0?Visibility.Visible:Visibility.Collapsed;
        var one=tasks.Count==1?tasks[0]:null;
        BackgroundTaskText.Text=one is not null?one.Name+(one.Fraction is {} fraction? $" {fraction:P0}":" · "+one.Detail.Split('\n')[0]):UiText.F($"{tasks.Count} 项后台任务 · {string.Join(" / ",tasks.Select(t=>t.Name))}");
        BackgroundTaskBar.ToolTip=string.Join("\n\n",tasks.Select(t=>t.Name+"\n"+t.Detail));
        BackgroundTaskFraction.IsIndeterminate=tasks.Count>0&&one?.Fraction is null;
        BackgroundTaskFraction.Value=one?.Fraction??0;
        AlbumPrecacheButton.IsEnabled=coordinator.ActiveTrack is {Album.Length:>0} && settings.OnlineLookup && !coordinator.WorkspaceBusy && !coordinator.AlbumPrecachePreparing;
    }
    async void AlbumPrecacheClicked(object sender,RoutedEventArgs e)
    {
        AlbumPrecacheButton.IsEnabled=false;
        try{await coordinator.PrecacheCurrentAlbumAsync();}
        catch(OperationCanceledException){}
        catch(Exception ex){if(IsLoaded)LocalizedMessageBox.Show(this,UiText.Status(ex.Message));}
        finally{RefreshBackgroundTasks();}
    }
}
