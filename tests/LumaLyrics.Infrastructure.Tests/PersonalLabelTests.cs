using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class PersonalLabelTests
{
    static readonly Track Local = new("Garden - Blue -", "Test Singer", "Garden - Blue - - Single", 180000);
    static readonly Track Native = new("庭園物語:青空", "試験歌手", "庭園物語:青空 - Single", 180000);
    const string Attribution = "Example Circle是日本女歌手、声优試験歌手 （Test Singer）的个人厂牌";
    const string Lyrics = "[00:10.00]そらを見上げた\n[00:40.00]どこまでも青い\n[01:20.00]ここから歩こう\n[02:40.00]未来への手紙";
    const string Translation = "[00:10.00]抬头看天\n[00:40.00]一片蔚蓝\n[01:20.00]从这里出发\n[02:40.00]寄往未来的信";

    [Fact]
    public async Task VerifiedSingleUsesOneRelatedVocalAndKeepsItsTranslationAndProof()
    {
        using var source = Provider("ok");
        var found = Assert.IsType<TranslationCandidate>(await source.FindPersonalLabelAsync(Local, default));
        Assert.Equal(32, found.Id);
        Assert.Equal(Translation, found.Translated);
        var original = found.OriginalCandidate;
        var saved = JsonSerializer.Deserialize<NetEaseOriginal>(original.RawJson!)!;
        var proof = saved.ReleaseEvidence!;
        Assert.True(proof.Confirm(original, 23)?.Confirms(Local, original));
        Assert.Null(proof.Confirm(original, 24));
        Assert.Null(proof.Confirm(original with { Id = 34 }, 23));
        Assert.Null((proof with { PersonalLabel = proof.PersonalLabel! with { Attribution = "unrelated" } }).Confirm(original, 23));
        Assert.Null(AutomaticLyricsMatcher.Select(Local with { Artist = "Other" }, [original]));
    }

    [Fact]
    public async Task PreferTheVerifiedSingleWhenItsOwnLyricsAreUsable()
    {
        using var source = Provider("usable-original");
        var direct = await source.FindPersonalLabelAsync(Local, default);
        Assert.Equal(31, direct?.Id);
        Assert.Null(direct?.ReleaseEvidence?.PersonalLabel);
        Assert.NotNull(AutomaticLyricsMatcher.Select(Local, [direct!.OriginalCandidate]));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("ambiguous-anchor")]
    [InlineData("wrong-owner")]
    [InlineData("wrong-label")]
    [InlineData("mention")]
    [InlineData("other-series")]
    [InlineData("other-song")]
    [InlineData("different-duration")]
    [InlineData("different-id")]
    [InlineData("instrumental-only")]
    [InlineData("credits-only")]
    [InlineData("live")]
    [InlineData("cover")]
    [InlineData("disabled")]
    public async Task RejectsUnverifiedOrUnnecessarySubstitutions(string variant)
    {
        using var source = Provider(variant);
        Assert.Null(await source.FindPersonalLabelAsync(Local, default));
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        using var source = Provider("ok");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.FindPersonalLabelAsync(Local, new(true)));
    }

    static NetEaseTranslationProvider Provider(string variant)
    {
        var apple = new Handler(uri =>
        {
            bool jp = uri.Query.Contains("country=jp");
            var t = jp ? Native : Local;
            object album = new { wrapperType = "collection", collectionId = 10, artistId = 11,
                collectionName = t.Album, artistName = t.Artist, trackCount = 1 };
            object song = new { kind = "song", collectionId = 10, trackId = jp && variant == "different-id" ? 13 : 12,
                discNumber = 1, trackNumber = 1, trackName = t.Title, artistName = t.Artist, collectionName = t.Album, trackTimeMillis = 180000 };
            return new { results = new[] { album, song } };
        });
        var netease = new Handler(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/introduction"))
                return new { code = 200, briefDesc = variant switch
                {
                    "wrong-owner" => Attribution.Replace("試験歌手", "無関係"),
                    "wrong-label" => Attribution.Replace("Example Circle", "Other"),
                    "mention" => "Example Circle曾经与試験歌手合作。",
                    _ => Attribution
                }};
            if (uri.AbsolutePath.EndsWith("/lyric"))
            {
                bool single = uri.Query.Contains("id=31");
                string raw = single && variant != "usable-original" || variant == "credits-only"
                    ? "[00:00.00]作词：测试\n[00:01.00]作曲：测试" : Lyrics;
                return new { code = 200, lrc = new { lyric = raw }, tlyric = new { lyric = Translation } };
            }
            object Single(int id) => new { id, name = "庭園物語：青空", artists = new[] { new { id = 41, name = Native.Artist } },
                album = new { id = 22, name = "庭園物語：青空" }, duration = 180000 };
            object Related(int id, string suffix) => new { id, name = (variant == "other-song" ? "物語Ⅲ：大海" : "物語Ⅲ：青空") + suffix,
                artists = new[] { new { id = 42, name = "Example Circle" } },
                album = new { id = 23, name = variant == "other-series" ? "大海物語" : "庭園物語Ⅱ-Garden-" },
                duration = variant == "different-duration" ? 180051 : 179999 };
            var songs = new List<object> { Single(31), Related(33, "(Instrumental)") };
            if (variant != "instrumental-only") songs.Add(Related(32, variant switch { "live" => " (Live)", "cover" => " (Cover)", _ => "" }));
            if (variant == "duplicate") songs.Add(Related(34, ""));
            if (variant == "ambiguous-anchor") songs.Add(Single(35));
            return new { code = 200, result = new { songs } };
        });
        return new(netease, TimeSpan.Zero, apple) { EnablePersonalLabelLookup = variant != "disabled" };
    }

    sealed class Handler(Func<Uri, object> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(respond(request.RequestUri!)))
            });
    }
}
