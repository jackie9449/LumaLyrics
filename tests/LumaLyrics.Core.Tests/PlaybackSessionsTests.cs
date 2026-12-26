using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class PlaybackSessionsTests
{
    const string Apple="AppleInc.AppleMusicWin_abc!App", Browser="Browser.app", Other="Other.app";
    [Fact] public void AutoPrefersAppleButFallsBackToCurrent()
    {
        Assert.Equal(Apple,PlaybackSessions.Choose([Browser,Apple,Other],null,Browser,null));
        Assert.Equal(Browser,PlaybackSessions.Choose([Browser,Other],null,Browser,Apple));
        Assert.Equal(Other,PlaybackSessions.Choose([Browser,Other],null,Other,Browser));
        Assert.Equal(Browser,PlaybackSessions.Choose([Other,Browser],null,null,null));
        Assert.Null(PlaybackSessions.Choose([],null,null,Browser));
    }
    [Fact] public void ExplicitSessionNeverRedirectsWhenMissing()
    {
        Assert.Null(PlaybackSessions.Choose([Apple,Other],Browser,Apple,Other));
        Assert.Equal(Browser,PlaybackSessions.Choose([Apple,Browser],Browser,Apple,Apple));
        Assert.Equal(Apple,PlaybackSessions.Choose([Apple,Other]," ",Other,null));
    }
    [Fact] public void NativeCapabilityNeverAssumesGenericSession()
    {
        Assert.True(PlaybackSessions.NativeAppleAllowed(null,null));
        Assert.True(PlaybackSessions.NativeAppleAllowed(null,Apple));
        Assert.True(PlaybackSessions.NativeAppleAllowed(Apple,null));
        Assert.False(PlaybackSessions.NativeAppleAllowed(null,Browser));
        Assert.False(PlaybackSessions.NativeAppleAllowed(Browser,null));
        Assert.False(PlaybackSessions.NativeAppleAllowed(Browser,Apple));
        Assert.False(PlaybackSessions.NativeAppleAllowed(Apple,Other));
    }
}
