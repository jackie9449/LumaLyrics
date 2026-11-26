using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class ChineseStorefrontReleaseTests
{
    const long AlbumId = 840001, SongId = 841001, SourceAlbumId = 850001, SourceSongId = 851001;
    const string Artist = "Fixture Copper Ensemble", LocalArtist = "測試銅片樂團";
    const string Album = "Fixture Brass Ledger", LocalAlbum = "合成銅片圖冊";
    static readonly Track[] Us = [new("Fixture Copper Fold", Artist, Album, 168000), new("Fixture Paper Gear", Artist, Album, 174000)];
    static readonly Track[] Tw = [new("虛構銅摺", LocalArtist, LocalAlbum, 168000), new("虛構紙齒輪", LocalArtist, LocalAlbum, 174000)];
    const string Original = "[00:02]Fixture copper line one\n[01:10]Fixture paper line two\n[02:30]Fixture ledger line three";

    [Theory]
    [InlineData("paired")]
    [InlineData("tw-only")]
    [InlineData("album-only")]
    [InlineData("hk-search-names")]
    public async Task HybridRecordingAndSiblingReuseVerifiedBilingualEvidence(string discovery)
    {
        var fixture = new Fixture(discovery);
        using var provider = fixture.Provider();
        for (int i = 0; i < Tw.Length; i++)
        {
            // The first local album label differs from the sibling cache key.
            var local = Tw[i] with { Artist = Artist, Album = i == 0 ? LocalAlbum + " - EP" : LocalAlbum };
            int before = fixture.ApplePaths.Count;
            var result = await provider.LookupAsync(local, default);
            var candidate = Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(local, result)).Candidate;
            Assert.Equal(SourceSongId + i, candidate.Id);
            var match = Assert.IsType<CatalogRecordingMatch>(candidate.CatalogMatch);
            Assert.Equal(Tw[i], match.LocalizedTrack);
            if (discovery is "paired" or "hk-search-names") Assert.Equal(Us[i], match.PublishedTrack);
            if (i > 0) Assert.Equal(before, fixture.ApplePaths.Count);

            var binding = new LyricsBinding("fixture-binding", "fixture-track", candidate.Content, candidate.SourceLabel,
                false, 0, false, ProviderJson: candidate.RawJson);
            Assert.True(LibraryPrefetcher.QualityOf(binding, local));
            using var json = JsonDocument.Parse(candidate.RawJson);
            Assert.Equal(new[] { "AppleReleaseId", "AppleSongId", "SourceAlbumId", "SourceSongId",
                "TrackCount", "Published", "Japanese", "Source" }.Order(),
                json.RootElement.GetProperty("ReleaseEvidence").EnumerateObject().Select(p => p.Name).Order());
            var raw = JsonSerializer.Deserialize<NetEaseOriginal>(candidate.RawJson)!;
            var source = raw.Track with { Album = LocalAlbum + " - Single" };
            var altered = raw with { Track = source, ReleaseEvidence = raw.ReleaseEvidence! with { Source = source } };
            Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = JsonSerializer.Serialize(altered) }, local));
        }
        Assert.Contains(fixture.ApplePaths, p => p.StartsWith("/search") && p.Contains("country=us"));
        Assert.Contains(fixture.ApplePaths, p => p.StartsWith("/search") && p.Contains("country=tw&lang=zh_tw"));
        Assert.Equal(discovery == "hk-search-names", fixture.ApplePaths.Any(p => p.Contains("country=hk&lang=zh_hk")));
        Assert.DoesNotContain(fixture.ApplePaths, p => p.Contains("country=jp"));
        Assert.Equal(1, fixture.ReleaseReads);
    }

    [Theory]
    [InlineData("hk", "hk")]
    [InlineData("jp-fallback", "jp")]
    public async Task EmptyChineseLookupsAdvanceInStorefrontOrder(string discovery, string last)
    {
        var fixture = new Fixture(discovery);
        using var catalog = new AppleReleaseCatalog(fixture.AppleHandler());
        Assert.NotNull(await catalog.FindAsync(Tw[0] with { Artist = Artist }, default));
        var countries = fixture.ApplePaths.Where(p => p.StartsWith("/lookup")).Select(p => p.Split("country=")[1].Split('&')[0]);
        Assert.Equal(last == "hk" ? new[] { "us", "tw", "hk" } : new[] { "us", "tw", "hk", "jp" }, countries);
    }

    [Theory]
    [InlineData("wrong-disc")]
    [InlineData("wrong-version")]
    [InlineData("ambiguous")]
    [InlineData("ambiguous-lookup")]
    public async Task UnverifiedSearchNamesCannotIdentifyTheRelease(string discovery)
    {
        var fixture = new Fixture(discovery);
        using var catalog = new AppleReleaseCatalog(fixture.AppleHandler());
        Assert.Null(await catalog.FindAsync(Tw[0] with { Artist = Artist }, default));
    }

    [Fact]
    public async Task HanKeywordHintSelectsTaiwanForAnAllLatinRecording()
    {
        var fixture = new Fixture("hint");
        using var provider = fixture.Provider();
        Assert.NotNull(AutomaticLyricsMatcher.Select(Us[0], await provider.LookupAsync(Us[0], default)));
        Assert.Contains(fixture.ApplePaths, p => p.EndsWith("country=tw&lang=zh_tw"));
        Assert.DoesNotContain(fixture.ApplePaths, p => p.Contains("country=jp"));
    }

    [Theory]
    [InlineData("合成かな")]
    [InlineData("合成 Kō")]
    [InlineData("Synthetic Roman Title")]
    public async Task JapaneseCuesAndUnhintedLatinTracksOnlyUseJapanForLocalization(string title)
    {
        var fixture = new Fixture("japanese");
        using var catalog = new AppleReleaseCatalog(fixture.AppleHandler());
        await catalog.FindAsync(Us[0] with { Title = title }, default);
        Assert.Contains(fixture.ApplePaths, p => p.EndsWith("country=jp&lang=ja_jp"));
        Assert.DoesNotContain(fixture.ApplePaths, p => p.Contains("country=tw") || p.Contains("country=hk"));
    }

    sealed class Fixture(string discovery)
    {
        public List<string> ApplePaths { get; } = [];
        public int ReleaseReads { get; private set; }
        public HttpMessageHandler AppleHandler() => new Handler(Apple);
        public ResilientLyricsProvider Provider() => new(new EmptyOriginalProvider(),
            new NetEaseTranslationProvider(new Handler(NetEase), TimeSpan.Zero, AppleHandler()));

        object Apple(Uri uri)
        {
            ApplePaths.Add(uri.PathAndQuery);
            bool lookup = uri.AbsolutePath == "/lookup", us = uri.Query.Contains("country=us");
            bool tw = uri.Query.Contains("country=tw"), hk = uri.Query.Contains("country=hk");
            bool fallback = discovery is "hk" or "jp-fallback";
            if (fallback && (tw || hk && discovery == "jp-fallback")
                || discovery == "hk-search-names" && tw && lookup
                || !fallback && !us && !tw && discovery != "japanese" && !(hk && discovery == "hk-search-names"))
                return new { results = Array.Empty<object>() };

            var tracks = us ? Us : Tw;
            if (fallback && us) tracks = Tw.Select(t => t with { Artist = Artist }).ToArray();
            if (lookup && (discovery is "paired" or "tw-only" or "wrong-disc" or "wrong-version" or "hk-search-names"))
                tracks = tracks.Select((t, i) => t with { Album = "Fixture Lookup Label", Title = i == 0
                    ? discovery == "wrong-version" && tw ? "Fixture Lookup (Live)" : "Fixture Lookup Title" : t.Title }).ToArray();
            bool searchLabel = discovery == "album-only" && !lookup;
            object header = new { wrapperType = "collection", collectionId = AlbumId, artistId = 842001,
                collectionName = searchLabel ? "Fixture Search Label" : tracks[0].Album,
                artistName = searchLabel ? "Fixture Search Credit" : tracks[0].Artist, trackCount = 2, releaseDate = "2022-01-01" };
            bool repeated = discovery == "ambiguous" || discovery == "ambiguous-lookup" && lookup;
            var songs = tracks.Select((t, i) => (object)new { kind = "song", trackId = SongId + i,
                collectionId = AlbumId, trackName = repeated ? tracks[0].Title : t.Title,
                artistName = t.Artist, collectionName = t.Album, trackTimeMillis = repeated ? 168000 : (long)t.DurationMs!,
                discNumber = !lookup && tw && discovery == "wrong-disc" ? 2 : 1, trackNumber = i + 1 }).ToArray();
            object[] rows = lookup ? [header, .. songs] : uri.Query.Contains("entity=album") ? [header]
                : discovery == "album-only" || us && discovery == "tw-only" ? [] : songs;
            return new { results = rows };
        }

        object NetEase(Uri uri)
        {
            object[] songs = Tw.Select((t, i) => (object)new { id = SourceSongId + i,
                name = i == 0 ? t.Title + "(" + Us[i].Title + ")" : t.Title + "（" + Us[i].Title + "）",
                artists = new[] { new { name = "合成分軌演唱者" } }, duration = t.DurationMs,
                album = new { id = SourceAlbumId, name = t.Album }, disc = "1", position = i + 1 }).ToArray();
            var album = new { id = SourceAlbumId, name = LocalAlbum, artist = new { name = LocalArtist },
                size = 2, publishTime = 1640995200000L, songs };
            if (uri.AbsolutePath == $"/api/album/{SourceAlbumId}")
            {
                ReleaseReads++;
                return new { code = 200, album };
            }
            if (uri.AbsolutePath == "/api/song/lyric") return new { code = 200, lrc = new { lyric = Original } };
            if (uri.Query.Contains("type=10")) return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            return new { code = 200, result = new { songs = discovery == "hint" ? songs : [] } };
        }
    }

    sealed class Handler(Func<Uri, object> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(respond(request.RequestUri!))) });
    }

    sealed class EmptyOriginalProvider : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
