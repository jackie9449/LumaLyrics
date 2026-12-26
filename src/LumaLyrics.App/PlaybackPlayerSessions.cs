using LumaLyrics.Core;

namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator
{
    CancellationTokenSource playerPreferenceCancellation=new();
    internal CancellationToken PlayerPreferenceToken=>playerPreferenceCancellation.Token;
    internal bool CanUseNativeApple=>PlaybackSessions.NativeAppleAllowed(Settings.PreferredSession,Source.Latest?.SessionId??Snapshot?.SessionId);
    internal bool CanReviewNativeApple=>Snapshot is {} snapshot && PlaybackSessions.IsApple(snapshot.SessionId) && PlaybackSeeking.SameRecording(snapshot,Source.Latest) && CanUseNativeApple;
    internal async Task SelectPlayerAsync(string? id)
    {
        if(disposed)return;
        id=PlaybackSessions.NormalizePreference(id);
        var previous=Settings.PreferredSession;
        Settings.PreferredSession=id;
        // Persist before awaiting native enumeration. The user's preference remains pinned
        // even when the player exits while the selection is being applied.
        try{SaveSettings();}
        catch{Settings.PreferredSession=previous;throw;}
        playerPreferenceCancellation.Cancel();playerPreferenceCancellation.Dispose();playerPreferenceCancellation=new();
        var selecting=Source.SelectAsync(id);
        Receive(null);
        try{await selecting;}
        catch(OperationCanceledException) when(disposed){}
        catch(Exception ex){store.Logger.Warn("Playback","Media session selection failed",ex);}
        if(!disposed)Updated?.Invoke();
    }
}
