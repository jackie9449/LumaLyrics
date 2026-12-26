using System.Windows;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    void RefreshAlbumControls()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(RefreshAlbumControls);return;}
        if(quitting)return;
        var track=coordinator.ActiveTrack;
        ManualTranslationSearchButton.IsEnabled=track!=null && coordinator.Document is {IsSynced:true,Instrumental:false};
        coordinator.TryGetAlbumSourcePreference(track,out var preference);
        AlbumPreferenceBar.Visibility=preference==null?Visibility.Collapsed:Visibility.Visible;
        AlbumPreferenceAction.Tag=preference?.AlbumKey;
        AlbumPreferenceText.Text=preference==null?"":AlbumSourceUi.Summary(preference);
        var runner=coordinator.AlbumApply;
        var pending=runner.PendingResume;
        AlbumResumeBar.Visibility=pending==null?Visibility.Collapsed:Visibility.Visible;
        if(pending!=null)
        {
            if(pending.Expired)
            {
                AlbumResumeText.Text=UiText.F($"上次整专辑任务已超过 24 小时并过期：{pending.Album}");
                AlbumResumeContinueAction.Visibility=Visibility.Collapsed;
                AlbumResumeDiscardAction.Content=UiText.T("关闭");
            }
            else
            {
                AlbumResumeText.Text=pending.Source is {} source
                    ? UiText.F($"检测到未完成的整专辑任务：{pending.Album}（{UiText.T(AlbumSourceInfo.DisplayName(source))}）")
                    : UiText.F($"检测到未完成的整专辑任务：{pending.Album}");
                AlbumResumeContinueAction.Visibility=Visibility.Visible;
                AlbumResumeContinueAction.IsEnabled=coordinator.Settings.OnlineLookup;
                AlbumResumeDiscardAction.Content=UiText.T("放弃");
            }
        }
        AlbumApplyProgressBar.Visibility=runner.Progress==null?Visibility.Collapsed:Visibility.Visible;
        if(runner.Progress is not {} progress)
        {
            AlbumApplyRetryAction.Visibility=Visibility.Collapsed;
            return;
        }
        if(progress.Running)
        {
            AlbumApplyProgressText.Text=progress.Failed>0
                ? UiText.F($"整专辑应用：{progress.Album} ({progress.Processed}/{progress.Total} · 暂时失败 {progress.Failed})")
                : UiText.F($"整专辑应用：{progress.Album} ({progress.Processed}/{progress.Total})");
        }
        else if(runner.WasStopped)
        {
            AlbumApplyProgressText.Text=UiText.F($"整专辑应用已停止：{progress.Album} ({progress.Processed}/{progress.Total})");
        }
        else
        {
            var parts=new List<string>{UiText.F($"成功 {progress.Updated}")};
            if(progress.SkippedProtected>0)parts.Add(UiText.F($"受保护跳过 {progress.SkippedProtected}"));
            if(progress.MissingOriginal>0)parts.Add(UiText.F($"无可用原词 {progress.MissingOriginal} 首"));
            if(progress.MissingTranslation>0)parts.Add(UiText.F($"无译文 {progress.MissingTranslation} 首"));
            if(progress.IncompatibleTranslation>0)parts.Add(UiText.F($"译文未通过校验 {progress.IncompatibleTranslation} 首"));
            if(progress.OtherNotFound>0)parts.Add(UiText.F($"未找到 {progress.OtherNotFound}"));
            if(progress.OtherMismatch>0)parts.Add(UiText.F($"匹配或质量未通过 {progress.OtherMismatch}"));
            if(progress.Instrumental>0)parts.Add(UiText.F($"确认纯音乐 {progress.Instrumental} 首"));
            if(progress.NotRequired>0)parts.Add(UiText.F($"无需处理 {progress.NotRequired} 首"));
            if(progress.SeedSkipped>0)parts.Add(UiText.F($"当前曲目已应用 {progress.SeedSkipped} 首"));
            if(progress.Failed>0)parts.Add(UiText.F($"暂时失败 {progress.Failed}"));
            var details=string.Join(" · ",parts);
            AlbumApplyProgressText.Text=UiText.F($"整专辑应用完成：{progress.Album} · {details}");
        }
        AlbumFraction.Value=runner.Fraction;
        AlbumApplyRetryAction.Visibility=runner.CanRetry?Visibility.Visible:Visibility.Collapsed;
        AlbumApplyRetryAction.IsEnabled=coordinator.Settings.OnlineLookup;
        AlbumApplyRetryAction.Content=UiText.T("重试失败");
        AlbumApplyProgressAction.Content=UiText.T(progress.Running?"停止":"关闭");
    }

    void SearchTranslationClicked(object sender,RoutedEventArgs e)
    {
        if(coordinator.ActiveTrack is {} track)new TranslationSearchWindow(coordinator,track){Owner=this}.ShowDialog();
    }

    async void ClearPreferenceClicked(object sender,RoutedEventArgs e)
    {
        if(AlbumPreferenceAction.Tag is string key)await AlbumSourceUi.Clear(coordinator,key,AlbumPreferenceAction);
    }

    void AlbumProgressClicked(object sender,RoutedEventArgs e)
    {
        if(coordinator.AlbumApply.CanStop)coordinator.AlbumApply.Stop();
        else coordinator.AlbumApply.Dismiss();
    }

    async void AlbumRetryClicked(object sender,RoutedEventArgs e)
    {
        AlbumApplyRetryAction.IsEnabled=false;
        try{await coordinator.RetryFailedAlbumApplyAsync();}
        catch(OperationCanceledException){}
        catch(Exception ex){if(IsLoaded)LocalizedMessageBox.Show(this,UiText.Status(ex.Message));}
        finally{RefreshAlbumControls();}
    }

    async void AlbumResumeContinueClicked(object sender,RoutedEventArgs e)
    {
        AlbumResumeContinueAction.IsEnabled=false;
        try{await coordinator.ConfirmPendingAlbumResumeAsync();}
        catch(OperationCanceledException){}
        catch(Exception ex){if(IsLoaded)LocalizedMessageBox.Show(this,UiText.Status(ex.Message));}
        finally{RefreshAlbumControls();}
    }

    void AlbumResumeDiscardClicked(object sender,RoutedEventArgs e)
    {
        coordinator.DiscardPendingAlbumResume();
        RefreshAlbumControls();
    }

    bool updatingMainTranslationToggle;

    void MainChineseTranslationToggled(object sender,RoutedEventArgs e)
    {
        if(!updatingMainTranslationToggle && coordinator is not null)
            coordinator.SetTranslationVisibility(MainChineseTranslationToggle.IsChecked==true);
    }

    void RefreshMainTranslationToggle()
    {
        updatingMainTranslationToggle=true;
        try{MainChineseTranslationToggle.IsChecked=settings.ShowChineseTranslation;}
        finally{updatingMainTranslationToggle=false;}
        MainChineseTranslationToggle.ToolTip=settings.ShowChineseTranslation?UiText.T("隐藏中文译文"):UiText.T("显示中文译文");
    }
}
