using System.Runtime.CompilerServices;
using LumaLyrics.Infrastructure;
using LumaLyrics.Core;
namespace LumaLyrics.App;

internal sealed record LibraryPlayResult(bool Confirmed,string Message,bool ActivateWindow=true);

internal sealed partial class AppleMusicPlaybackBridge(PlaybackCoordinator coordinator,Action<string,object?>? trace=null,TimeSpan? confirmationDelay=null,AppLog? log=null,
    AppleMusicLibraryHandoff.DiagnosticStep? diagnosticStep=null)
{
    int pending;
    PlaybackCoordinator SharedQueueCoordinator=>coordinator;
    readonly object selectionGate=new();
    CancellationTokenSource? selecting;
    internal bool IsBusy=>Volatile.Read(ref pending)>0;
    internal event Action? HandoffCompleted;
    internal async Task<(LumaLyrics.Core.LyricsOcrObservation Observation,NativeLyricsCapture Capture)> CaptureLyricsReviewAsync(Track track,LyricsDocument original,bool image,CancellationToken token)
    {
        if(!coordinator.CanReviewNativeApple)throw new InvalidOperationException(UiText.T("原词校对仅支持已连接的 Apple Music。"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,coordinator.PlayerPreferenceToken);token=linked.Token;
        BeginHandoff();
        try
        {
            await coordinator.Source.RefreshAsync().WaitAsync(token);var before=coordinator.Source.Latest;
            if(before is null || !before.SessionId.Contains("AppleMusic",StringComparison.OrdinalIgnoreCase) || !MusicLibraryPlayback.IsRequestedRecording(track,before.Track))throw new InvalidOperationException(UiText.T("尚未确认 Apple Music 当前录音，请重新连接后重试。"));
            string language=LumaLyrics.Windows.LocalLyricsOcr.PreferredLanguage(original);
            if(image && !LumaLyrics.Windows.LocalLyricsOcr.Supports(language))throw new InvalidOperationException(UiText.F($"本机尚未安装 {language} 的 Windows OCR。可使用“原生文字参考”；也可在 Windows 语言选项中安装该语言的光学字符识别组件后重试。"));
            var capture=await AppleMusicLibraryHandoff.CaptureLyricsAsync(track,image,token,trace);
            var recognized=image?await LumaLyrics.Windows.LocalLyricsOcr.RecognizeAsync(capture.Image!,language,token):new LumaLyrics.Windows.LocalOcrResult("native-accessibility",capture.NativeLines);
            await coordinator.Source.RefreshAsync().WaitAsync(token);var after=coordinator.Source.Latest;
            if(after is null || !PlaybackSeeking.SameRecording(before,after) || !coordinator.CanReviewNativeApple || !MusicLibraryPlayback.IsRequestedRecording(track,after.Track) || coordinator.Document is not { } current || TranslationAlignment.Hash(current.Raw)!=TranslationAlignment.Hash(original.Raw))throw new InvalidOperationException(UiText.T("采集期间录音或原词已变化，本次校对未保存。"));
            if(recognized.Lines.Count==0)throw new InvalidOperationException(UiText.T("没有识别出可比较的文字，未保存空白记录。"));
            return (new(track,TranslationAlignment.Hash(original.Raw),capture.CapturedUtc,before.PositionMs,recognized.Language,capture.Bounds,recognized.Lines),capture);
        }
        catch(Exception ex) when(!token.IsCancellationRequested)
        {
            log?.Warn("AppleMusic",$"{nameof(CaptureLyricsReviewAsync)} failed ({ex.GetType().Name}).");
            throw;
        }
        finally{EndHandoff();}
    }
    internal async Task<MusicQueueSnapshot> ReadQueueAsync(CancellationToken token)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var queue=await AppleMusicLibraryHandoff.ReadQueueAsync(token,trace);
            diagnosticStep?.Invoke(nameof(ReadQueueAsync), queue.Available ? (queue.IsComplete ? "queueComplete" : "queuePartial") : "queueUnavailable", started, queue.Upcoming.Count);
            if(!token.IsCancellationRequested && (!queue.Available || !queue.IsComplete))
                log?.Warn("AppleMusic",queue.Available?"ReadQueueAsync returned a partial queue.":"ReadQueueAsync could not read the queue.");
            return queue;
        }
        catch(Exception ex) when(!token.IsCancellationRequested)
        {
            log?.Warn("AppleMusic",$"{nameof(ReadQueueAsync)} failed ({ex.GetType().Name}).");
            throw;
        }
    }
    internal Task<LibraryPlayResult> SeekAsync(PlaybackSnapshot expected,double target,bool nativeSeek,CancellationToken token)=>RunSelectionAsync(async (_,requestToken)=>
    {
        var result=await PlaybackSeeking.ExecuteAsync(expected,target,async readToken=>
        {
            await coordinator.Source.RefreshAsync().WaitAsync(readToken);return coordinator.Source.Latest;
        },(before,position,commandToken)=>before.CanSeek?coordinator.Source.SeekAsync(before,position,commandToken):AppleMusicLibraryHandoff.SeekControlAsync(before,()=>coordinator.Source.Latest,position,commandToken,trace),requestToken,nativeSeek && PlaybackSessions.IsApple(expected.SessionId));
        return new(result.Confirmed,result.Message,false);
    },token);
    internal Task<LibraryPlayResult> ReorderQueueAsync(MusicQueueMove move,CancellationToken token)=>RunSelectionAsync(async (context,requestToken)=>
    {
        await coordinator.Source.RefreshAsync().WaitAsync(requestToken);var before=coordinator.Source.Latest;
        if(before is null || !before.SessionId.Contains("AppleMusic",StringComparison.OrdinalIgnoreCase) || move.Snapshot.Current is null || !MusicLibraryPlayback.IsRequestedRecording(move.Snapshot.Current,before.Track))return new(false,UiText.T("尚未确认 Apple Music 当前播放状态，请重新连接后重试。"));
        var failure=await AppleMusicLibraryHandoff.ReorderQueueAsync(move,requestToken,context,trace);if(failure is not null)return new(false,failure);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(requestToken);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while(true)
            {
                var queue=await AppleMusicLibraryHandoff.ReadQueueAsync(timeout.Token,trace,context);await coordinator.Source.RefreshAsync().WaitAsync(timeout.Token);var current=coordinator.Source.Latest;
                if(MusicPlaybackQueue.ConfirmsMove(move,queue) && current is not null && PlaybackSeeking.SameRecording(before,current) && current.Status==before.Status && MusicLibraryPlayback.IsRequestedRecording(before.Track,current.Track))return new(true,UiText.T("已调整播放顺序，当前歌曲继续播放"));
                await Task.Delay(250,timeout.Token);
            }
        }
        catch(OperationCanceledException) when(!requestToken.IsCancellationRequested){}
        return new(false,UiText.T("已发送排序操作，尚未确认新顺序，请刷新播放列表查看。"));
    },token);
    async Task<LibraryPlayResult> RunSelectionAsync(Func<AppleMusicLibraryHandoff.HandoffContext,CancellationToken,Task<LibraryPlayResult>> action,CancellationToken token,[CallerMemberName] string operation="")
    {
        if(operation!=nameof(SeekAsync) && !coordinator.CanUseNativeApple)
            return NativeUnavailable();
        using var current=CancellationTokenSource.CreateLinkedTokenSource(token,coordinator.PlayerPreferenceToken);
        lock(selectionGate){selecting?.Cancel();selecting=current;}
        try{return await RunCommandAsync(context=>action(context,current.Token),current.Token,operation);}
        finally{lock(selectionGate){if(ReferenceEquals(selecting,current))selecting=null;}}
    }
    async Task<LibraryPlayResult> RunCommandAsync(Func<AppleMusicLibraryHandoff.HandoffContext,Task<LibraryPlayResult>> action,CancellationToken token,[CallerMemberName] string operation="")
    {
        BeginHandoff();var context=new AppleMusicLibraryHandoff.HandoffContext(operation, diagnosticStep);LibraryPlayResult? result=null;bool minimized=false;
        try
        {
            try
            {
                context.ReportStep("handoffStarted");
                result=await action(context);
            }
            finally
            {
                try
                {
                    minimized=await AppleMusicLibraryHandoff.CompleteHandoffWindowAsync(context,result?.Confirmed==true && !token.IsCancellationRequested,trace);
                    context.ReportStep(token.IsCancellationRequested ? "handoffCancelled" : result?.Confirmed == true ? "handoffConfirmed" : "handoffUnconfirmed");
                }
                finally{EndHandoff();}
            }
            token.ThrowIfCancellationRequested();
            if(!result.Confirmed)log?.Warn("AppleMusic",$"{operation} was not confirmed.");
            return result with{ActivateWindow=result.Confirmed && minimized};
        }
        catch(Exception ex) when(!token.IsCancellationRequested)
        {
            log?.Warn("AppleMusic",$"{operation} failed ({ex.GetType().Name}).");
            throw;
        }
    }
    static LibraryPlayResult NativeUnavailable()=>new(false,UiText.T("当前播放器不支持 Apple Music 原生操作，请先切换播放器。"),false);
    internal async Task<LibraryPlayResult> InsertNextAsync(MusicLibrarySong song,CancellationToken token)
    {
        if(!coordinator.CanUseNativeApple)return NativeUnavailable();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,coordinator.PlayerPreferenceToken);token=linked.Token;
        return await RunCommandAsync(async context=>
    {
        var before=await AppleMusicLibraryHandoff.ReadQueueAsync(token,trace,context);
        string? failure=await AppleMusicLibraryHandoff.InsertNextAsync(song,token,context,trace);
        if(failure is not null)return new(false,failure);
        using var confirmation=CancellationTokenSource.CreateLinkedTokenSource(token);confirmation.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while(true)
            {
                // The menu closes before the native manual-queue list finishes updating.
                // Retry reads only; never send the insertion a second time.
                await Task.Delay(250,confirmation.Token);var queue=await AppleMusicLibraryHandoff.ReadQueueAsync(confirmation.Token,trace,context);
                if(MusicPlaybackQueue.ConfirmsInsertion(song,before,queue))
                    return new(true,UiText.T("已插播 · ")+song.Title+UiText.T(" · 将在当前歌曲结束后播放"));
            }
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){}
        return new(false,UiText.T("已发送插播请求，暂未确认下一首。请刷新播放列表查看。"));
    },token);
    }
    internal Task<LibraryPlayResult> PlayAsync(MusicLibrarySong song,CancellationToken token)=>RunSelectionAsync(async (context,requestToken)=>
    {
        string? failure=await AppleMusicLibraryHandoff.SelectAsync(song,requestToken,context,trace);
        if(failure is not null)return new(false,failure);
        return await ConfirmAsync(track=>MusicLibraryPlayback.IsRequestedRecording(song.Track,track),UiText.T("正在播放 · ")+song.Title,requestToken,context);
    },token);
    internal Task<LibraryPlayResult> PlayAlbumAsync(MusicAlbum album,CancellationToken token)=>RunSelectionAsync(async (context,requestToken)=>
    {
        var selection=await AppleMusicLibraryHandoff.SelectAlbumAsync(album,requestToken,context,trace);
        if(selection.Failure is not null)return new(false,selection.Failure);
        if(selection.FirstTrack is not { } first)return new(false,UiText.T("尚无法确认 Apple Music 的专辑首曲，当前歌词继续跟随实际播放。"));
        return await ConfirmAsync(track=>MusicLibraryPlayback.IsRequestedRecording(first,track),UiText.T("正在播放专辑 · ")+album.Title,requestToken,context);
    },token);
    internal Task<LibraryPlayResult> PlayPlaylistAsync(MusicPlaylist playlist,CancellationToken token)=>PlayPlaylistSelectionAsync(new(playlist),token);
    internal Task<LibraryPlayResult> PlayPlaylistSelectionAsync(MusicPlaylistSelection request,CancellationToken token)=>RunSelectionAsync(async (context,requestToken)=>
    {
        if(!MusicPlaylistContinuation.CanSelect(request))return new(false,UiText.T("歌单位置或播放设置已失效，请刷新后重试。"));
        var selection=await AppleMusicLibraryHandoff.SelectPlaylistAsync(request,requestToken,context,trace);
        if(selection.Failure is not null)return new(false,selection.Failure);
        if(selection.Modes is not { } modes)return new(false,UiText.T("尚未确认 Apple Music 的播放顺序。"));
        string message=request.Index is { } index?UiText.T("从所选歌曲继续 · ")+request.Playlist.Songs[index].Title:UiText.T("正在播放歌单 · ")+request.Playlist.Name;
        var playback=await ConfirmAsync(track=>MusicPlaylistContinuation.MatchesCurrent(request,modes,track),message,requestToken,context);
        if(!playback.Confirmed)return playback;
        using var confirmation=CancellationTokenSource.CreateLinkedTokenSource(requestToken);confirmation.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while(true)
            {
                var queue=await AppleMusicLibraryHandoff.ReadQueueAsync(confirmation.Token,trace,context);
                var actualModes=await AppleMusicLibraryHandoff.ReadPlaylistModesAsync(confirmation.Token,context);
                await coordinator.Source.RefreshAsync().WaitAsync(confirmation.Token);var actual=coordinator.Source.Latest;
                if(actualModes==modes && MusicPlaylistContinuation.Confirms(request,actualModes,queue) && actual is {Status:PlayState.Playing} && PlaybackSessions.IsApple(actual.SessionId) && actual.CapturedUtc>=queue.CapturedUtc
                    && MusicPlaylistContinuation.MatchesCurrent(request,actualModes,actual.Track))return playback;
                await Task.Delay(250,confirmation.Token);
            }
        }
        catch(OperationCanceledException) when(!requestToken.IsCancellationRequested){}
        return new(false,UiText.T("已发送原生歌单播放请求，尚未确认所选位置、播放设置与后续队列，请在 Apple Music 查看。"));
    },token);
    internal Task<LibraryPlayResult> PlayQueueAsync(MusicQueueSelection selection,CancellationToken token)=>RunSelectionAsync(async (context,requestToken)=>
    {
        string? failure=await AppleMusicLibraryHandoff.SelectQueueAsync(selection,requestToken,context,trace);
        if(failure is not null)return new(false,failure);
        var track=selection.Snapshot.Upcoming[selection.Index].Track;
        var playback=await ConfirmAsync(actual=>MusicLibraryPlayback.IsRequestedRecording(track,actual),UiText.T("正在播放 · ")+track.Title,requestToken,context);
        if(!playback.Confirmed)return playback;
        using var confirmation=CancellationTokenSource.CreateLinkedTokenSource(requestToken);confirmation.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while(true)
            {
                var after=await AppleMusicLibraryHandoff.ReadQueueAsync(confirmation.Token,trace,context);
                if(MusicPlaybackQueue.ConfirmsJump(selection,after))return playback;
                await Task.Delay(250,confirmation.Token);
            }
        }
        catch(OperationCanceledException) when(!requestToken.IsCancellationRequested){}
        return new(false,UiText.T("已发送队列跳转请求，尚未确认目标位置。请刷新播放列表查看。"));
    },token);
    async Task<LibraryPlayResult> ConfirmAsync(Func<Track,bool> matches,string message,CancellationToken token,AppleMusicLibraryHandoff.HandoffContext context)
    {
        var issued=DateTimeOffset.UtcNow;bool delayed=false;
        async Task<PlaybackSnapshot?> Read(CancellationToken readToken)
        {
            // Only the explicit private verifier supplies this artificial latency.
            if(!delayed && confirmationDelay is { } latency && latency>TimeSpan.Zero)
            {
                delayed=true;trace?.Invoke("confirmationDelayStarted",new{milliseconds=latency.TotalMilliseconds});
                await Task.Delay(latency/2,readToken);
                trace?.Invoke("confirmationStillPending",new{minimized=AppleMusicLibraryHandoff.HandoffWindowMinimized(context),actual=coordinator.Source.Latest});
                await Task.Delay(latency/2,readToken);
            }
            // Automatic selection already prioritizes Apple Music. Never rewrite an
            // explicit player preference or accept a different player's same-titled song.
            readToken.ThrowIfCancellationRequested();
            await coordinator.Source.RefreshAsync().WaitAsync(readToken);
            var actual=coordinator.Source.Latest;
            return actual is not null && PlaybackSessions.IsApple(actual.SessionId) && coordinator.CanUseNativeApple?actual:null;
        }
        bool confirmed=await MusicPlaybackConfirmation.WaitAsync(Read,matches,issued,token);
        context.ReportStep(confirmed ? "playbackConfirmed" : "playbackUnconfirmed");
        trace?.Invoke("playbackConfirmation",new{confirmed,elapsed=(DateTimeOffset.UtcNow-issued).TotalSeconds});
        return confirmed?new(true,message):new(false,UiText.T("已等待 Apple Music 确认播放，但尚未收到所选录音的有效状态。当前歌词继续跟随实际播放，可稍后重试。"));
    }
}
