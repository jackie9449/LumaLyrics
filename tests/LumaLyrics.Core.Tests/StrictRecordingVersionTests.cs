using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class StrictRecordingVersionTests
{
    static readonly Track Studio = new("Fixture", "Singer", "Album", 180000);

    [Theory]
    [InlineData("Chinese Ver.")]
    [InlineData("Japanese Ver.")]
    [InlineData("English Ver.")]
    [InlineData("TV Size")]
    [InlineData("不插电")]
    [InlineData("钢琴版")]
    [InlineData("演唱会")]
    [InlineData("日本語バージョン")]
    public void VersionInEitherFieldMustAgree(string label)
    {
        var marked = Studio with { Title = $"Fixture ({label})" };
        Assert.False(MatchRules.SameStrictRecordingVersion(Studio, marked));
        Assert.False(MatchRules.SameStrictRecordingVersion(Studio with { Album = $"Album ({label})" }, Studio));
        Assert.True(MatchRules.SameStrictRecordingVersion(marked, marked));
    }

    [Theory]
    [InlineData("國語版", "国语版", true)]
    [InlineData("ＴＶ Size", "tv size", true)]
    [InlineData("English Ver.", "Chinese Ver.", false)]
    [InlineData("木吉他版", "吉他版", false)]
    [InlineData("Original", "Fixture", true)]
    [InlineData("Fixture (Live)", "Fixture", false)]
    public void ComparesVersionLabels(string left, string right, bool expected) =>
        Assert.Equal(expected, MatchRules.SameStrictRecordingVersion(Studio with { Title = left }, Studio with { Title = right }));
}
