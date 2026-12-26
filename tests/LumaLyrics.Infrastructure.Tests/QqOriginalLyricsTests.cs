using System.Net;
using System.Text;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class QqOriginalLyricsTests
{
    static readonly Track Song = new("Paper Lights", "合成樂團", "River", 180000);
    static readonly Track Alias = new("紙燈", "合成樂團", "河流", 180000);
    const string Raw = "[00:01]Paper boats in the morning\n[01:01]Crossing the river\n[02:30]Walking back home";

    static LyricsBinding Binding(LyricsCandidate c) =>
        new("binding", "track", c.Content, c.SourceLabel, false, 0, false, ProviderJson: c.RawJson);

    [Fact]
    public async Task MonolingualRecordingSurvivesDatabaseAndArchive()
    {
        using var lookup = new CommunityTranslationLookup(new Secondary(), new Fixture());
        var result = await lookup.LookupQqOriginalAsync(Song, null, default);
        var c = Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(Song, result.Candidates)).Candidate;
        Assert.Equal("QQ 音乐 #42", c.SourceLabel);
        Assert.True(LibraryPrefetcher.QualityOf(Binding(c), Song));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var data = root.CreateSubdirectory("data").FullName;
            var path = Path.Combine(data, "lyrics.db");
            using (var db = new LyricsRepository(path))
                db.Save(Song, c.Content, c.SourceLabel, false, providerJson: c.RawJson);
            using (var db = new LyricsRepository(path))
                Assert.True(LibraryPrefetcher.QualityOf(db.FindReadOnly(Song)!, Song));
            var export = Path.Combine(root.FullName, "backup");
            PersonalLibraryArchive.Export(data, export);
            Assert.Single(PersonalLibraryArchive.Validate(export).Tracks);
            Assert.Single(Directory.GetFiles(Path.Combine(export, "lyrics"), "*.lrc", SearchOption.AllDirectories));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task SimplifiedRetryUsesVerifiedEditionAndRejectsModifiedEvidence()
    {
        var http = new Fixture("simplified");
        using var lookup = new CommunityTranslationLookup(new Secondary(), http);
        static AppleCatalogAlbum Album(Track t) => new(5, 6, t.Album, t.Artist, 1, null, [new(7, 5, 1, 1, t)]);
        var result = await lookup.LookupQqOriginalAsync(Song, new(Album(Song), Album(Alias)), default);
        Assert.Equal(new[] { "紙燈 合成樂團", "纸灯 合成乐团" }, http.Queries);
        var c = Assert.Single(result.Candidates);
        Assert.NotNull(AutomaticLyricsMatcher.Select(Song, result.Candidates));
        Assert.True(LibraryPrefetcher.QualityOf(Binding(c), Song));
        var proof = JsonSerializer.Deserialize<CommunityOriginal>(c.RawJson)!;
        foreach (var changed in new[] { proof with { AppleAlias = proof.AppleAlias! with { AlbumId = 0 } },
            proof with { RecordingKey = "!" }, proof with { RawHash = "bad" } })
        {
            var altered = c with { RawJson = JsonSerializer.Serialize(changed) };
            Assert.False(LibraryPrefetcher.QualityOf(Binding(altered), Song));
            Assert.False(MatchRules.Score(Song, altered).Eligible);
        }
        var direct = c with { Track = Song, CatalogMatch = new("QqMusic", 42, Song, Song, Alias with { DurationMs = 1000 }) };
        Assert.False(MatchRules.Score(Song, direct).Eligible);
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("instrumental")]
    [InlineData("credits")]
    [InlineData("wrong-id")]
    [InlineData("Live")]
    [InlineData("Chinese Ver.")]
    [InlineData("duration")]
    [InlineData("tail")]
    [InlineData("late")]
    [InlineData("negative")]
    public async Task InvalidRecordingNeverProducesAutomaticLyrics(string mode)
    {
        var http = new Fixture(mode);
        using var lookup = new CommunityTranslationLookup(new Secondary(), http);
        var result = await lookup.LookupQqOriginalAsync(Song, null, default);
        Assert.Empty(result.Candidates);
        Assert.Empty(result.UnavailableSources);
        if (mode == "ambiguous") Assert.Equal(0, http.LyricReads);
    }

    [Fact]
    public async Task StaticOriginalStaysEligibleForTimedUpgrade()
    {
        using var lookup = new CommunityTranslationLookup(new Secondary(), new Fixture("static"));
        var c = Assert.Single((await lookup.LookupQqOriginalAsync(Song, null, default)).Candidates);
        Assert.Null(c.SyncedLyrics);
        Assert.NotNull(c.PlainLyrics);
    }

    [Fact]
    public async Task OnlyInjectedLookupRescuesTwoFailuresAndNeverCallsAmll()
    {
        var secondary = new Secondary(fail: true);
        using var legacy = new ResilientLyricsProvider(new Primary(true), secondary);
        await Assert.ThrowsAsync<LyricsProviderException>(() => legacy.LookupAsync(Song, default));
        var http = new Fixture();
        using var lookup = new CommunityTranslationLookup(secondary, http);
        using var provider = new ResilientLyricsProvider(new Primary(true), secondary, community: lookup);
        var c = Assert.Single(await provider.LookupAsync(Song, default));
        Assert.Equal("QqMusic", c.ProviderName);
        Assert.Equal(0, http.AmllReads);
    }

    [Fact]
    public async Task EmptyOriginalChainDoesNotProbeUnqualifiedKugou()
    {
        var secondary = new Secondary();
        var http = new Fixture("empty");
        using var lookup = new CommunityTranslationLookup(secondary, http);
        using var provider = new ResilientLyricsProvider(new Primary(), secondary, community: lookup);
        Assert.Empty(await provider.LookupAsync(Song, default));
        Assert.NotEmpty(http.Queries);
        Assert.Equal(0, http.LyricReads);
        Assert.Equal(0, http.AmllReads);
        // A manual original-only selector must not expose an unqualified source either.
        http.Queries.Clear();
        Assert.Empty(await provider.SearchManualAsync(Song, Song, "Kugou", default));
        Assert.Empty(http.Queries);
    }

    [Fact]
    public async Task AcceptedNetEaseSkipsQq()
    {
        var secondary = new Secondary(hit: true);
        var http = new Fixture();
        using var lookup = new CommunityTranslationLookup(secondary, http);
        using var provider = new ResilientLyricsProvider(new Primary(), secondary, community: lookup);
        Assert.Equal("NetEase", Assert.Single(await provider.LookupAsync(Song, default)).ProviderName);
        Assert.Empty(http.Queries);
    }

    [Fact]
    public async Task UnavailableQqDoesNotRememberEmptyPrimary()
    {
        var primary = new Primary();
        var secondary = new Secondary(fail: true);
        using var lookup = new CommunityTranslationLookup(secondary, new Fixture("offline"));
        using var provider = new ResilientLyricsProvider(primary, secondary, community: lookup);
        for (int i = 0; i < 2; i++)
            Assert.Contains("QQ 音乐", Assert.IsType<LyricsLookupResult>(await provider.LookupAsync(Song, default)).UnavailableSources);
        Assert.Equal(2, primary.Reads);
    }

    [Fact]
    public async Task ManualFiltersIncludeMonolingualAmllOnlyWhenRequested()
    {
        var http = new Fixture();
        var secondary = new Secondary(hit: true);
        var primary = new Primary();
        using var lookup = new CommunityTranslationLookup(secondary, http);
        using var provider = new ResilientLyricsProvider(primary, secondary, community: lookup);
        var amll = Assert.Single(await provider.SearchManualAsync(Song, Song, "Amll", default));
        Assert.Equal("AMLL TTML #81", amll.SourceLabel);
        Assert.True(new LrcParser().Parse(amll.Content).IsSynced);
        Assert.Empty(http.Queries);
        var qq = Assert.Single(await provider.SearchManualAsync(Song, Song, "QqMusic", default));
        Assert.False(JsonSerializer.Deserialize<CommunityOriginal>(qq.RawJson)!.Automatic);
        Assert.Equal("NetEase", Assert.Single(await provider.SearchManualAsync(Song, Song, "NetEase", default)).ProviderName);
        Assert.Equal(0, primary.Reads);
        Assert.Empty(await provider.SearchManualAsync(Song, Song, "LRCLIB", default));
        Assert.Equal(1, primary.Reads);
        Assert.Equal(3, (await provider.SearchManualAsync(Song, Song, "all", default)).Count);
    }

    [Fact]
    public async Task ManualAliasRequiresOriginalKeywords()
    {
        var http = new Fixture("alias");
        var secondary = new NetEaseTranslationProvider(new Fixture(), TimeSpan.Zero, new Fixture());
        using var lookup = new CommunityTranslationLookup(secondary, http);
        using var provider = new ResilientLyricsProvider(new Primary(), secondary, community: lookup);
        var results = await provider.SearchManualAsync(Song, Song, "QqMusic", default);
        Assert.Equal(2, results.Count);
        Assert.Contains(results, c => c.CatalogMatch is not null && LibraryPrefetcher.QualityOf(Binding(c) with { Manual = true }, Song));
        http.Queries.Clear();
        await provider.SearchManualAsync(Song with { Title = "Edited" }, Song, "QqMusic", default);
        Assert.Equal("Edited 合成樂團", Assert.Single(http.Queries));
    }

    sealed class Primary(bool fail = false) : ILyricsProvider
    {
        public int Reads;
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
        {
            Reads++;
            if (fail) throw new LyricsProviderException("offline", 503);
            return Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
        }
    }

    sealed class Secondary(bool fail = false, bool hit = false) : ITranslationProvider
    {
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token) =>
            fail ? throw new LyricsProviderException("offline", 503) :
            Task.FromResult<IReadOnlyList<TranslationCandidate>>(hit ? [new(12, Song, Raw, "", "")] : []);
    }

    sealed class Fixture(string mode = "") : HttpMessageHandler
    {
        public readonly List<string> Queries = [];
        public int LyricReads, AmllReads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (mode == "offline") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(Respond(uri))) });
        }

        object Respond(Uri uri)
        {
            if (uri.Host == "itunes.apple.com")
            {
                var t = uri.Query.Contains("country=us") ? Song : Alias;
                object header = new { wrapperType = "collection", collectionId = 5, artistId = 6, collectionName = t.Album,
                    artistName = t.Artist, trackCount = 1 };
                object row = new { kind = "song", collectionId = 5, trackId = 7, trackName = t.Title, artistName = t.Artist,
                    collectionName = t.Album, trackTimeMillis = 180000, discNumber = 1, trackNumber = 1 };
                return new { results = uri.AbsolutePath == "/lookup" ? new[] { header, row } : new[] { row } };
            }
            if (uri.Host == "api.amll.dev")
            {
                AmllReads++;
                var record = new { id = 81, albumNames = new[] { Song.Album }, artistNames = new[] { Song.Artist },
                    musicNames = new[] { Song.Title }, lyrics = "<tt xmlns='http://www.w3.org/ns/ttml'><body><div>" +
                    "<p begin='1s'>Morning light</p><p begin='61s'>On the water</p><p begin='150s'>Coming home</p></div></body></tt>" };
                if (uri.AbsolutePath.EndsWith("search")) return new { status = 200, data = new { items = new[] { record } } };
                return new { status = 200, data = record };
            }
            if (uri.Host == "c.y.qq.com")
            {
                string keyword = Uri.UnescapeDataString(uri.Query.Split("&w=")[1]);
                Queries.Add(keyword);
                bool localized = keyword.StartsWith("紙燈") || keyword.StartsWith("纸灯");
                var track = localized ? Alias : Song;
                if (mode == "empty" || mode == "simplified" && !keyword.StartsWith("纸灯"))
                    return new { code = 0, data = new { song = new { list = Array.Empty<object>() } } };
                int count = mode == "ambiguous" ? 14 : 1;
                var list = Enumerable.Range(0, count).Select(i => new
                {
                    songid = i == 13 || mode == "alias" && localized ? 43 : 42, songmid = "song42",
                    songname = mode is "Live" or "Chinese Ver." ? $"{track.Title} ({mode})" : track.Title,
                    albumname = track.Album, singer = new[] { new { name = track.Artist } }, interval = mode == "duration" ? 182 : 180
                });
                return new { code = 0, data = new { song = new { list } } };
            }
            Assert.Equal("u.y.qq.com", uri.Host);
            LyricReads++;
            var raw = mode switch
            {
                "instrumental" => "此歌曲为没有填词的纯音乐，请您欣赏",
                "credits" => "[00:01]作词：甲\n[01:01]作曲：乙\n[02:30]演唱：丙",
                "tail" => Raw.Replace("02:30", "01:20"),
                "late" => Raw.Replace("02:30", "03:02"),
                "negative" => "[offset:1500]\n" + Raw,
                "static" => "Paper boats in the morning\nCrossing the river\nWalking back home",
                _ => Raw
            };
            int id = Uri.UnescapeDataString(uri.Query).Contains("\"songID\":43") ? 43 : 42;
            return new { code = 0, lyric = new { code = 0, data = new { crypt = 0, songID = mode == "wrong-id" ? 999 : id,
                lyric = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)) } } };
        }
    }
}
