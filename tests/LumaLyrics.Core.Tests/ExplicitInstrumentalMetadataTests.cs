using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class ExplicitInstrumentalMetadataTests
{
    static readonly Track Recording = new("Synthetic Lantern", "Fixture Singer", "Fixture Album", 180000);

    [Theory]
    [InlineData(" (Instrumental)", "Instrumental")]
    [InlineData(" (Instrumental Ver.)", "Instrumental Ver.")]
    [InlineData(" (Instrumental Version)", "Instrumental Version")]
    [InlineData(" [Off Vocal]", "Off Vocal")]
    [InlineData(" (Off-Vocal)", "Off-Vocal")]
    [InlineData(" (OffVocal)", "OffVocal")]
    [InlineData(" (Karaoke)", "Karaoke")]
    [InlineData(" (Karaoke Version)", "Karaoke Version")]
    [InlineData(" (Inst.)", "Inst.")]
    [InlineData(" [Inst]", "Inst")]
    [InlineData(" (Without Vocal)", "Without Vocal")]
    [InlineData(" (No Vocal)", "No Vocal")]
    [InlineData(" (Minus One)", "Minus One")]
    [InlineData("（伴奏）", "伴奏")]
    [InlineData(" (纯音乐)", "纯音乐")]
    [InlineData("【純音樂】", "純音樂")]
    [InlineData(" (インストゥルメンタル)", "インストゥルメンタル")]
    [InlineData(" (インスト)", "インスト")]
    [InlineData(" (カラオケ)", "カラオケ")]
    [InlineData(" (オフボーカル)", "オフボーカル")]
    [InlineData(" - Instrumental", "Instrumental")]
    [InlineData(" — Off Vocal Mix", "Off Vocal Mix")]
    [InlineData(" instrumental only", "instrumental only")]
    [InlineData(" (Instrumental) [2020 Remaster]", "Instrumental")]
    public void ConfirmsExplicitVersionAndSeparatesItFromTheVocalVersion(string annotation, string marker)
    {
        var track = Recording with { Title = Recording.Title + annotation };
        Assert.Equal(marker, ExplicitInstrumentalMetadata.TryExtractExplicitMarker(track.Title));
        var choice = Assert.IsType<AutomaticLyricsChoice>(ExplicitInstrumentalMetadata.TryConfirm(track, []));
        Assert.Equal(track, choice.Candidate.Track);
        Assert.Equal("Metadata", choice.Candidate.ProviderName);
        Assert.Equal("录音标题标记", choice.Candidate.SourceLabel);
        Assert.True(choice.Candidate.Instrumental);
        Assert.Empty(choice.Candidate.Content);
        Assert.True(choice.Assessment.Accepted);
        Assert.False(choice.Assessment.Synced);
        Assert.Equal(1.0, choice.MatchScore);
        Assert.False(MatchRules.SameRecordingVersion(track, Recording));
        Assert.False(AutomaticLyricsMatcher.Assess(Vocal(track)).Accepted);
    }

    [Theory]
    [InlineData("Instrumental")]
    [InlineData("(Instrumental)")]
    [InlineData(" - Instrumental")]
    [InlineData("Institute")]
    [InlineData("Synthetic (Institute)")]
    [InlineData("Synthetic Install")]
    [InlineData("Synthetic (Instant)")]
    [InlineData("Synthetic - Instrument")]
    [InlineData("Synthetic — Instinct")]
    [InlineData("Overture")]
    [InlineData("Main Title")]
    [InlineData("Synthetic (Interlude)")]
    [InlineData("Synthetic (Intro)")]
    [InlineData("Synthetic (Outro)")]
    [InlineData("Synthetic — Theme")]
    [InlineData("Synthetic (BGM)")]
    [InlineData("Synthetic - Suite")]
    [InlineData("Synthetic (Prologue)")]
    [InlineData("Synthetic - Epilogue")]
    [InlineData("Synthetic (Instrumental?")]
    public void UnmarkedOrGenericTitlesDoNotConfirmAnInstrumental(string title)
    {
        Assert.Null(ExplicitInstrumentalMetadata.TryExtractExplicitMarker(title));
        Assert.Null(ExplicitInstrumentalMetadata.TryConfirm(Recording with { Title = title }, []));
    }

    [Theory]
    [InlineData("Institute")]
    [InlineData("Install")]
    [InlineData("Instant")]
    [InlineData("Instrument")]
    [InlineData("Instinct")]
    public void WordsStartingWithInstDoNotBlockVocalLyrics(string word)
    {
        var track = Recording with { Title = Recording.Title + " (" + word + ")" };
        Assert.True(MatchRules.SameRecordingVersion(track, Recording));
        Assert.NotNull(AutomaticLyricsMatcher.Select(track, [Vocal(track)]));
    }

    [Fact]
    public void EligibleVocalEvidenceBlocksTheTitleFallbackEvenWhenTheMatcherRejectsTheLyrics()
    {
        var track = Recording with { Title = Recording.Title + " (Inst.)" };
        var candidate = new LyricsCandidate(1, track, null, "A synthetic line of untimed vocal lyrics", false);
        Assert.True(MatchRules.Score(track, candidate).Eligible);
        Assert.Null(AutomaticLyricsMatcher.Select(track, [candidate]));
        Assert.Null(ExplicitInstrumentalMetadata.TryConfirm(track, [candidate]));
        Assert.NotNull(ExplicitInstrumentalMetadata.TryConfirm(track, [Vocal(Recording)]));
    }

    [Fact]
    public void ProviderEvidenceTakesPriorityAndAppleSessionMetadataIsNormalized()
    {
        var track = Recording with { Title = Recording.Title + " (Off Vocal)" };
        var session = track with { Artist = track.Artist + " — " + track.Album, Album = "" };
        var provider = new LyricsCandidate(12, track, null, null, true);
        Assert.Same(provider, AutomaticLyricsMatcher.Select(session, [provider])?.Candidate);
        Assert.Null(ExplicitInstrumentalMetadata.TryConfirm(session, [provider]));
        Assert.Equal(track, ExplicitInstrumentalMetadata.TryConfirm(session, [])?.Candidate.Track);
    }

    static LyricsCandidate Vocal(Track track)
        => new(1, track, "[00:02]Synthetic opening line\n[01:20]Synthetic second line\n[02:30]Synthetic last line", null, false);
}
