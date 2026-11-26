using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class MatchRulesBatchTwoTests
{
    const string Native = "架空藍色齒輪";
    const string Latin = "Fixture Indigo Gear";
    static readonly Track Recording = new(Native, "Fixture Singer", "Fixture Gear Album", 180000);
    const string Timed = "[00:01]First synthetic line\n[01:00]Second synthetic line\n[02:00]Third synthetic line";

    [Theory]
    [InlineData(Native + " - " + Latin, Native)]
    [InlineData(Latin + " - " + Native, Latin)]
    [InlineData(Native + " / " + Latin, Latin)]
    [InlineData(Latin + "/" + Native, Native)]
    [InlineData(Native + " (" + Latin + ")", Native)]
    [InlineData(Latin + "（" + Native + "）", Latin)]
    [InlineData(Native + " " + Latin, Native)]
    [InlineData(Latin + " " + Native, Latin)]
    [InlineData("かくうのギア Fixture Indigo Gear", "かくうのギア")]
    public void BilingualTitlesMatchEitherHalfInEitherCatalog(string bilingual, string half)
    {
        var local = Recording with { Title = bilingual };
        var source = Recording with { Title = half, DurationMs = 182000 };
        Assert.NotNull(AutomaticLyricsMatcher.Select(local, [Candidate(source)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(source, [Candidate(local)]));
    }

    [Fact]
    public void BilingualTitleCanUseExactArtistWithoutAnAlbumMatch()
    {
        var local = Recording with { Title = Native + " - " + Latin };
        Assert.NotNull(AutomaticLyricsMatcher.Select(local, [Candidate(Recording with { Album = "Fixture Alternate Album" })]));
    }

    [Theory]
    [InlineData("Fixture Gear Album", 181000, true)]
    [InlineData("Fixture Alternate Album", 181000, false)]
    [InlineData("Fixture Gear Album", 181001, false)]
    public void BilingualTitleCanUseExistingCorroboratedCreditRules(string album, double duration, bool eligible)
    {
        var local = Recording with { Title = Native + " / " + Latin, Artist = "Fixture Singer & Fixture Guest" };
        Assert.Equal(eligible, MatchRules.Score(local, Candidate(Recording with { Album = album, DurationMs = duration })).Eligible);
    }

    [Theory]
    [InlineData(Native + " (Live)", Native, 180000d)]
    [InlineData(Native + " (" + Latin + " Live)", Native, 180000d)]
    [InlineData(Native + " (" + Latin + " Live)", Latin + " Live", 180000d)]
    [InlineData(Native + " (" + Latin + " Radio Edit)", Native, 180000d)]
    [InlineData(Native + " (" + Latin + " Off Vocal)", Native, 180000d)]
    [InlineData(Native + " (" + Latin + " Ver.)", Native, 180000d)]
    [InlineData(Native + " / " + Latin + " (Demo)", Native, 180000d)]
    [InlineData(Native + " - " + Latin, Native + " (Unplugged)", 180000d)]
    [InlineData(Native + " / " + Latin, Native, 182001d)]
    [InlineData(Native + " / " + Latin, Native, null)]
    [InlineData(Native + " / " + Latin, Native + " / Fixture Different Gear", 180000d)]
    public void BilingualTitlesNeverStripRecordingMarkersOrIgnoreTiming(string bilingual, string half, double? duration)
    {
        var local = Recording with { Title = bilingual };
        Assert.False(MatchRules.Score(local, Candidate(Recording with { Title = half, DurationMs = duration })).Eligible);
    }

    [Theory]
    [InlineData("Ficta Solenne", "Solenne, Ficta", "Fixture Gear Album", 182000, true)]
    [InlineData("Solenne, Fícta", "Ficta Solenne", "Fixture Gear Album", 178000, true)]
    [InlineData("Ficta Solenne", "Solenne, Ficta", "Fixture Alternate Album", 180000, false)]
    [InlineData("Ficta Solenne", "Solenne, Ficta", "Fixture Gear Album", 182001, false)]
    [InlineData("Singer B Singer A", "Singer A, Singer B", "Fixture Gear Album", 180000, false)]
    [InlineData("Ficta Solenne", "Solenne, Ficta & Guest", "Fixture Gear Album", 180000, false)]
    [InlineData("Ficta Solenne", "Solenne, Ficta", "Fixture Gear Album (Live)", 180000, false)]
    public void ReversedSingleNamesRequireTheSameReleaseAndCloseDuration(string localArtist, string artist,
        string album, double duration, bool eligible)
    {
        var local = Recording with { Artist = localArtist };
        var source = Recording with { Artist = artist, Album = album, DurationMs = duration };
        Assert.Equal(eligible, MatchRules.Score(local, Candidate(source)).Eligible);
    }

    static LyricsCandidate Candidate(Track track) => new(1, track, Timed, null, false);
}
