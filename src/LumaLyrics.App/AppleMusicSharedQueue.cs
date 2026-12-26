using LumaLyrics.Infrastructure;
using LumaLyrics.Core;
namespace LumaLyrics.App;

internal sealed partial class AppleMusicPlaybackBridge
{
    readonly SharedQueueSnapshots sharedQueue=new();
    internal event Action? HandoffStarting;

    static string SharedQueueContext(string? selected,PlaybackSnapshot? latest,bool nativeApple)
        =>$"{selected}|{latest?.SessionId}|{latest?.Generation}|{latest?.Revision}|{latest?.Track.Fingerprint}|{nativeApple}";
    string SharedQueueContext()=>SharedQueueContext(SharedQueueCoordinator.Source.SelectedId,SharedQueueCoordinator.Source.Latest,SharedQueueCoordinator.CanUseNativeApple);

    internal bool ObserveSharedQueueContext()=>sharedQueue.ObserveContext(SharedQueueContext());
    internal void InvalidateSharedQueue()=>sharedQueue.Invalidate();
    internal void DisposeSharedQueue()=>sharedQueue.Dispose();

    void BeginHandoff()
    {
        Interlocked.Increment(ref pending);
        InvalidateSharedQueue();HandoffStarting?.Invoke();
    }
    void EndHandoff()
    {
        Interlocked.Decrement(ref pending);
        // Successful, cancelled and unconfirmed commands may all have modified
        // the actual queue. Never reuse a pre-command presentation snapshot.
        InvalidateSharedQueue();HandoffCompleted?.Invoke();
    }

    internal async Task<MusicQueueSnapshot> ReadSharedQueueAsync(CancellationToken token)
    {
        if(!SharedQueueCoordinator.CanUseNativeApple)
            return MusicQueueSnapshot.Unavailable(UiText.T("当前播放器未提供 Apple Music 原生队列。"));
        if(IsBusy)throw new OperationCanceledException();
        var before=SharedQueueCoordinator.Source.Latest;
        if(before is null || !before.SessionId.Contains("AppleMusic",StringComparison.OrdinalIgnoreCase)
            || SharedQueueCoordinator.Source.SelectedId!=before.SessionId)
            return MusicQueueSnapshot.Unavailable(UiText.T("连接 Apple Music 后显示播放列表"));
        string key=SharedQueueContext(before.SessionId,before,true);
        if(SharedQueueContext()!=key)throw new OperationCanceledException();
        var snapshot=await sharedQueue.ReadAsync(key,async readToken=>
        {
            var native=await ReadQueueAsync(readToken);
            readToken.ThrowIfCancellationRequested();
            if(native.Available && (native.Current is null || !MusicLibraryPlayback.IsRequestedRecording(before.Track,native.Current)))
                return MusicQueueSnapshot.Unavailable(UiText.T("尚未确认 Apple Music 当前播放状态，请重新连接后重试。"));
            return native;
        },token);
        token.ThrowIfCancellationRequested();
        if(IsBusy || !SharedQueueCoordinator.CanUseNativeApple || SharedQueueContext()!=key)
            throw new OperationCanceledException();
        return snapshot;
    }
}
