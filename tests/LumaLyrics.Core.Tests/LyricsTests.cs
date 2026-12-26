using LumaLyrics.Core;
namespace LumaLyrics.Core.Tests;
public class LyricsTests
{
    [Fact]
    public void CachedTrackFingerprintPreservesValueEqualityAndIsRecomputedForCopies()
    {
        var track = new Track("Song", "Singer", "Album", 180000);
        var equal = new Track("Song", "Singer", "Album", 180000);
        int hashCode = track.GetHashCode();

        string fingerprint = track.Fingerprint;
        Assert.Same(fingerprint, track.Fingerprint);
        Assert.Equal(equal, track);
        Assert.Equal(hashCode, track.GetHashCode());
        Assert.Equal(equal.GetHashCode(), track.GetHashCode());

        Assert.NotEqual(fingerprint, (track with { Title = "Another song" }).Fingerprint);
        Assert.NotEqual(fingerprint, (track with { Artist = "Another singer" }).Fingerprint);
        Assert.NotEqual(fingerprint, (track with { Album = "Another album" }).Fingerprint);
        Assert.NotEqual(track, track with { DurationMs = 185000 });
    }

    [Fact]
    public void ColonDelimitedMillisecondsKeepTheOriginalTimelineAndText()
    {
        const string raw = "[offset:+250]\n[00:04:005][00:07.010]A\n[00:10:100]\n[01:02:03]ambiguous";
        var document = new LrcParser().Parse(raw);

        Assert.Equal(raw, document.Raw);
        Assert.Equal(-250, document.FileOffsetMs);
        Assert.Equal(new double[] { 4005, 7010, 10100 }, document.Groups.Select(group => group.TimeMs));
        Assert.Equal(new[] { "A", "A", "" }, document.Groups.Select(group => group.Text));
        Assert.Single(document.Warnings);
    }
    [Fact]
    public void RepeatedCentisecondEvidenceDisambiguatesColonTagsWithoutChangingRaw()
    {
        const string raw = "[00:00.00]作词：甲\n[00:32:57]A\n[00:41:65]B\n[00:55:99]C\n[01:00:60]D\n[01:02:03]E";
        var document = new LrcParser().Parse(raw);
        Assert.Equal(raw, document.Raw);
        Assert.Empty(document.Warnings);
        Assert.Equal(new double[] { 0, 32570, 41650, 55990, 60600, 62030 }, document.Groups.Select(g => g.TimeMs));
        Assert.Empty(new LrcParser().Parse("[00:32:57]A\n[00:41:65]B\n[00:55:99]C").Groups);
    }

    [Fact] public void ParsesFractionsMultistampsSortingAndBilingualGroups()
    {
        var d=new LrcParser().Parse("[01:02.3]third\n[00:01.20][00:02.123]first\n[00:01.20]第二行\n[62:00]long\n[00:03]");
        Assert.Equal(5,d.Groups.Count);Assert.Equal(1200,d.Groups[0].TimeMs);Assert.Equal(new[]{"first","第二行"},d.Groups[0].Lines);Assert.Equal(2123,d.Groups[1].TimeMs);Assert.Equal("",d.Groups[2].Text);Assert.Equal(62300,d.Groups[3].TimeMs);Assert.Equal(3720000,d.Groups[4].TimeMs);
    }
    [Fact] public void InvalidTimesWarnAndDoNotCrash()
    {
        var d=new LrcParser().Parse("[00:60]bad\n[-01:04]bad\n[9999:00]bad\n[ar:Test]\n[00:01]valid");Assert.Single(d.Groups);Assert.Equal(3,d.Warnings.Count);
    }
    [Fact] public void OffsetTagMeansEarlierWhilePositiveUserOffsetMeansLater()
    {
        var d=new LrcParser().Parse("[offset:+500]\n[00:02]A\n[00:03]B");Assert.Equal(-500,d.FileOffsetMs);Assert.Equal(-1,d.FindIndex(1499));Assert.Equal(0,d.FindIndex(1500));Assert.Equal(-1,d.FindIndex(1500,100));Assert.Equal(0,d.FindIndex(1600,100));Assert.Equal(1,d.FindIndex(2600,100));
    }
    [Fact] public void PlainTextNeverGetsArtificialTiming(){var d=new LrcParser().Parse("[00:01]Literal TXT",true);Assert.False(d.IsSynced);Assert.Equal("[00:01]Literal TXT",d.Raw);}
    [Fact] public void EmptyTimestampEndsPreviousLine(){var d=new LrcParser().Parse("[00:01]A\n[00:02]\n[00:03]B");Assert.Equal("",d.Groups[d.FindIndex(2500)].Text);Assert.Equal(2,d.FindIndex(99999));}
    [Theory][InlineData("Song (Live)","Song",false)][InlineData("Song (Remix)","Song (Live)",false)][InlineData("Ｓｏｎｇ", "song",true)]
    public void RecordingVersionsStayDistinct(string a,string b,bool eligible){var t=new Track(a,"Singer","Album",200000);var c=new LyricsCandidate(1,new(b,"Singer","Album",200000),"[00:01]A",null,false);Assert.Equal(eligible,MatchRules.Score(t,c).Eligible);}
    [Fact] public void MissingDurationWrongArtistAndAmbiguityCannotAutoSelect()
    {
        var t=new Track("Song","Singer","Album",200000);LyricsCandidate C(long id,Track track)=>new(id,track,"[00:01]A",null,false);
        Assert.NotNull(MatchRules.AutoSelect(t,[C(1,t)]));Assert.Null(MatchRules.AutoSelect(t,[C(1,t),C(2,t)]));Assert.Null(MatchRules.AutoSelect(t with{DurationMs=null},[C(1,t)]));Assert.Null(MatchRules.AutoSelect(t,[C(1,t with{Artist="Other"})]));Assert.Null(MatchRules.AutoSelect(t,[C(1,t with{DurationMs=210000})]));
    }
    [Fact] public void JointArtistsCanMatchAcrossCreditOrderAndFeaturingNotation()
    {
        var track = new Track("Song", "Singer A feat. Singer B", "Album", 200000);
        var candidate = new LyricsCandidate(1, track with { Artist = "Singer B & Singer A" }, "[00:01]A", null, false);
        var score = MatchRules.Score(track, candidate);
        Assert.True(score.Eligible);
        Assert.Equal(1, score.Score, 8);
    }
    [Fact] public void AlbumVersionConflictVetoesAutomaticSelection(){var t=new Track("Song","Singer","Album",200000);var c=new LyricsCandidate(1,t with{Album="Album (Live)"},"[00:01]A",null,false);Assert.False(MatchRules.Score(t,c).Eligible);}
}
