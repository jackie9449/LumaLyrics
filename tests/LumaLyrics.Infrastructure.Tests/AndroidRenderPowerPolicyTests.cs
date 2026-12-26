using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidRenderPowerPolicyTests
{
    [Fact]
    public void MissingArtworkDoesNotRepeatOnEverySampleButRetriesAtDeadline()
    {
        long retryAt = AndroidRenderPowerPolicy.ArtworkRetryAt(false, 1000);
        Assert.Equal(31000L, retryAt);
        for (long ms = 2000; ms < retryAt; ms += 1000)
            Assert.False(AndroidRenderPowerPolicy.ShouldProbeArtwork(false, false, ms, retryAt));
        Assert.True(AndroidRenderPowerPolicy.ShouldProbeArtwork(false, false, retryAt, retryAt));
        Assert.True(AndroidRenderPowerPolicy.ShouldProbeArtwork(false, false, 2000, 0)); // metadata event
    }

    [Fact]
    public void TrackChangeBypassesDeadlineAndExistingCoverDoesNotReprobe()
    {
        Assert.True(AndroidRenderPowerPolicy.ShouldProbeArtwork(true, true, 2000, 31000));
        Assert.True(AndroidRenderPowerPolicy.ShouldProbeArtwork(true, false, 2000, 31000));
        Assert.False(AndroidRenderPowerPolicy.ShouldProbeArtwork(false, true, 32000, 0));
        Assert.Equal(0L, AndroidRenderPowerPolicy.ArtworkRetryAt(true, 2000));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 384)]
    [InlineData(384, 384)]
    [InlineData(383, 241)]
    [InlineData(12, 17)]
    public void BulkRowCoordinatesAreIdenticalToOldIndividualPixels(int width, int height)
    {
        for (int y = 0; y < 12; y++)
        for (int x = 0; x < 12; x++)
        {
            int newX = AndroidRenderPowerPolicy.CenterSample(x, width, 12);
            int newY = AndroidRenderPowerPolicy.CenterSample(y, height, 12);
            Assert.Equal((2 * x + 1) * width / 24, newX);
            Assert.Equal((2 * y + 1) * height / 24, newY);
            Assert.InRange(newX, 0, width - 1);
            Assert.InRange(newY, 0, height - 1);
        }
    }
}
