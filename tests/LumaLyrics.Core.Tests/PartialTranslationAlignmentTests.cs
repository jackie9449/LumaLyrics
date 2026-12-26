using LumaLyrics.Core;

namespace LumaLyrics.Core.Tests;

public class PartialTranslationAlignmentTests
{
    static string[] Verse(int count=30) => Enumerable.Range(1,count)
        .Select(i=>$"We walk beside the silent harbor under star number {i}").ToArray();

    static LyricsDocument Parse(string[] lines, int shift=0) => new LrcParser().Parse(
        string.Join("\n",lines.Select((line,i)=>$"[00:{i+1+shift:00}]{line}")));

    static string[] Chinese(int count) => Enumerable.Range(1,count).Select(i=>$"第{i}行中文译文").ToArray();

    static PartialTranslationAlignment? Partial(string[] local,string[] source,string[]? translated=null,
        double? limit=null,int shift=0) => TranslationAlignment.AlignPartial(Parse(local),Parse(source,shift),
            Parse(translated??Chinese(source.Length),shift),"Fixture","https://example.org",maximumOriginalTimeDifferenceMs:limit);

    [Fact]
    public void MissingThreeShortOutroLinesKeepsLocalDocumentAndStrictRejection()
    {
        var source=Verse(44);
        string[] local=[..source,"Feel","Feel","Feel"];
        Assert.Null(TranslationAlignment.Align(Parse(local),Parse(source),Parse(Chinese(44)),"Fixture",""));
        var result=Partial(local,source)!;
        Assert.Equal((44,47),(result.MatchedLineCount,result.TotalLineCount));
        Assert.Equal(TranslationAlignment.Hash(Parse(local).Raw),result.Translation.SourceHash);
        Assert.Equal(44,result.Translation.Lines.Count);
        Assert.Contains("局部对应",result.Translation.Review);
        Assert.Contains("44/47",result.Translation.Review);
        Assert.Equal("第44行中文译文",result.Translation.TextAt(43));
        for (int i=44;i<47;i++) Assert.Empty(result.Translation.TextAt(i));
    }

    [Fact]
    public void RejectsMissingSpokenIntroAndOversizedSingleGap()
    {
        var local=Verse(24);
        Assert.Null(Partial(local,local[16..]));
        Assert.Null(Partial([new string('a',200),..local],local));
        var longer=Verse(44);
        Assert.Null(Partial(["Go","Come","Wait","Stop",..longer],longer));
        Assert.Null(Partial([..longer[..12],"Come","Stop",..longer[12..]],longer));
        var many=longer.ToList();
        foreach (int i in new[] { 40,30,20,10 }) many.Insert(i,"Feel");
        Assert.Null(Partial(many.ToArray(),longer));
    }

    [Fact]
    public void RepeatedOccurrenceIsRejectedBeforeTimeWindowCanSelectIt()
    {
        var source=Verse();
        source[8]="Come with me";
        string[] local=[..source[..8],"Come with me",..source[8..]];
        Assert.Null(Partial(local,source));
        Assert.Null(Partial(local,source,limit:1000));
        Assert.Null(Partial(source,local));
        Assert.Null(Partial([..source[..10],..source[8..]],source));
    }

    [Theory]
    [InlineData("I can trust you","I can't trust you")]
    [InlineData("He killed her","She killed him")]
    [InlineData("Only 12 days left","Only 13 days left")]
    [InlineData("Only one day","Only two days")]
    [InlineData("This is bullshit","This is b*****t")]
    [InlineData("This is bullshit","This is c******t")]
    [InlineData("This is bullshit","This is b******s")]
    [InlineData("This is bullshit","This was b******t")]
    [InlineData("This is b******t","This is bullshit")]
    [InlineData("This is bullshit","Th** is b******t")]
    public void UnsafeChangesNeverPair(string left,string right)
    {
        var local=Verse(); var source=Verse();
        local[10]=left; source[10]=right;
        Assert.Null(Partial(local,source));
    }

    [Theory]
    [InlineData("I need sex","I need ***")]
    [InlineData("I need drugs","I need ***")]
    [InlineData("I lost","I've lost")]
    [InlineData("We realised","We realized")]
    public void UnsupportedSubstitutionLeavesAnIsolatedHole(string left,string right)
    {
        var local=Verse(); var source=Verse();
        local[10]=left; source[10]=right;
        var result=Partial(local,source)!;
        Assert.Equal(29,result.MatchedLineCount);
        Assert.Empty(result.Translation.TextAt(10));
        Assert.Equal(Chinese(30)[11],result.Translation.TextAt(11));
        local[11]=left;source[11]=right;
        Assert.Null(Partial(local,source));
    }

    [Theory]
    [InlineData("This is bullshit","This is b******t")]
    [InlineData("This is bullshit","This is bul***it")]
    [InlineData("My saviour","My savior")]
    [InlineData("My colors","My colours")]
    [InlineData("My neighbours","My neighbors")]
    [InlineData("The sky is grey","The sky is gray")]
    [InlineData("I apologise","I apologize")]
    public void ControlledWordPairsAreAcceptedOnlyByPartial(string left,string right)
    {
        var local=Verse(); var source=Verse();
        local[10]=left; source[10]=right;
        Assert.Null(TranslationAlignment.Align(Parse(local),Parse(source),Parse(Chinese(30)),"Fixture",""));
        Assert.Equal(Chinese(30)[10],Partial(local,source)!.Translation.TextAt(10));
    }

    [Fact]
    public void MaskNeedsAdjacentExactSupport()
    {
        var local=Verse(); var source=Verse();
        local[0]="This is bullshit";source[0]="This is b******t";
        local[1]="My saviour";source[1]="My savior";
        Assert.Null(Partial(local,source));
    }

    [Fact]
    public void CoverageCountsOnlyFinalNonCopiedHanLines()
    {
        var source=Verse(20);
        string[] local=[..source,"Feel"];
        var chinese=Chinese(20);
        chinese[0]="";
        Assert.NotNull(Partial(local,source,chinese));
        chinese[1]=source[1];
        Assert.NotNull(TranslationAlignment.Align(Parse(source),Parse(source),Parse(chinese),"Fixture",""));
        Assert.Null(Partial(local,source,chinese));
        chinese[1]=chinese[2]="";
        Assert.NotNull(TranslationAlignment.Align(Parse(source),Parse(source),Parse(chinese),"Fixture",""));
        Assert.Null(Partial(local,source,chinese));
        Assert.Null(Partial([..source,"Feel","Feel","Feel"],source,chinese));
    }

    [Fact]
    public void SourceCoverageIsMeasuredIndependentlyFromLocalCoverage()
    {
        var source=Verse(20);
        Assert.NotNull(Partial(source[..17],source)); // 17/20, exactly 85%
        Assert.Null(Partial(source[..16],source[..19])); // 16/19, despite translating every local row
    }

    [Fact]
    public void SourceValidationCannotBeBypassedWithLocalGaps()
    {
        var source=Verse(20);
        var local=Parse([..source,"Feel"]);
        var origin=Parse(source);
        var raw=Parse(Chinese(20)).Raw;
        foreach (var invalid in new[] { raw+"\n[00:25]多余译文", raw+"\n[00:01.1]歧义",
            raw.Replace("第1行中文译文","暂无翻译"),raw.Replace("[00:01]","[00:01.5]") })
            Assert.Null(TranslationAlignment.AlignPartial(local,origin,new LrcParser().Parse(invalid),"Fixture",""));
        var shifted=new LrcParser().Parse(raw.Replace("[00:01]","[00:01.1]"));
        Assert.NotNull(TranslationAlignment.AlignPartial(local,origin,shifted,"Fixture",""));
        Assert.Null(TranslationAlignment.AlignPartial(local,origin,shifted,"Fixture","",exactSourceTimes:true));
        var omitted=new LrcParser().Parse(raw[(raw.IndexOf('\n')+1)..]);
        Assert.Null(TranslationAlignment.AlignPartial(local,origin,omitted,"Fixture",""));
        Assert.NotNull(TranslationAlignment.AlignPartial(local,origin,omitted,"Fixture","",allowUntranslatedSourceLines:true));
    }

    [Fact]
    public void ShortSongsRequireStrictAlignmentAndTimingLimitsStillApply()
    {
        var shortSong=Verse(9);
        var variant=shortSong.ToArray();
        shortSong[3]="My saviour";variant[3]="My savior";
        Assert.Null(Partial(shortSong,variant));
        var source=Verse(20);
        Assert.NotNull(Partial([..source,"Feel"],source,limit:2000,shift:2));
        Assert.Null(Partial([..source,"Feel"],source,limit:2000,shift:3));
    }

    [Fact]
    public void MergesOnlyCompleteGroupsAndKeepsBlankIndexes()
    {
        var source=Verse(20);
        string[] local=["",source[0]+" "+source[1],..source[2..],"Feel"];
        var result=Partial(local,source)!.Translation;
        Assert.Empty(result.TextAt(0));
        Assert.Equal($"第1行中文译文{Environment.NewLine}第2行中文译文",result.TextAt(1));
        Assert.Equal("第3行中文译文",result.TextAt(2));
        Assert.Null(Partial(source,local));
        Assert.Null(Partial(local,source,limit:0));
    }
}
