using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class DigitalReleaseAndAudioEvidenceTests
{
    const string Artist = "合成歌手", Title = "合成曲名", Album = "Fixture Evening Ballads";
    static readonly Track Local = new(Title, Artist, Album, 180000);

    [Theory]
    [InlineData("配信盤", "", 1, true)]
    [InlineData("配信盤", "", 3, false)]
    [InlineData("配信盤", " (Live)", 1, false)]
    [InlineData("配信盤 別編集", "", 1, false)]
    [InlineData("限定盤", "", 1, false)]
    public void DigitalLabelRequiresTheKnownAlbumAndExactTrack(string albumSuffix, string titleSuffix, int day, bool accepted)
    {
        var times = Enumerable.Range(1, 5).Select(number => new NetEaseAlbumTrackTiming(1, number,
            180000 + 9000 * (number - 1), 180030 + 9000 * (number - 1))).ToArray();
        var proof = new NetEaseReleaseCreditEvidence(Artist, Artist, new(2024, 2, 1), new(2024, 2, day), 0, times)
            { DigitalRelease = true };
        var candidate = Local with { Album = Album + " " + albumSuffix, Title = Title + titleSuffix, DurationMs = 180030 };
        Assert.Equal(accepted, proof.Confirms(Local, candidate, 5));
    }

    [Theory]
    [InlineData(" 合成歌手self-cover ver.", "", true, true)]
    [InlineData(" (合成歌手 Self-Cover Version)", "", true, true)]
    [InlineData(" 合成歌手self-cover ver.", "", false, false)]
    [InlineData(" 另一位演唱者self-cover ver.", "", true, false)]
    [InlineData(" 合成歌手self-cover ver.", " (Off Vocal)", true, false)]
    [InlineData(" 合成歌手self-cover ver.", " (Cover)", true, false)]
    public void ALabelledSelfCoverMayUseOnlyTheIdenticalFullFile(string referenceSuffix, string sourceSuffix, bool sameFile, bool accepted)
    {
        var referenceTrack = Local with { Title = Title + referenceSuffix };
        var source = Local with { Title = Title + sourceSuffix, Album = "Fixture Another Pressing" };
        var reference = new NetEaseReleaseEvidence(21, 22, 23, 24, 5, referenceTrack, referenceTrack, referenceTrack);
        const string hash = "abcdefabcdefabcdefabcdefabcdefab";
        var proof = new NetEaseSameAudioEvidence(25, source, reference,
            new(24, hash, 320000, 7654321, 180000), new(26, sameFile ? hash : new string('c', 32), 320000, 7654321, 180000));
        var candidate = new LyricsCandidate(26, source, null, null, false) { ProviderName = "NetEase" };
        Assert.Equal(accepted, proof.Confirm(candidate, 25) is not null);
    }
}
