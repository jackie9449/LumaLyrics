using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class MatchRulesBatchThreeTests
{
    const string Title = "Fixture Lantern Sequence 307";
    const string Album = "Fixture Release 407";
    const string Show = "Fixture Stage Production 507";
    const string CastAlbum = Show + " (1994 Original Example City Cast Recording)";
    static readonly Track Studio = new(Title, "Fixture Performer A", Album, 180000);
    static readonly Track Live = Studio with { Album = Album + " (Live)" };

    static LyricsCandidate Candidate(Track track) => new(1, track,
        "[00:02]Synthetic lantern fixture one\n[00:54]Synthetic lantern fixture two\n[01:55]Synthetic lantern fixture three",
        "Synthetic lantern fixture one\nSynthetic lantern fixture two\nSynthetic lantern fixture three", false);

    [Theory]
    [InlineData("First Scene / Second Scene", true)]
    [InlineData("First Scene, Second Scene", true)]
    [InlineData("Second Scene / First Scene", false)]
    [InlineData("First Scene", false)]
    [InlineData("First Scene / Second Scene / Extra Scene", false)]
    [InlineData("A. First Scene / C. Second Scene", false)]
    [InlineData("First Scene / Second Scene (Live)", false)]
    public void MultipartTitlesRequireAllTheSamePartsInOrder(string sourceParts, bool matched)
    {
        var local = Studio with { Title = "Fixture Medley: A. First Scene, B. Second Scene" };
        var source = Studio with { Title = "Fixture Medley: " + sourceParts, DurationMs = 179100 };
        Assert.Equal(matched, MatchRules.Score(local, Candidate(source)).Eligible);
        Assert.Equal(matched, MatchRules.Score(source, Candidate(local)).Eligible);
    }

    [Theory]
    [InlineData("Fixture Performer A", "Fixture Release 407", 178900)]
    [InlineData("Fixture Performer B", "Fixture Release 407", 179900)]
    [InlineData("Fixture Performer A", "Another Fixture Release", 179900)]
    public void RemovingPartLabelsRequiresTheSameArtistAlbumAndCloseDuration(string artist, string album, double milliseconds)
    {
        var local = Studio with { Title = "Fixture Medley: A. First Scene, B. Second Scene" };
        var source = new Track("Fixture Medley: First Scene / Second Scene", artist, album, milliseconds);
        Assert.False(MatchRules.Score(local, Candidate(source)).Eligible);
    }

    [Theory]
    [InlineData(" (Live)")]
    [InlineData("[Live]")]
    [InlineData(" (Live at Fixture Hall)")]
    [InlineData(" [Live at Fixture Hall]")]
    [InlineData(" - Live")]
    [InlineData(" (ライヴ)")]
    [InlineData(" (ライブ)")]
    public void RedundantLiveSuffixMatchesInEitherDirectionOnTheSameLiveRelease(string suffix)
    {
        var annotated = Live with { Title = Title + suffix, DurationMs = 182000 };
        Assert.True(MatchRules.SameRecordingVersion(Live, annotated));
        Assert.NotNull(AutomaticLyricsMatcher.Select(Live, [Candidate(annotated)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(annotated, [Candidate(Live)]));
    }

    [Theory]
    [InlineData(Album, 180000d)]
    [InlineData("Another Fixture Release (Live)", 180000d)]
    [InlineData("", 180000d)]
    [InlineData(Album + " (Live)", 182001d)]
    [InlineData(Album + " (Live)", null)]
    public void LiveSuffixNeedsMatchingVersionsAlbumsAndCloseKnownDurations(string album, double? duration)
    {
        var annotated = Live with { Title = Title + " (Live at Fixture Hall)" };
        var bare = Live with { Album = album, DurationMs = duration };
        Assert.False(MatchRules.Score(bare, Candidate(annotated)).Eligible);
        Assert.False(MatchRules.Score(annotated, Candidate(bare)).Eligible);
    }

    [Theory]
    [InlineData(" (Live at Other Hall, 2011)", false)]
    [InlineData(" [Live at Fixture Hall / 2013]", false)]
    [InlineData(" ［Live at Fixture Hall，2011］", true)]
    [InlineData(" [Live at Fixture Hall]", true)]
    [InlineData(" (Live)", true)]
    public void ExplicitLiveVenueOrYearMustAgree(string suffix, bool sameRecording)
    {
        var local = Live with { Title = Title + " (Live at Fixture Hall, 2011)" };
        var source = Live with { Title = Title + suffix };
        Assert.Equal(sameRecording, MatchRules.SameRecordingVersion(local, source));
        Assert.Equal(sameRecording, MatchRules.Score(local, Candidate(source)).Eligible);
        Assert.Equal(sameRecording, MatchRules.Score(source, Candidate(local)).Eligible);
        var proof = new CatalogRecordingMatch("NetEase", 1, source, local, local);
        var catalog = Candidate(source) with { ProviderName = "NetEase", CatalogMatch = proof };
        Assert.Equal(sameRecording, proof.Confirms(local, catalog));
        Assert.Equal(sameRecording, MatchRules.Score(local, catalog).Eligible);
    }

    [Fact]
    public void LiveAlbumsWithDifferentExplicitVenuesDoNotMatchInEitherDirection()
    {
        var first = Studio with { Album = Album + " (Live at Fixture Hall)" };
        var second = Studio with { Album = Album + " (Live at Other Hall)" };
        Assert.False(MatchRules.Score(first, Candidate(second)).Eligible);
        Assert.False(MatchRules.Score(second, Candidate(first)).Eligible);
    }

    [Theory]
    [InlineData(" (Album Version)")]
    [InlineData("[Film Version]")]
    [InlineData(" - Single Version")]
    [InlineData(" (Soundtrack Version)")]
    [InlineData(" [Main Title]")]
    [InlineData(" – Original Version")]
    [InlineData(" [Studio Version]")]
    [InlineData(" (Cast Version)")]
    public void BenignEditionSubtitlesMatchInEitherDirection(string suffix)
    {
        var edition = Studio with { Title = Title + suffix, DurationMs = 182000 };
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio, [Candidate(edition)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(edition, [Candidate(Studio)]));
    }

    [Fact]
    public void EditionSubtitleNeedsAlbumOrArtistEvidence()
    {
        var alternateRelease = Studio with { Title = Title + " (Film Version)", Album = "Fixture Release 408" };
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio, [Candidate(alternateRelease)]));

        var otherArtist = alternateRelease with { Artist = "Fixture Performer B" };
        Assert.Equal("歌名不匹配", MatchRules.Score(Studio, Candidate(otherArtist)).Reason);

        var duet = Studio with { Artist = "Fixture Performer A & Fixture Performer B" };
        var sameRelease = alternateRelease with { Album = Album, DurationMs = 181000 };
        Assert.NotNull(AutomaticLyricsMatcher.Select(duet, [Candidate(sameRelease)]));
    }

    [Theory]
    [InlineData(Album, 182001d)]
    [InlineData(Album, null)]
    [InlineData(Album + " (Live)", 180000d)]
    public void EditionSubtitleCannotOverrideTimingOrRecordingVersion(string album, double? duration)
    {
        var edition = Studio with { Title = Title + " (Film Version)", Album = album, DurationMs = duration };
        Assert.False(MatchRules.Score(Studio, Candidate(edition)).Eligible);
    }

    [Theory]
    [InlineData(" (Radio Edit)")]
    [InlineData(" [Extended]")]
    [InlineData(" - Remix")]
    [InlineData(" (Acoustic)")]
    [InlineData(" (Instrumental)")]
    [InlineData(" (Off Vocal)")]
    [InlineData(" (Karaoke)")]
    [InlineData(" (Demo)")]
    [InlineData(" (Unplugged)")]
    [InlineData(" (Live)")]
    [InlineData(" (TV Size)")]
    [InlineData(" (Fixture Performer B Cover Version)")]
    [InlineData(" (Extended Album Version)")]
    [InlineData(" - Main Title")]
    public void OtherSubtitlesAreNotTreatedAsBenignEditions(string suffix)
        => Assert.False(MatchRules.Score(Studio, Candidate(Studio with { Title = Title + suffix })).Eligible);

    [Theory]
    [InlineData("1994 Original Example City Cast Recording")]
    [InlineData("The Original 1994 Example City Cast")]
    [InlineData(Show + " 1994 Original Example City Cast")]
    public void CollectiveCastCreditAcceptsEitherYearOrder(string credit)
    {
        var local = Studio with { Album = CastAlbum };
        var source = Candidate(local with { Artist = credit, DurationMs = 182000 });
        Assert.NotNull(AutomaticLyricsMatcher.Select(local, [source]));
    }

    [Theory]
    [InlineData("1995 Original Example City Cast", CastAlbum, 180000d, false)]
    [InlineData("Original 1995 Example City Cast", CastAlbum, 180000d, false)]
    [InlineData("1994 Original Other City Cast", CastAlbum, 180000d, false)]
    [InlineData("Own unrelated performer", CastAlbum, 180000d, false)]
    [InlineData("1994 Original Example City Cast", "Highlights from " + CastAlbum, 180000d, false)]
    [InlineData("1994 Original Example City Cast", "", 180000d, false)]
    [InlineData("1994 Original Example City Cast", CastAlbum, 182001d, false)]
    [InlineData("1994 Original Example City Cast", CastAlbum, 180000d, true)]
    public void YearFirstCastStillRequiresVerifiedNonInstrumentalRelease(string credit, string album, double duration, bool instrumental)
    {
        var local = Studio with { Album = CastAlbum };
        var source = Candidate(local with { Artist = credit, Album = album, DurationMs = duration });
        if (instrumental) source = source with { Instrumental = true, SyncedLyrics = null, PlainLyrics = null };
        Assert.False(MatchRules.Score(local, source).Eligible);
    }

    [Fact]
    public void ShortenedCastReleaseStillNeedsAllPerformersAndACompatibleYear()
    {
        var local = Studio with { Album = CastAlbum, Artist = "Fixture Performer A & Fixture Performer B" };
        var source = Candidate(local with { Album = Show, Artist = local.Artist + ", " + Show + " 1994 Original Example City Cast" });
        Assert.NotNull(AutomaticLyricsMatcher.Select(local, [source]));
        Assert.Null(AutomaticLyricsMatcher.Select(local, [source with { Track = source.Track with
        {
            Artist = source.Track.Artist + ", " + Show + " Original 1995 Example City Cast"
        } }]));
    }

    [Theory]
    [InlineData("[off vocal version]")]
    [InlineData("(Off-Vocal)")]
    [InlineData("[OffVocal]")]
    [InlineData(" -Karaoke Version")]
    [InlineData("[Karaoke]")]
    public void CompactBackingTrackAnnotationsSeparateRecordingsAndGuardVocalLyrics(string suffix)
    {
        var backing = Studio with { Title = Title + suffix };
        Assert.False(MatchRules.SameRecordingVersion(Studio, backing));
        Assert.False(MatchRules.SameRecordingVersion(Studio, Studio with { Album = Album + suffix }));
        Assert.Null(AutomaticLyricsMatcher.Select(backing, [Candidate(Studio)]));

        var vocal = Candidate(backing);
        Assert.False(AutomaticLyricsMatcher.Assess(vocal).Accepted);
        Assert.Null(AutomaticLyricsMatcher.Select(backing, [vocal]));
        Assert.Null(AutomaticLyricsMatcher.SelectStatic(backing, [vocal with { SyncedLyrics = null }]));

        var instrumental = vocal with { Instrumental = true, SyncedLyrics = null, PlainLyrics = null };
        Assert.Same(instrumental, AutomaticLyricsMatcher.Select(backing, [vocal, instrumental])?.Candidate);
    }
}
