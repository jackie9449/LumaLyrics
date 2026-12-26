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

    [Theory]
    [InlineData("valid", true)]
    [InlineData("album", false)]
    [InlineData("artist", false)]
    [InlineData("id", false)]
    [InlineData("disc", false)]
    [InlineData("number", false)]
    [InlineData("Live", false)]
    [InlineData("Chinese Ver.", false)]
    [InlineData("TV Size", false)]
    [InlineData("same", false)]
    [InlineData("collision", false)]
    public void TrackAliasRequiresOneUnambiguousRecording(string variant, bool accepted)
    {
        var display = new AppleCatalogSong(SongId, AlbumId, 1, 1, Us[0]);
        var alias = display with { Track = Tw[0] with { Title = "國語歌" } };
        alias = variant switch
        {
            "id" => alias with { Id = SongId + 1 },
            "disc" => alias with { Disc = 2 },
            "number" => alias with { Number = 2 },
            "Live" or "Chinese Ver." or "TV Size" => alias with { Track = alias.Track with { Title = $"國語歌 ({variant})" } },
            "same" => display,
            _ => alias
        };
        var other = alias with { Id = SongId + 1, Number = 2, Track = alias.Track with { Title = "国语歌" } };
        var published = new AppleCatalogAlbum(AlbumId, 1, Album, Artist, 1, null, [display]);
        var localized = new AppleCatalogAlbum(variant == "album" ? AlbumId + 1 : AlbumId,
            variant == "artist" ? 2 : 1, LocalAlbum, LocalArtist, variant == "collision" ? 2 : 1, null,
            variant == "collision" ? [alias, other] : [alias]);
        var result = new AppleLocalizedRelease(published, localized).VerifiedTrackAlias(Us[0]);
        Assert.Equal(accepted, result is not null);
        if (accepted) Assert.Equal(alias, result!.Value.Alias);
    }

    [Theory]
    [InlineData("sibling-version")]
    [InlineData("sibling-position")]
    public async Task UnrelatedTrackCannotGrantWholeAlbumEvidence(string mode)
    {
        var fixture = new RegionalFixture(mode);
        using var catalog = new AppleReleaseCatalog(new Handler(fixture.Read));
        var release = await catalog.FindAsync(RegionalFixture.Input, default);
        Assert.NotNull(release);
        Assert.False(release.WholeAlbumVerified);
        Assert.NotNull(release.VerifiedTrackAlias(RegionalFixture.Input));
        Assert.Null(release.FindDistinctRecording(RegionalFixture.Input));
    }

    [Theory]
    [InlineData("same-first", "us,tw,hk")]
    [InlineData("no-us", "us,tw,hk")]
    [InlineData("header", "us,tw,hk,jp")]
    public async Task HanArtistAndLatinTitlePreferAnAliasAndReuseSibling(string mode, string countries)
    {
        var fixture = new RegionalFixture(mode);
        using var catalog = new AppleReleaseCatalog(new Handler(fixture.Read));
        var release = await catalog.FindAsync(RegionalFixture.Input, default);
        Assert.NotNull(release);
        Assert.True(release.WholeAlbumVerified && release.ExhaustedStorefronts);
        Assert.Equal(Tw[0], release.VerifiedTrackAlias(RegionalFixture.Input)!.Value.Alias.Track);
        Assert.Equal(countries, string.Join(",", fixture.Lookups));
        int before = fixture.Requests;
        var sibling = Us[1] with { Artist = LocalArtist };
        Assert.NotNull((await catalog.FindAsync(sibling, default))?.VerifiedTrackAlias(sibling));
        Assert.Equal(before, fixture.Requests);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("malformed")]
    public async Task InvalidAlbumCanRecoverWhileHeaderOnlyStoreRemainsCached(string mode)
    {
        var fixture = new RegionalFixture(mode);
        using var catalog = new AppleReleaseCatalog(new Handler(fixture.Read));
        Assert.Null(await catalog.FindAsync(RegionalFixture.Input, default));
        fixture.Recovered = true;
        var release = await catalog.FindAsync(RegionalFixture.Input, default);
        Assert.NotNull(release?.VerifiedTrackAlias(RegionalFixture.Input));
        Assert.Equal("us,tw,hk,jp,hk", string.Join(",", fixture.Lookups));
    }

    sealed class RegionalFixture(string mode)
    {
        public static readonly Track Input = Us[0] with { Artist = LocalArtist };
        public List<string> Lookups { get; } = [];
        public int Requests { get; private set; }
        public bool Recovered { get; set; }

        public object Read(Uri uri)
        {
            Requests++;
            string country = uri.Query.Split("country=")[1].Split('&')[0];
            bool lookup = uri.AbsolutePath == "/lookup";
            if (lookup) Lookups.Add(country);
            if (country == "us" && mode == "no-us") return new { results = Array.Empty<object>() };
            bool baseline = country == "us" || country == "tw" && mode is "same-first" or "no-us";
            var tracks = baseline ? Us.Select(t => t with { Artist = LocalArtist }).ToArray() : Tw;
            object header = new { wrapperType = "collection", collectionId = AlbumId, artistId = 842001,
                collectionName = tracks[0].Album, artistName = tracks[0].Artist, trackCount = 2, releaseDate = "2022-01-01" };
            var songs = tracks.Select((t, i) => (object)new { kind = "song", collectionId = AlbumId,
                trackId = SongId + i, trackName = !baseline && i == 1 && mode == "sibling-version" ? t.Title + " (Live)" : t.Title,
                artistName = t.Artist, collectionName = t.Album, trackTimeMillis = (long)t.DurationMs!,
                discNumber = !baseline && i == 1 && mode == "sibling-position" ? 2 : 1, trackNumber = i + 1 }).ToArray();
            if (!lookup) return new { results = songs };
            object[] rows = [header, .. songs];
            if (mode == "header" && country is "tw" or "hk") rows = [header];
            if (mode is "partial" or "malformed")
            {
                if (country == "tw") rows = [header];
                if (country == "jp") rows = [];
                if (country == "hk" && !Recovered)
                    rows = mode == "partial" ? [header, songs[0]] : [new { kind = "song" }];
            }
            return new { results = rows };
        }
    }

    [Theory]
    [InlineData("extra", true)]
    [InlineData("duplicate", false)]
    [InlineData("live", false)]
    [InlineData("chinese-ver", false)]
    [InlineData("reissue-date", false)]
    [InlineData("title-collision", false)]
    [InlineData("500", true)]
    [InlineData("501", false)]
    public async Task OnlyUniqueStrictTrackAliasesSurvive(string variant, bool accepted)
    {
        var fixture = new AliasFixture(variant);
        using var provider = fixture.Provider();
        var input = RegionalFixture.Input;
        var result = await provider.LookupRecordingsAsync(input, default);
        Assert.NotNull(result.VerifiedRelease);
        Assert.Equal(accepted, AutomaticLyricsMatcher.Select(input, result.Candidates.Select(c => c.OriginalCandidate).ToArray()) != null);
        if (!accepted) return;
        var first = Assert.Single(result.Candidates);
        Assert.True(NetEaseTranslationProvider.RecordingMatches(input, first));
        Assert.Equal(3, first.ReleaseEvidence!.TrackAlias!.SourceTrackCount);
        int before = fixture.ApplePaths.Count;
        var sibling = Us[1] with { Artist = LocalArtist };
        var second = Assert.Single((await provider.LookupRecordingsAsync(sibling, default)).Candidates);
        Assert.Equal(SourceSongId + 1, second.Id);
        Assert.NotNull(second.ReleaseEvidence?.TrackAlias);
        Assert.Equal(1, fixture.ReleaseReads);
        Assert.Equal(before, fixture.ApplePaths.Count);
    }

    [Fact]
    public async Task AliasProofRoundTripsAndRejectsTamperingAndMixedEvidence()
    {
        using var provider = new AliasFixture("extra").Provider();
        var input = RegionalFixture.Input;
        var candidate = Assert.Single((await provider.LookupRecordingsAsync(input, default)).Candidates);
        var saved = JsonSerializer.Deserialize<NetEaseOriginal>(candidate.OriginalCandidate.RawJson!)!;
        var evidence = saved.ReleaseEvidence!;
        var alias = Assert.IsType<NetEaseTrackAliasEvidence>(evidence.TrackAlias);
        Assert.Equal(candidate.ReleaseEvidence, evidence);
        Check(candidate, true);
        Check(candidate with { ReleaseEvidence = evidence with { TrackAlias = alias with { LocalizedSongId = 1 } } }, false);
        Check(candidate with { ReleaseEvidence = evidence with { Published = evidence.Published with { Title = "Fixture (Live)" } } }, false);
        Check(candidate with { ReleaseEvidence = evidence with { TrackCount = 2 } }, false);
        Check(candidate with { ReleaseEvidence = evidence with { TrackAlias = alias with { SourceReleased = new(2023, 1, 1) } } }, false);
        Check(candidate with { ArtistAliasEvidence = new(SourceAlbumId, candidate.Id, candidate.Track, []) }, false);
        var file = new NetEaseAudioFile(candidate.Id, "", 0, 0, 0);
        var audio = new NetEaseSameAudioEvidence(SourceAlbumId, candidate.Track, evidence, file, file);
        Check(candidate with { SameAudioEvidence = audio }, false);
        Check(candidate with { ReleaseEvidence = null, SameAudioEvidence = audio }, false);

        void Check(TranslationCandidate item, bool expected)
        {
            Assert.Equal(expected, NetEaseTranslationProvider.RecordingMatches(input, item));
            var original = item.OriginalCandidate;
            var binding = new LyricsBinding("binding", "track", item.Original, original.SourceLabel,
                false, 0, false, ProviderJson: original.RawJson);
            Assert.Equal(expected, LibraryPrefetcher.QualityOf(binding, input));
        }
    }

    [Fact]
    public async Task AliasDoesNotOverrideLongTailReview()
    {
        using var provider = new AliasFixture("tail").Provider();
        var input = RegionalFixture.Input;
        var candidate = Assert.Single((await provider.LookupRecordingsAsync(input, default)).Candidates);
        Assert.NotNull(candidate.ReleaseEvidence?.TrackAlias);
        Assert.False(AutomaticLyricsMatcher.Assess(candidate.OriginalCandidate).Accepted);
        Assert.Null(AutomaticLyricsMatcher.Select(input, [candidate.OriginalCandidate]));
    }

    sealed class AliasFixture(string variant)
    {
        readonly RegionalFixture apple = new("alias");
        public List<string> ApplePaths { get; } = [];
        public int ReleaseReads { get; private set; }
        public NetEaseTranslationProvider Provider() => new(new Handler(Read), TimeSpan.Zero,
            new Handler(uri => { ApplePaths.Add(uri.PathAndQuery); return apple.Read(uri); }));

        object Read(Uri uri)
        {
            var first = Tw[0] with
            {
                Title = Tw[0].Title + (variant switch { "live" => " (Live)", "chinese-ver" => " (Chinese Ver.)", _ => "" }),
                DurationMs = Tw[0].DurationMs + (variant switch { "500" => 500, "501" => 501, _ => 0 })
            };
            var extra = variant switch
            {
                "duplicate" => first,
                "title-collision" => first with { Title = ChineseScript.Convert(first.Title, "simplified"), DurationMs = 250000 },
                _ => first with { Title = "Bonus" }
            };
            var songs = new[] { first, Tw[1], extra }.Select((t, i) => new { id = SourceSongId + i,
                name = t.Title, artists = new[] { new { name = t.Artist } }, duration = t.DurationMs,
                album = new { id = SourceAlbumId, name = LocalAlbum }, disc = "1", position = i + 1 }).ToArray();
            var album = new { id = SourceAlbumId, name = LocalAlbum, artist = new { name = LocalArtist },
                size = songs.Length, publishTime = variant == "reissue-date" ? 1672531200000L : 1640995200000L, songs };
            if (uri.AbsolutePath == $"/api/album/{SourceAlbumId}")
            {
                ReleaseReads++;
                return new { code = 200, album };
            }
            if (uri.AbsolutePath == "/api/song/lyric")
                return new { code = 200, lrc = new { lyric = variant == "tail" ? Original.Replace("02:30", "01:20") : Original } };
            if (uri.Query.Contains("type=10")) return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            bool localized = Tw.Any(t => Uri.UnescapeDataString(uri.Query).Contains(t.Title));
            return new { code = 200, result = new { songs = localized ? songs : [] } };
        }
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
