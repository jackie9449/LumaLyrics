using System.Net;
using System.Text.Json;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure.Tests;

public class NetEaseRecordingTests
{
    static readonly Track Local=new("Own original","Singer A & Singer B","Own album - EP",180000);
    [Theory]
    [InlineData("Singer B & Composer & Singer A","Own album",180400,true)]
    [InlineData("Singer B & Composer","Own album",180400,false)]
    [InlineData("Singer B & Composer & Singer A","Other album",180400,false)]
    [InlineData("Singer B & Composer & Singer A","Own album",183000,false)]
    public void ExtraCreditsRequireSameTitleAlbumAndPreciseDuration(string artist,string album,double duration,bool accepted)
    {Assert.Equal(accepted,NetEaseTranslationProvider.RecordingMatches(Local,Local with{Artist=artist,Album=album,DurationMs=duration}));}

    [Theory]
    [InlineData(.80, true, "Own album", 183000, true)]
    [InlineData(.7999999999, true, "Own album", 183000, true)]
    [InlineData(.82, true, "Own album", 183000, true)]
    [InlineData(.88, true, "Other album", 182000, true)]
    [InlineData(.82, true, "Other album", 182001, false)]
    [InlineData(.82, false, "Own album", 183000, false)]
    [InlineData(.799, true, "Own album", 183000, false)]
    public void ScoredRecordingRequiresEligibilityAndAlbumOrCloseDuration(double score, bool eligible,
        string album, double duration, bool accepted)
    {
        // Core checks partial credits within one second. Supply scores directly to exercise the provider's cutoff.
        var candidate = new LyricsCandidate(91, Local with { Album = album, DurationMs = duration }, null, null, false);
        Assert.Equal(accepted, NetEaseTranslationProvider.ScoreConfirmsRecording(Local, new(candidate, score, eligible, "")));
    }

    [Fact]
    public void ConflictingAlbumAndLongerDurationRejectAnOtherwiseEligibleRecording()
    {
        var source = Local with { Album = "Other album", DurationMs = 182001 };
        var score = MatchRules.Score(Local, new(91, source, null, null, false));
        Assert.True(score.Eligible);
        Assert.Equal(.80, score.Score, 8);
        Assert.False(NetEaseTranslationProvider.RecordingMatches(Local, source));
        Assert.True(NetEaseTranslationProvider.RecordingMatches(Local, source with { DurationMs = 182000 }));
        Assert.True(NetEaseTranslationProvider.RecordingMatches(Local, source with { Album = Local.Album }));
    }

    sealed class Handler(string lyric,bool noLyric=false,string? artist=null,bool uncollected=false):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            object value;
            if (request.RequestUri!.AbsolutePath.Contains("search"))
            {
                var songs = new[] { new { id = 91, name = Local.Title, artists = new[] { new { name = artist ?? Local.Artist } },
                    album = new { name = Local.Album }, duration = Local.DurationMs } };
                string query = Uri.EscapeDataString($"{Local.Title} {Local.Artist}");
                if (!request.RequestUri.Query.StartsWith($"?s={query}&", StringComparison.Ordinal)) songs = [];
                value = new { code = 200, result = new { songs } };
            }
            else
            {
                value = new { code = 200, nolyric = noLyric, uncollected, lrc = new { lyric } };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))});
        }
    }
    [Fact]
    public async Task SourceThatListsOneSingerKeepsItsActualCreditThroughCacheRevalidation()
    {
        const string raw = "[00:10]We sail away\n[01:20]The stars lead us home\n[02:00]We reach the quiet shore";
        using var provider = new NetEaseTranslationProvider(new Handler(raw, artist:"Singer A"), TimeSpan.Zero);
        var match = Assert.Single(await provider.LookupAsync(Local, default));
        var original = match.OriginalCandidateFor(Local);
        Assert.Equal("Singer A", original.Track.Artist);
        Assert.Same(original, AutomaticLyricsMatcher.Select(Local, [original])?.Candidate);

        var binding = new LyricsBinding("b", "t", raw, original.SourceLabel, false, 0, false, ProviderJson:original.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, Local));
        Assert.False(LibraryPrefetcher.QualityOf(binding, Local with { Album = "Different release" }));
    }
    [Theory]
    [InlineData("[99:00.00]纯音乐，请欣赏",true)]
    [InlineData("[00:03]纯音乐",true)]
    [InlineData("[00:03]純音樂，無歌詞",true)]
    [InlineData("[00:03]此歌曲为没有填词的纯音乐，请您欣赏",true)]
    [InlineData("[00:03]此歌曲为没有填词的纯音乐，请欣赏",true)]
    [InlineData("[00:03]Instrumental",true)]
    [InlineData("[00:03]Instrumental only",true)]
    [InlineData("[00:03]Pure music",true)]
    [InlineData("[00:01]We sing\n[00:05]纯音乐，请欣赏",false)]
    [InlineData("[00:00.00] 作词 : 无\n[00:01.00-1] 作曲 : Composer A",false)]
    [InlineData("[00:00.00-1] 作曲 : Composer A\n[00:04]Synthetic vocal line\n[00:05.00]纯音乐，请欣赏",false)]
    [InlineData("[00:00.00-1] 作曲 Composer A\n[00:05.00]纯音乐，请欣赏",false)]
    [InlineData("作词 : 无\n[00:00:00-1][00:01] 錄音：Engineer A\n[00:05.00]純音樂，請欣賞",true)]
    public async Task ANoticeMustDescribeTheWholeResponseToConfirmInstrumental(string raw,bool instrumental)
    {
        using var provider=new NetEaseTranslationProvider(new Handler(raw,true),TimeSpan.Zero);
        var result=await provider.LookupAsync(Local,default);
        Assert.Equal(instrumental,NetEaseRecording.IsExplicitInstrumental(raw));
        var candidate=Assert.Single(result).OriginalCandidate;Assert.Equal(instrumental,candidate.Instrumental);
        if(instrumental)
        {
            Assert.Empty(candidate.Content);var binding=new LyricsBinding("b","t","",candidate.SourceLabel,false,0,true,false,candidate.RawJson);
            Assert.True(LibraryPrefetcher.QualityOf(binding,Local));
        }
        else Assert.Equal(raw, candidate.Content);
    }

    [Theory]
    [InlineData("",true,false,true)]
    [InlineData(" \r\n ",true,false,true)]
    [InlineData("[00:00.00-1] 作曲 : Composer A",true,false,true)]
    [InlineData("",true,true,false)]
    [InlineData("[00:00.00-1] 作曲 : Composer A",true,true,false)]
    [InlineData("",false,false,false)]
    public async Task NoLyricFlagRequiresACollectedResponseWithoutVocalText(string raw,bool noLyric,bool uncollected,bool accepted)
    {
        using var provider=new NetEaseTranslationProvider(new Handler(raw,noLyric,uncollected:uncollected),TimeSpan.Zero);
        var result=await provider.LookupAsync(Local,default);
        Assert.False(NetEaseRecording.IsExplicitInstrumental(raw));
        if(!accepted){Assert.Empty(result);return;}

        var match=Assert.Single(result);
        var candidate=match.OriginalCandidate;
        Assert.True(candidate.Instrumental);
        Assert.Empty(candidate.Content);
        Assert.Equal(NetEaseRecording.NoLyricEvidence,match.InstrumentalEvidence);
        var binding=new LyricsBinding("b","t",candidate.Content,candidate.SourceLabel,false,0,true,ProviderJson:candidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding,Local));
        Assert.False(LibraryPrefetcher.QualityOf(binding,Local with{Title="Different synthetic track"}));
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=candidate.RawJson.Replace("nolyric:true","nolyric:false")},Local));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task InstrumentalEvidenceWithStructuredCreditsPassesLookupAndCacheValidation(int creditCount)
    {
        string[] credits =
        [
            "[00:00.00] 作词 : 无",
            "[00:01.00-1] 作曲 : Composer A",
            "[00:02.00] 编曲 : Arranger A",
            "[00:03.00] 制作人 : Producer A"
        ];
        string raw = "[ti:Synthetic recording]\r\n[re:Synthetic LRC]\r\n\r\n"
            + string.Join("\r\n", credits.Take(creditCount)) + "\r\n[00:05.00]纯音乐，请欣赏";
        using var provider = new NetEaseTranslationProvider(new Handler(raw), TimeSpan.Zero);

        var match = Assert.Single(await provider.LookupAsync(Local, default));
        var candidate = match.OriginalCandidate;
        Assert.True(candidate.Instrumental);
        Assert.Empty(candidate.Content);
        Assert.Equal(raw, match.InstrumentalEvidence);

        var binding = new LyricsBinding("b", "t", candidate.Content, candidate.SourceLabel, false, 0, true, ProviderJson: candidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, Local));
    }

    [Theory]
    [InlineData("[00:00.00-1] 作词 : Composer A\n[00:00.00-1] 作曲 : Composer B")]
    [InlineData("\r\n [00:00:00-1] 作詞：Composer A\r\n\t\r\n[00:00-2] 製作人：Producer A\r\n")]
    public async Task CreditsOnlyPlaceholderReportsMatchedRecordingWithoutLyrics(string raw)
    {
        using var provider = new ResilientLyricsProvider(new EmptyPrimary(), new NetEaseTranslationProvider(new Handler(raw), TimeSpan.Zero));

        var result = await provider.CompleteLookupAsync(Local, null, default);
        Assert.Empty(result);
        Assert.NotNull(result.TranslationCandidates);
        Assert.Empty(result.TranslationCandidates);
        Assert.Empty(result.UnavailableSources);
        Assert.Equal(LyricsCatalogStatus.MatchedWithoutLyrics, result.CatalogStatus);
        Assert.Equal("已找到对应曲目，但来源未提供原词", LyricsLookupDiagnosis.Describe(Local, result));
    }

    sealed class EmptyPrimary : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
