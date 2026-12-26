using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyBatch9PlayersAsync(string directory,Dictionary<string,object?> checks)
    {
        const string generic="Fixture.GenericMusic";
        string? oldPreference=settings.PreferredSession;
        bool oldLookup=settings.OnlineLookup;
        SettingsWindow? window=null;
        LyricsReviewWindow? review=null;
        var track=new Track("Original session fixture","Fixture artist","Fixture album",60000);
        var now=DateTimeOffset.UtcNow;
        var snapshot=new PlaybackSnapshot(generic,101,1,track,PlayState.Playing,1,4000,now,now,Stopwatch.GetTimestamp(),PositionQuality.Estimated,
            CanPlay:false,CanPause:true,CanNext:false,CanPrevious:true,CanSeek:false);
        async Task Settle(){await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(100);UpdateLayout();window?.UpdateLayout();}
        try
        {
            settings.OnlineLookup=false;
            var options=PlayerSessionsPanel.Options(["AppleMusic.fixture","Fixture.Other"],generic,null);
            checks["players.uniqueOptionsAndPinnedMissing"]=options.Count==4 && options[0].Id is null && options.Single(o=>o.Id==generic).Connected==false;
            checks["players.policyAutoApple"]=PlaybackSessions.Choose(["AppleMusic.fixture",generic],null,generic,null)=="AppleMusic.fixture";
            checks["players.policyAutoFallback"]=PlaybackSessions.Choose([generic,"Fixture.Other"],null,generic,null)==generic;
            checks["players.policyMissingPinNoRedirect"]=PlaybackSessions.Choose(["AppleMusic.fixture"],generic,"AppleMusic.fixture",null) is null;
            await coordinator.SelectPlayerAsync(generic);
            checks["players.pinPersisted"]=store.Load().PreferredSession==generic&&coordinator.Source.PreferredId==generic && coordinator.Source.SelectedId is null;
            window=new SettingsWindow(coordinator,id=>SelectUiTheme(id,false)){Owner=this,Width=820,Height=640};
            window.Show();window.SelectGeneralTab();await Settle();
            var panel=Descendants<PlayerSessionsPanel>(window).Single();
            checks["players.generalActualPanel"]=panel.IsVisible && panel.Selector.SelectedItem is PlayerSessionsPanel.Option {Id:generic,Connected:false} && panel.Status.Text.Contains(generic);
            checks["players.disconnectedNoTransport"]=!vm.CanPlay&&!vm.CanPrevious&&!vm.CanNext&&!vm.CanSeek&&!coordinator.CanUseNativeApple;
            coordinator.QueuePlayerVerificationSnapshot(snapshot with{SessionId="AppleMusic.fixture"});await Settle();
            checks["players.staleDispatcherSnapshotRejected"]=coordinator.Snapshot is null&&!vm.CanPlay;
            panel.BringIntoView();await Settle();VisualVerification.Save(window,Path.Combine(directory,"players-pinned-disconnected.png"));
            coordinator.SetPlayerVerificationSnapshot(snapshot);await Settle();
            checks["players.genericGsmTcControls"]=vm.CanPlay&&vm.CanPrevious&&!vm.CanNext&&!vm.CanSeek&&vm.IsPlaying;
            checks["players.genericLabelAndLimits"]=vm.Status.Contains(generic)&&panel.Status.Text.Contains(generic)&&panel.Capabilities.Text.Contains(UiText.T("此播放器不提供 Apple Music 原生队列、资料库播放或原词校对。")) && panel.Capabilities.Text.Contains(UiText.T("上一首"))&&!panel.Capabilities.Text.Contains(UiText.T("下一首"));
            checks["players.nativeUnavailable"]=!coordinator.CanUseNativeApple&&!coordinator.CanReviewNativeApple;
            var result=await playbackBridge.PlayAsync(new MusicLibrarySong("fixture","player-test",track),CancellationToken.None);
            checks["players.libraryNativeBlocked"]=!result.Confirmed && !result.ActivateWindow && result.Message==UiText.T("当前播放器不支持 Apple Music 原生操作，请先切换播放器。");
            bool captureInvoked=false;
            review=new LyricsReviewWindow(coordinator,(_,_,_,_)=>{captureInvoked=true;throw new InvalidOperationException("Native review was called");}){Owner=this};
            review.Show();await review.CaptureAsync(false);await Settle();
            checks["players.nativeReviewBlocked"]=!captureInvoked && review.Status==UiText.T("原词校对仅支持已连接的 Apple Music。");
            review.Close();review=null;
            panel.BringIntoView();await Settle();VisualVerification.Save(window,Path.Combine(directory,"players-generic-capability.png"));
            panel.Selector.SelectedIndex=0;await panel.ApplyAsync();await Settle();
            checks["players.autoChoicePersists"]=store.Load().PreferredSession is null && coordinator.Source.PreferredId is null && coordinator.Snapshot is null && panel.Selector.SelectedItem is PlayerSessionsPanel.Option{Id:null};
            checks["players.autoRestoresApplePath"]=coordinator.CanUseNativeApple&&!coordinator.CanReviewNativeApple;
        }
        finally
        {
            review?.Close();window?.Close();coordinator.SetPlayerVerificationSnapshot(null);await coordinator.SelectPlayerAsync(oldPreference);settings.OnlineLookup=oldLookup;
        }
    }
}

public sealed partial class PlaybackCoordinator
{
    internal void QueuePlayerVerificationSnapshot(PlaybackSnapshot snapshot)
    {
        if(!Environment.GetCommandLineArgs().Contains("--verify-ui"))throw new InvalidOperationException("Player fixtures require isolated UI verification.");
        QueueSnapshot(snapshot);
    }
    internal void SetPlayerVerificationSnapshot(PlaybackSnapshot? snapshot)
    {
        if(!Environment.GetCommandLineArgs().Contains("--verify-ui"))throw new InvalidOperationException("Player fixtures require isolated UI verification.");
        Snapshot=snapshot;clock.Update(snapshot);Updated?.Invoke();
    }
}
