using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class SoundtrackCastReleaseEvidenceTests
{
    const string AppleAlbum = "《合成劇》原聲大碟", SourceAlbum = "合成剧 原声大碟";
    static readonly Track Apple = new("合成曲 Coda", "合成劇演員團隊", AppleAlbum, 34000);
    static readonly Track Source = new("合成曲 Coda", "合成剧团队", SourceAlbum, 34038);

    [Theory]
    [InlineData("", true)]
    [InlineData("other-cast", false)]
    [InlineData("one-actor", false)]
    [InlineData("same-cast-track", false)]
    [InlineData("different-album", false)]
    [InlineData("different-date", false)]
    [InlineData("different-artist", false)]
    [InlineData("different-timing", false)]
    [InlineData("different-version", false)]
    [InlineData("duplicate-duration", false)]
    public void CastProofRequiresTheSoundtrackAndDistinctActors(string variant, bool accepted)
    {
        var timings = new NetEaseAlbumTrackTiming[]
        {
            new(1, 1, 34000, 34038), new(1, 2, 100000, 100010), new(1, 3, 124000, 124014),
            new(1, 4, 170000, variant == "different-timing" ? 170200 : 170050),
            variant == "duplicate-duration" ? new(1, 5, 34100, 34120) : new(1, 5, 237000, 237040)
        };
        var first = new NetEaseNamedCastRecording(1, new("第一個場景", "合成演員甲", AppleAlbum, 100000),
            new("第一个场景", "合成演员甲", SourceAlbum, 100010));
        string next = variant == "one-actor" ? "甲" : "乙";
        var second = new NetEaseNamedCastRecording(2, new("第二個場景", "合成演員" + next, AppleAlbum, 124000),
            new("第二个场景", "合成演员" + next, SourceAlbum, 124014));
        var proof = new NetEaseSoundtrackCastEvidence("群星", variant == "different-artist" ? "某音樂團體" : "华语群星",
            new(2022, 1, 1), new(2022, 1, variant == "different-date" ? 20 : 1), 0, timings, first,
            variant == "same-cast-track" ? first : second);
        var source = variant switch
        {
            "other-cast" => Source with { Artist = "其他剧团队" },
            "different-album" => Source with { Album = "別的作品原声大碟" },
            "different-version" => Source with { Title = Source.Title + " (Live)" },
            _ => Source
        };
        Assert.Equal(accepted, proof.Confirms(Apple, source, timings.Length));
    }
}
