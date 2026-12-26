using LumaLyrics.Core;
namespace LumaLyrics.Core.Tests;

public class TranslationTests
{
    [Fact]
    public void PlatformMachineIsOptionalInOldTranslationJson()
    {
        var translation = Align()!;
        var legacy = System.Text.Json.JsonSerializer.Serialize(translation);
        Assert.DoesNotContain("PlatformMachine", legacy);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<ChineseTranslation>(legacy)!.PlatformMachine);
        var marked = System.Text.Json.JsonSerializer.Serialize(translation with { PlatformMachine = true });
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ChineseTranslation>(marked)!.PlatformMachine);
    }

    [Theory]
    [InlineData(" (Bonus Track Version)", true)]
    [InlineData(" [Bonus Track Edition]", true)]
    [InlineData(" (Bonus Track)", false)]
    [InlineData(" Bonus Track Version", false)]
    [InlineData(" (Bonus Track Version) Part II", false)]
    public void OnlyExplicitTrailingBonusEditionsMatch(string suffix, bool expected)
    {
        Assert.Equal(expected, MatchRules.AlbumMatches("The Pier", "The Pier" + suffix));
        Assert.Equal(expected, MatchRules.CatalogAlbumMatches("The Pier", "The Pier" + suffix));
    }

    [Theory]
    [InlineData("Live")]
    [InlineData("Demo")]
    [InlineData("Re-Recorded")]
    public void BonusEditionDoesNotOverrideDifferentRecording(string version)
    {
        var target = new Track("Harbor Lights", "Sample Artist", "The Pier (Bonus Track Version)", 120000);
        var other = target with { Title = $"Harbor Lights ({version})", Album = "The Pier" };
        Assert.False(MatchRules.Score(target, new(1, other, null, null, false)).Eligible);
    }

    const string Original="[00:01]We sail home\n[00:03]Across the quiet bay\n[00:05]The stars will guide us";
    const string Chinese="[00:01]我们驶向家乡\n[00:03]穿过宁静海湾\n[00:05]星光为我们引路";
    const string JapaneseOriginal="[00:01]家へ帰ろう\n[00:03]静かな湾を渡る\n[00:05]星が道を照らす\n[00:07]グッバイ";
    static LyricsDocument Parse(string text)=>new LrcParser().Parse(text);
    static ChineseTranslation? Align(string local=Original,string source=Original,string translated=Chinese)=>TranslationAlignment.Align(Parse(local),Parse(source),Parse(translated),"Original test translation","https://example.org/own-fixture");
    [Fact] public void AlignsByOriginalContentInsteadOfBorrowingAnotherTimeline()
    {
        var local="[00:10]We sail home\n[00:20]\n[00:30]Across the quiet bay\n[00:50]The stars will guide us";
        var result=Align(local)!;Assert.NotNull(result);Assert.Equal(TranslationAlignment.Hash(local),result.SourceHash);
        Assert.Equal(new[]{0,2,3},result.Lines.Select(l=>l.GroupIndex));Assert.Equal("穿过宁静海湾",result.TextAt(2));Assert.Equal("",result.TextAt(1));
    }
    [Theory][InlineData("[00:01]We sail away\n[00:03]Across the quiet bay\n[00:05]The stars will guide us")]
    [InlineData("[00:01]We sail home\n[00:03]The stars will guide us\n[00:05]Across the quiet bay")]
    public void RejectsDifferentWordsOrOrderEvenWhenTimestampsMatch(string local)=>Assert.Null(Align(local));
    [Fact] public void RejectsIncompleteAndUntimedTranslations(){Assert.Null(Align(translated:"[00:01]我们驶向家乡\n[00:03]穿过宁静海湾"));Assert.Null(Align(translated:"我们驶向家乡\n穿过宁静海湾\n星光为我们引路"));}
    [Fact] public void RejectsAmbiguousTimestampNeighbors()=>Assert.Null(Align(source:"[00:01]We sail home\n[00:01.20]Across the quiet bay\n[00:05]The stars will guide us",translated:"[00:01.10]我们驶向家乡\n[00:01.20]穿过宁静海湾\n[00:05]星光为我们引路"));
    [Fact] public void AppliesEachFileOffsetBeforePairing()=>Assert.NotNull(Align(translated:"[offset:1000]\n[00:02]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:06]星光为我们引路"));
    [Fact] public void KeepsRepeatedRefrainsInOrder()
    {
        var r=Align("[00:01]We sail home\n[00:02]We sail home\n[00:03]Across the quiet bay","[00:11]We sail home\n[00:12]We sail home\n[00:13]Across the quiet bay","[00:11]我们驶向家乡\n[00:12]我们驶向家乡\n[00:13]穿过宁静海湾");Assert.Equal(3,r!.Lines.Count);
    }
    [Fact] public void SkipsExplicitCreditsButNeverTranslatesThem()=>Assert.NotNull(Align(source:"[00:00]作词 : Test\n"+Original,translated:"[00:00]翻译 : Test\n"+Chinese));
    [Theory]
    [InlineData("音频助理")]
    [InlineData("錄音工程師")]
    [InlineData("和声编写")]
    [InlineData("联合制作人")]
    [InlineData("Lead & Backing Vocals")]
    [InlineData("12- & 6-String Electric Guitars")]
    [InlineData("Mastering Engineer")]
    [InlineData("Recorded by")]
    [InlineData("附加制作")]
    [InlineData("低音吉他")]
    [InlineData("和声")]
    [InlineData("弦乐编写")]
    [InlineData("Drums & Percussion")]
    [InlineData("Published by")]
    [InlineData("Vocals by")]
    [InlineData("Background Vocals by")]
    [InlineData("Additional Vocal by")]
    [InlineData("Vocal Engineer")]
    [InlineData("Vocals Produced by")]
    [InlineData("Recorded at")]
    [InlineData("Repertoire Owner")]
    public void SkipsProductionCreditsOnlyWithALeadingLabelAndDelimiter(string label)
    {
        Assert.False(TranslationAlignment.IsLyricText($"  {label} : Test"));
        Assert.False(TranslationAlignment.IsLyricText($"{label}：Test"));
        Assert.True(TranslationAlignment.IsLyricText($"{label} takes me home: I remember"));
        Assert.True(TranslationAlignment.IsLyricText($"I remember {label}: we sail home"));
        Assert.True(TranslationAlignment.IsLyricText($"{label} takes me home"));
        Assert.NotNull(Align(source:$"[00:00]{label}：Test\n"+Original));
    }
    [Fact]
    public void IgnoresMissingVocalizationsAndMergesOnlyTranslatedText()
    {
        const string vocalization="(Oooh—ah, yeah!)";
        var source=Original+$"\n[00:02]{vocalization}\n[00:06](La-la, hmm!)";
        var local="[00:10]We sail home\n"+$"[00:10]{vocalization}\n"+
            "[00:30]Across the quiet bay\n[00:50]The stars will guide us\n[00:55](La-la, hmm!)";
        var result=Assert.IsType<ChineseTranslation>(Align(local,source));
        Assert.Equal(new[]{0,1,2},result.Lines.Select(line=>line.GroupIndex));
        Assert.Equal("我们驶向家乡",result.TextAt(0));
        Assert.Equal("",result.TextAt(3));
        Assert.Null(Align(source:source.Replace(vocalization,"Oh, I remember!")));
    }
    [Theory]
    [InlineData(20,17,true)]
    [InlineData(20,16,false)]
    public void ExplicitBlankTimestampsRequireAtLeastEightyFivePercentSubstantiveCoverage(int total,int translatedCount,bool accepted)
    {
        var original=string.Join("\n",Enumerable.Range(1,total).Select(i=>$"[00:{i:00}]Substantive line {i}"));
        var translation=string.Join("\n",Enumerable.Range(1,total).Select(i=>$"[00:{i:00}.10]"+(i<=translatedCount?$"第 {i} 行译文":"")));
        var result=Align(original,original,translation);
        if(accepted)
        {
            Assert.NotNull(result);
            Assert.Equal(translatedCount,result.Lines.Count);
            Assert.Equal("",result.TextAt(total-1));
        }
        else Assert.Null(result);
    }
    [Fact]
    public void RejectsUnusedTranslationsAndAmbiguousBlankTimestamps()
    {
        Assert.Null(Align(translated:Chinese+"\n[00:08]多余的译文"));
        Assert.Null(Align(Original+"\n[00:08]Here we belong",Original+"\n[00:08]Here we belong",
            Chinese+"\n[00:07.90]\n[00:08.10]"));
    }
    [Theory]
    [InlineData("01.10","02.10")]
    [InlineData("02.00","03.00")]
    public void RemovesRepeatedTranslationAtOriginalBlankAfterApplyingFileOffsets(string originalBlank,string translatedCopy)
    {
        var original="[offset:100]\n"+Original+$"\n[00:{originalBlank}]";
        var translated="[offset:1100]\n[00:02]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:06]星光为我们引路"
            +$"\n[00:{translatedCopy}]我們駛向家鄉！";

        var result=Assert.IsType<ChineseTranslation>(Align(original,original,translated));
        Assert.Equal(new[]{0,2,3},result.Lines.Select(line=>line.GroupIndex));
        Assert.Equal("我们驶向家乡",result.TextAt(0));
        Assert.Equal("",result.TextAt(1));
    }
    [Theory]
    [InlineData("01.10")]
    [InlineData("02.00")]
    public void RejectsDifferentTranslationAtOriginalBlank(string blank)
    {
        var original=Original+$"\n[00:{blank}]";
        Assert.Null(Align(original,original,Chinese+$"\n[00:{blank}]不同的额外译文"));
    }
    [Fact] public void RejectsInstrumentalPlaceholderAndOriginalLanguageCopy(){Assert.Null(Align(translated:Original));Assert.Null(Align(translated:"[00:01]暂无翻译\n[00:03]暂无翻译\n[00:05]暂无翻译"));Assert.Null(TranslationAlignment.Align(Parse(Original) with{Instrumental=true},Parse(Original),Parse(Chinese),"test","https://example.org"));}
    [Fact]
    public void PreservesShortLatinLoanwordInAnOtherwiseChineseTranslation()
    {
        var result=Assert.IsType<ChineseTranslation>(Align(JapaneseOriginal,JapaneseOriginal,Chinese+"\n[00:07]Goodbye"));
        Assert.Equal(4,result.Lines.Count);
        Assert.Equal("Goodbye",result.TextAt(3));
    }
    [Theory]
    [InlineData("さようなら")]
    [InlineData("Goodbye さようなら")]
    [InlineData("Goodbye 안녕")]
    public void RejectsDifferentUntranslatedKanaOrHangul(string line)
        =>Assert.Null(Align(JapaneseOriginal,JapaneseOriginal,Chinese+$"\n[00:07]{line}"));
    [Theory]
    [InlineData("[00:01]Going home\n[00:03]Across the bay\n[00:05]Starlight")]
    [InlineData(Chinese)]
    public void RejectsTranslationBelowSeventyPercentHanLines(string firstThreeLines)
    {
        var original=JapaneseOriginal+"\n[00:09]またね";
        Assert.Null(Align(original,original,firstThreeLines+"\n[00:07]Goodbye\n[00:09]See you"));
    }
    [Theory][InlineData("山川与海洋\n此刻星光明亮\n我们继续远行",true)][InlineData("君の声が聞こえる\n夜空を見上げる",false)][InlineData("사랑해 영원히",false)][InlineData("We sail home across the quiet bay",false)][InlineData("",false)]
    public void ClassifiesFromLyricScriptConservatively(string text,bool chinese)=>Assert.Equal(chinese,TranslationAlignment.IsChinese(text));
    [Fact] public void SourceHashDetectsEvenAnOffsetEdit()=>Assert.NotEqual(TranslationAlignment.Hash(Original),TranslationAlignment.Hash("[offset:100]\n"+Original));
    [Fact] public void MixedChineseLyricsDoNotGetDuplicateChineseTranslationRows()
    {
        var mixed=Parse("[00:01]我们驶向家乡\n[00:03]We sail home\n[00:05]星光会指引我们");Assert.False(TranslationAlignment.NeedsChineseTranslation(mixed,"我们驶向家乡"));Assert.True(TranslationAlignment.NeedsChineseTranslation(mixed,"We sail home"));
        var japanese=Parse("[00:01]君の声\n[00:03]世界");Assert.True(TranslationAlignment.NeedsChineseTranslation(japanese,"世界"));
    }
    [Fact] public void InstrumentalRecordingCannotAutomaticallyAcquireVocalWords()=>Assert.False(AutomaticLyricsMatcher.Assess(new(42,new("Own song (Instrumental)","Own artist","Own album",10000),Original,null,false)).Accepted);
    [Fact] public void MergesCompleteSourceLinesIntoAnExistingLocalGroupWithoutRetiming()
    {
        string local="[00:10]We sail home\n[00:10]Across the quiet bay\n[00:50]The stars will guide us";
        var result=Align(local)!;Assert.NotNull(result);Assert.Equal(2,result.Lines.Count);Assert.Equal("我们驶向家乡\n穿过宁静海湾",result.TextAt(0).Replace("\r\n","\n"));Assert.Equal(TranslationAlignment.Hash(local),result.SourceHash);
    }
    [Fact] public void NeverSplitsASourceTranslationByGuessingChineseWordBoundaries()
    {
        string source="[00:01]We sail home Across the quiet bay\n[00:05]The stars will guide us\n[00:08]Here we belong";
        string translated="[00:01]我们穿过宁静的海湾驶向家乡\n[00:05]星光为我们引路\n[00:08]这里是我们的归处";
        string local=Original+"\n[00:08]Here we belong";Assert.Null(Align(local,source,translated));
    }
}
