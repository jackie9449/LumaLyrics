using LumaLyrics.Infrastructure;
using static LumaLyrics.Infrastructure.AlbumSourceLookupStatus;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class AlbumBatchClassificationTests
{
    [Fact]
    public void ResultsAreExhaustiveAndUnavailableRemainsRetryable()
    {
        var state = new AlbumSourceProgress(true,"Own",AlbumLyricSource.NetEase,AlbumSourceApplyMode.TranslationOnly,1,9,0,0,0,0,"",SeedSkipped:1);
        foreach (var result in new AlbumSourceTrackResult[]{
            new(Found,Updated:true),new(NotRequired,Protected:true),new(NotRequired),new(Instrumental),
            new(NotFound),new(Mismatch),new(QualityRejected),new(TransientError)})
            state=state.Count(result);
        Assert.Equal(8,state.Completed);
        Assert.Equal(9,state.Processed);
        Assert.Equal(1,state.Updated);
        Assert.Equal(1,state.SkippedProtected);
        Assert.Equal(1,state.NotRequired);
        Assert.Equal(1,state.Instrumental);
        Assert.Equal(1,state.NotFound);
        Assert.Equal(2,state.Mismatch);
        Assert.Equal(1,state.Failed);
        Assert.Equal(1,state.SeedSkipped);
    }

    [Theory]
    [InlineData(Ambiguous)]
    [InlineData(QualityRejected)]
    [InlineData(Mismatch)]
    public void RejectedCandidateDoesNotCountAsAbsent(AlbumSourceLookupStatus status)
    {
        var state = new AlbumSourceProgress(true,"Own",AlbumLyricSource.NetEase,AlbumSourceApplyMode.LyricsOnly,0,1,0,0,0,0,"").Count(new(status));
        Assert.Equal(1,state.Mismatch);Assert.Equal(0,state.NotFound);Assert.Equal(1,state.Processed);
    }
}
