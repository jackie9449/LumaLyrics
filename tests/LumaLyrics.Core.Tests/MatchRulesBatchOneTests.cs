using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public sealed class MatchRulesBatchOneTests
{
    const string Title = "Fixture Track 101";
    const string Album = "Fixture Album 201";
    const string Duet = "Performer A & Guest B";
    static readonly Track Studio = new(Title, "Performer A", Album, 180000);

    static LyricsCandidate Candidate(Track track) => new(1, track,
        "[00:02]Synthetic line one\n[00:54]Synthetic line two\n[01:55]Synthetic line three", null, false);

    [Theory]
    [InlineData("×")]
    [InlineData(" × ")]
    [InlineData("✕")]
    [InlineData(" ✕ ")]
    public void CollaborationSymbolsSupportFullAndPartialCredits(string separator)
    {
        var collaboration = Studio with { Artist = $"Guest B{separator}Performer A", Album = Album + " [2021 Remaster]" };
        Assert.True(MatchRules.ArtistCreditsCover(Duet, collaboration.Artist, 0));

        var full = MatchRules.Score(collaboration, Candidate(Studio with { Artist = Duet }));
        Assert.True(full.Eligible, full.Reason);
        Assert.Equal(1, full.Score, 8);

        var partial = AutomaticLyricsMatcher.Select(collaboration, [Candidate(Studio with { DurationMs = 181000 })]);
        Assert.NotNull(partial);
        Assert.Equal(.92, partial.MatchScore, 8);
    }

    [Fact]
    public void LatinDiacriticsMatchWithoutChangingStoredTrackIdentity()
    {
        var accented = new Track("Fïxturé Tra\u0302ck 101", "Përfôrmér A", "Fixturê Álbum Ç 201", 180000);
        var plain = Studio with { Album = "Fixture Album C 201" };

        var candidate = Candidate(plain);
        var score = MatchRules.Score(accented, candidate);
        Assert.True(score.Eligible, score.Reason);
        Assert.Equal(1, score.Score, 8);
        Assert.Equal("fixturetrack101", MatchRules.Normalize(accented.Title));
        Assert.Equal("fïxturétrâck101|përfôrméra|fixturêálbumç201", accented.Fingerprint);
        Assert.NotEqual(plain.Fingerprint, accented.Fingerprint);
    }

    [Theory]
    [InlineData(" É / Ê Ö Ç ", "eeoc")]
    [InlineData("か\u3099 は\u309a, ガ パ", "がぱガパ")]
    [InlineData("漢 字 / 한 글", "汉字한글")]
    [InlineData("測試乾燥 / 乾坤", "测试干燥乾坤")]
    [InlineData("A\u030b / Æ\u0301", "aæ")]
    [InlineData("Ё Й / Е И", "ёйеи")]
    [InlineData("Æ/Œ/ẞ/Ø", "æœßø")]
    [InlineData("🧪 𠀀 É", "🧪𠀀e")]
    public void MatchingNormalizationPreservesOtherScripts(string value, string expected)
        => Assert.Equal(expected, MatchRules.Normalize(value));

    [Fact]
    public void ChineseScriptsMatchWithoutChangingStoredFingerprints()
    {
        var traditional = new Track("虛構乾燥樣本", "測試員甲", "實驗記錄", 180000);
        var simplified = new Track("虚构干燥样本", "测试员甲", "实验记录", 180000);
        Assert.Equal("虛構乾燥樣本|測試員甲|實驗記錄", traditional.Fingerprint);
        Assert.NotEqual(simplified.Fingerprint, traditional.Fingerprint);
        Assert.NotNull(AutomaticLyricsMatcher.Select(traditional, [Candidate(simplified)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(simplified, [Candidate(traditional)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(traditional with { Title = traditional.Title + " (現場)" },
            [Candidate(simplified with { Title = simplified.Title + " (现场)" })]));
    }

    [Fact]
    public void MarkedKanaAndRomanizedVowelsRetainTheirReadings()
    {
        Assert.NotEqual(MatchRules.Normalize("が"), MatchRules.Normalize("か"));
        Assert.NotEqual(MatchRules.Normalize("ぱ"), MatchRules.Normalize("は"));
        Assert.False(JapaneseKana.SameReading("が", "カ"));
        Assert.False(JapaneseKana.SameReading("ぱ", "ハ"));
        Assert.True(JapaneseKana.SameReading("ぱ", "パ"));
        Assert.True(JapaneseKana.HasMarkedVowel("Ga\u0304pa"));
        Assert.Equal("ガーパ", JapaneseKana.SearchKatakana("Gāpa"));
        Assert.True(JapaneseKana.SameReading("Gāpa", "ガーパ"));
    }

    [Theory]
    [InlineData(" (Remaster)")]
    [InlineData(" (Remastered)")]
    [InlineData(" [2021 Remaster]")]
    [InlineData(" (50th Anniversary / Deluxe)")]
    [InlineData(" [21st Anniversary]")]
    [InlineData(" (Deluxe Version)")]
    [InlineData(" (Special Edition) [Expanded Edition] (Super Deluxe Edition)")]
    [InlineData(" [Super Deluxe] - EP")]
    [InlineData(" - Single [Deluxe Edition]")]
    public void StudioAlbumEditionsCountAsTheSameRelease(string suffix)
    {
        var edition = Studio with { Album = Album + suffix };
        Assert.True(MatchRules.AlbumMatches(Album, edition.Album));
        Assert.True(MatchRules.CatalogAlbumMatches(edition.Album, Album));
        Assert.True(MatchRules.SameRecordingVersion(Studio, edition));

        var score = MatchRules.Score(Studio, Candidate(edition));
        Assert.True(score.Eligible, score.Reason);
        Assert.Equal(1, score.Score, 8);
    }

    [Theory]
    [InlineData(" (Remaster)")]
    [InlineData(" [2021 Remastered]")]
    [InlineData(" - 2021 Remaster")]
    [InlineData(" (リマスター)")]
    [InlineData(" (rimasutā)")]
    [InlineData(" (rimasuta)")]
    public void ExplicitRemasterTitleTagsAreCompatibleWithTheStudioTrack(string tag)
    {
        var remastered = Studio with { Title = Title + tag };
        Assert.True(MatchRules.SameRecordingVersion(Studio, remastered));
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio, [Candidate(remastered)]));
    }

    [Theory]
    [InlineData(" (Live)")]
    [InlineData(" (Remix)")]
    [InlineData(" (Acoustic)")]
    [InlineData(" (Instrumental)")]
    [InlineData(" (Rerecorded)")]
    [InlineData(" (現場)")]
    [InlineData(" (重录)")]
    [InlineData(" (伴奏)")]
    [InlineData(" (ライヴ)")]
    [InlineData(" (リミックス)")]
    [InlineData(" (アコースティック)")]
    [InlineData(" (インストゥルメンタル)")]
    public void DifferentRecordingVersionsStaySeparate(string tag)
    {
        var version = Studio with { Album = Album + tag + " [2021 Remaster]" };
        Assert.False(MatchRules.SameRecordingVersion(Studio, version));
        Assert.False(MatchRules.AlbumMatches(Album, version.Album));
        Assert.False(MatchRules.CatalogAlbumMatches(Album, version.Album));
        Assert.False(MatchRules.Score(Studio, Candidate(version)).Eligible);
    }

    [Theory]
    [InlineData(" (Highlights)")]
    [InlineData(" (Original 2024 Example City Cast Recording)")]
    [InlineData(" (Deluxe Remix Edition)")]
    [InlineData(" (Deluxe]")]
    public void UnrecognizedAlbumLabelsRemainPartOfTheAlbumName(string suffix)
    {
        Assert.False(MatchRules.AlbumMatches(Album, Album + suffix));
        Assert.False(MatchRules.CatalogAlbumMatches(Album, Album + suffix));
    }

    [Fact]
    public void AlbumEditionStrippingPreservesTheLastNonemptyName()
    {
        Assert.True(MatchRules.AlbumMatches("(Deluxe)", "(Deluxe) [2021 Remaster]"));
        Assert.True(MatchRules.CatalogAlbumMatches("(Deluxe)", "(Deluxe) [2021 Remaster]"));
        Assert.False(MatchRules.AlbumMatches("", "(Deluxe)"));
        Assert.False(MatchRules.CatalogAlbumMatches("---", "--- [2021 Remaster]"));
    }

    [Theory]
    [InlineData(" [2021 Remaster] - EP", " - Single (Deluxe)")]
    [InlineData(" - EP (Deluxe)", " [2021 Remaster] - Single")]
    public void ConflictingReleaseSuffixesCannotCorroboratePartialCredits(string ep, string single)
    {
        var local = Studio with { Artist = Duet, Album = Album + ep };
        var source = Studio with { Album = Album + single };
        Assert.False(MatchRules.AlbumMatches(local.Album, source.Album));
        Assert.False(MatchRules.CatalogAlbumMatches(local.Album, source.Album));
        Assert.False(MatchRules.Score(local, Candidate(source)).Eligible);
    }

    [Fact]
    public void ShortenedCastAlbumStillRequiresMatchingCastEvidence()
    {
        var local = Studio with { Artist = Duet, Album = Album + " (Original 2024 Example City Cast)" };
        var source = Studio with { Artist = Duet + ", " + Album + " Original Example City Cast" };
        Assert.NotNull(AutomaticLyricsMatcher.Select(local, [Candidate(source)]));
        Assert.Null(AutomaticLyricsMatcher.Select(local, [Candidate(source with { Album = Album + " (Highlights)" })]));
    }

    [Theory]
    [InlineData(" feat. Guest B")]
    [InlineData(" featuring Guest B")]
    [InlineData(" ft. Guest B")]
    [InlineData(" (with Guest B)")]
    [InlineData("[FEAT. Guest B]")]
    public void TitleCreditsCanMatchArtistCreditsInEitherDirection(string credit)
    {
        var annotated = Studio with { Title = Title + credit };
        var artistCredit = Studio with { Artist = Duet };
        Assert.NotNull(AutomaticLyricsMatcher.Select(annotated, [Candidate(artistCredit)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(artistCredit, [Candidate(annotated)]));
    }

    [Theory]
    [InlineData("Performer A(feat.Guest B)", "Guest B")]
    [InlineData("Performer A(ft. Guest B)", "Guest B")]
    [InlineData("Performer A (feat. Guest B & Guest C)", "Guest B & Guest C")]
    [InlineData("Performer A[feat测试歌手乙]", "测试歌手乙")]
    [InlineData("Performer A(featテストゲスト)", "テストゲスト")]
    [InlineData("Performer A feat.Guest B", "Guest B")]
    public void InlineFeaturedArtistsSupportExactAndPartialCredits(string artist, string guests)
    {
        string fullCredit = guests + " & Performer A";
        Assert.True(MatchRules.ArtistCreditsCover(artist, fullCredit, 0));
        var local = Studio with { Artist = artist };
        var full = MatchRules.Score(local, Candidate(Studio with { Artist = fullCredit }));
        Assert.True(full.Eligible, full.Reason);
        Assert.Equal(1, full.Score, 8);
        var partial = MatchRules.Score(local, Candidate(Studio));
        Assert.True(partial.Eligible, partial.Reason);
        Assert.Equal(.92, partial.Score, 8);
    }

    [Theory]
    [InlineData(" (feat.Guest B)", "")]
    [InlineData(" ft.Guest B", "")]
    [InlineData(" (with Guest B) [Fixture Edition]", " [Fixture Edition]")]
    [InlineData(" [ft.Guest B] (Remix)", " (Remix)")]
    public void DuplicateTitleCreditKeepsExactArtistAndSeparateEdition(string annotation, string edition)
    {
        var local = Studio with { Title = Title + annotation, Artist = "Performer A(feat.Guest B)" };
        var source = Studio with { Title = Title + edition, Artist = Duet, Album = "Another fixture album" };
        var match = MatchRules.Score(local, Candidate(source));
        Assert.True(match.Eligible, match.Reason);
        Assert.Equal(.90, match.Score, 8);
        Assert.False(MatchRules.Score(local, Candidate(source with { Title = source.Title + " (Live)" })).Eligible);
    }

    [Theory]
    [InlineData(" - Remix")]
    [InlineData(" — Live")]
    public void TrailingCreditPreservesVersionSuffixAndHyphenatedGuest(string version)
    {
        var annotated = Studio with { Title = Title + " feat.Guest-B" + version };
        Assert.False(MatchRules.Score(annotated, Candidate(Studio)).Eligible);

        var sameVersion = Studio with { Title = Title + version, Artist = "Performer A & Guest-B" };
        var score = MatchRules.Score(annotated, Candidate(sameVersion));
        Assert.True(score.Eligible, score.Reason);
        Assert.Equal(1, score.Score, 8);
    }

    [Theory]
    [InlineData("Fixture Features Group")]
    [InlineData("Fixture Left Group")]
    [InlineData("Performer A (CV: Singer B & Singer C)")]
    public void OrdinaryNamesAndRoleNotesRemainSingleCredits(string artist)
    {
        Assert.Equal(artist, Assert.Single(MatchRules.SplitArtistCredits(artist)));
        var local = Studio with { Artist = artist };
        Assert.False(MatchRules.Score(local, Candidate(Studio with { Artist = "Singer B" })).Eligible);
    }

    [Fact]
    public void TwoAnnotatedTitlesRequireCompatibleGuestCredits()
    {
        var local = Studio with { Title = Title + " (with Guest B)" };
        Assert.True(MatchRules.Score(local, Candidate(Studio with { Title = Title + " feat. Guest B" })).Eligible);
        Assert.False(MatchRules.Score(local, Candidate(Studio with { Title = Title + " feat. Guest C" })).Eligible);
        Assert.False(MatchRules.Score(local, Candidate(Studio with { Artist = "Performer A & Guest C" })).Eligible);
    }

    [Fact]
    public void BareWithStaysPartOfTheTitleAndExactTitlesKeepTheirArtistFields()
    {
        var local = Studio with { Title = "Fixture Dance With Me" };
        Assert.False(MatchRules.Score(local, Candidate(Studio with { Title = "Fixture Dance", Artist = "Performer A & Me" })).Eligible);

        var annotated = Studio with { Title = Title + " feat. Guest B" };
        Assert.False(MatchRules.Score(annotated, Candidate(annotated with { Artist = "Guest B" })).Eligible);
    }

    [Fact]
    public void FeaturedTitleAndArtistReadingsStillRequireAlbumAndDurationEvidence()
    {
        var local = Studio with { Title = "Gāpa (with Guest B)", Artist = "Kapoka" };
        var source = Studio with { Title = "ガーパ", Artist = "カポカ × Guest B", Album = Album + " (Deluxe)" };
        var score = MatchRules.Score(local, Candidate(source));
        Assert.True(score.Eligible, score.Reason);
        Assert.True(score.UsesJapaneseReading);
        Assert.False(MatchRules.Score(local, Candidate(source with { DurationMs = 182001 })).Eligible);
        Assert.False(MatchRules.Score(local, Candidate(source with { Album = "Fixture Album 202" })).Eligible);
    }

    [Theory]
    [InlineData(" (extrait de " + Album + ")")]
    [InlineData(" (From \"" + Album + " [Deluxe Edition]\")")]
    [InlineData(" (From '" + Album + "')")]
    [InlineData(" (FROM " + Album + " (Special Edition))")]
    public void ExtractTitleCanBeConfirmedByEitherTracksAlbum(string suffix)
    {
        var annotated = Studio with { Title = Title + suffix, Album = "Fixture Compilation 301" };
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio, [Candidate(annotated)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(annotated, [Candidate(Studio)]));
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio with { Album = annotated.Album },
            [Candidate(annotated with { Album = Album })]));
    }

    [Theory]
    [InlineData(" (extrait de Fixture Album 202)")]
    [InlineData(" (From \"Fixture Album 202\")")]
    public void ExtractWithAnUnmatchedSubtitleNeedsMatchingAlbumsAndCloseDurations(string suffix)
    {
        var annotated = Studio with { Title = Title + suffix, Album = Album + " (Deluxe)", DurationMs = 182000 };
        Assert.NotNull(AutomaticLyricsMatcher.Select(Studio, [Candidate(annotated)]));
        Assert.False(MatchRules.Score(Studio, Candidate(annotated with { Album = "Fixture Album 203" })).Eligible);
        Assert.False(MatchRules.Score(Studio, Candidate(annotated with { DurationMs = 182001 })).Eligible);
        Assert.False(MatchRules.Score(Studio, Candidate(annotated with { DurationMs = null })).Eligible);
        Assert.False(MatchRules.Score(Studio with { Album = "" }, Candidate(annotated with { Album = "" })).Eligible);
        Assert.False(MatchRules.Score(Studio, Candidate(annotated with { Title = "Fixture Track 102" + suffix })).Eligible);
    }
}
