using System.Net;
using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class NetEaseArtistAliasTests
{
    const long AlbumId = 710001;
    const long FirstId = 720001;
    const string Alias = "Fixture Artist R7";
    const string Name = "合成測試員七";
    const string Album = "合成記錄七";
    const string Original = "[00:02]Fixture signal seven\n[00:38]Fixture signal eight\n[01:29]Fixture signal nine";
    static Track Local(int index) => new($"試驗樂段 {index}", Alias, Album, 120000);
    static Track Source(int index) => new($"试验乐段 {index}", Name, "合成记录七", 120000);

    [Theory]
    [InlineData(false, "artist")]
    [InlineData(false, "artists")]
    [InlineData(false, "song")]
    [InlineData(true, "artist")]
    [InlineData(true, "artists")]
    [InlineData(true, "song")]
    [InlineData(true, "incomplete primary")]
    public async Task AlbumDetailConfirmsAliasAndNextTrackOnlyRequestsLyrics(bool v1, string aliasLocation)
    {
        var http = new AlbumFixture(v1, aliasLocation);
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        for (int index = 0; index < 2; index++)
        {
            var local = Local(index);
            var lyrics = Assert.Single(await provider.LookupAsync(local, default));
            Assert.True(NetEaseTranslationProvider.RecordingMatches(local, lyrics));
            Assert.False(NetEaseTranslationProvider.RecordingMatches(local, lyrics.Track));
            var original = lyrics.OriginalCandidateFor(local);
            Assert.Equal(local.Artist, original.Track.Artist);
            Assert.NotNull(AutomaticLyricsMatcher.Select(local, [original]));
            var saved = Assert.IsType<NetEaseOriginal>(JsonSerializer.Deserialize<NetEaseOriginal>(original.RawJson));
            Assert.Equal(Source(index), saved.Track);
            Assert.Equal(saved.Track, saved.ArtistAliasEvidence!.Source);
            Assert.Equal(FirstId + index, saved.ArtistAliasEvidence.SourceSongId);
            Assert.Equal(Alias, Assert.Single(Assert.Single(saved.ArtistAliasEvidence.Artists).Aliases));
            Assert.True(LibraryPrefetcher.QualityOf(Binding(saved), local));
        }
        string[] expected = ["/api/search/get", $"/api/album/{AlbumId}"];
        if (v1) expected = [.. expected, $"/api/v1/album/{AlbumId}"];
        Assert.Equal([.. expected, "/api/song/lyric", "/api/song/lyric"], http.Paths.ToArray());

        provider.ClearSessionCache();
        Assert.Single(await provider.LookupAsync(Local(0), default));
        Assert.Equal(2, http.Paths.Count(path => path == $"/api/album/{AlbumId}"));
    }

    [Theory]
    [InlineData("search only", Alias)]
    [InlineData("other album artist", Alias)]
    [InlineData("namesake", Alias)]
    [InlineData("artist", "Fixture Artist R")]
    [InlineData("artist", Alias + " & Unlisted Fixture Guest")]
    public async Task UnverifiedCreditsNeverRequestLyrics(string location, string artist)
    {
        var http = new AlbumFixture(false, location);
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        Assert.Empty(await provider.LookupAsync(Local(0) with { Artist = artist }, default));
        Assert.Contains($"/api/album/{AlbumId}", http.Paths);
        Assert.DoesNotContain("/api/song/lyric", http.Paths);
    }

    [Theory]
    [InlineData("album")]
    [InlineData("version")]
    [InlineData("duration")]
    [InlineData("title")]
    [InlineData("same script")]
    public async Task UnsuitableSearchHitNeverRequestsAlbumDetail(string change)
    {
        var local = Local(0);
        local = change switch
        {
            "album" => local with { Album = "合成記錄八" },
            "version" => local with { Title = local.Title + " (Live)" },
            "duration" => local with { DurationMs = 123001 },
            "title" => local with { Title = "試驗樂段乙" },
            "same script" => local with { Artist = "合成替身七" },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var http = new AlbumFixture(false, "artist");
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        Assert.Empty(await provider.LookupAsync(local, default));
        Assert.Equal(["/api/search/get"], http.Paths.ToArray());
    }

    [Fact]
    public async Task ASearchMayProbeAtMostTwoDistinctMatchingAlbums()
    {
        var http = new AlbumFixture(false, "many albums");
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        Assert.Empty(await provider.LookupAsync(Local(0), default));
        Assert.Equal(["/api/search/get", $"/api/album/{AlbumId}", $"/api/album/{AlbumId + 1}"], http.Paths.ToArray());
    }

    [Theory]
    [InlineData(Name, "合成來賓七", Alias + "(feat.合成來賓七)")]
    [InlineData("テストカシュゼロ", null, Alias)]
    public async Task OfficialAliasConfirmsUnmatchedCreditsAcrossScripts(string name, string? guest, string artist)
    {
        var local = Local(0) with { Artist = artist };
        var http = new AlbumFixture(false, "artist", sourceName: name, guest: guest);
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        var match = Assert.Single(await provider.LookupAsync(local, default));
        var original = match.OriginalCandidateFor(local);
        Assert.NotNull(match.ArtistAliasEvidence);
        Assert.Equal(local.Artist, original.Track.Artist);
        Assert.Same(original, AutomaticLyricsMatcher.Select(local, [original])?.Candidate);
        Assert.False(NetEaseTranslationProvider.RecordingMatches(local with { Album = "Other fixture album" }, match));
        Assert.False(NetEaseTranslationProvider.RecordingMatches(local with { DurationMs = 123001 }, match));
        Assert.False(NetEaseTranslationProvider.RecordingMatches(local with { Artist = "Unlisted fixture singer" }, match));
        Assert.Equal(["/api/search/get", $"/api/album/{AlbumId}", "/api/song/lyric"], http.Paths.ToArray());
    }

    [Theory]
    [InlineData("Singer A", "Singer B", "合成來賓七")]
    [InlineData("合成甲", "合成乙", "Shared fixture guest")]
    public async Task SharedCreditsCannotTriggerAnAliasProbe(string localName, string sourceName, string guest)
    {
        var http = new AlbumFixture(false, "artist", sourceName: sourceName, guest: guest);
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero);
        Assert.Empty(await provider.LookupAsync(Local(0) with { Artist = localName + " & " + guest }, default));
        Assert.Equal(["/api/search/get"], http.Paths.ToArray());
    }

    [Theory]
    [InlineData("artist", true)]
    [InlineData("search only", false)]
    public async Task ExpandedTitleOnlyHitRequiresAnOfficialAlbumArtistAlias(string aliasLocation, bool verified)
    {
        var local = Local(0);
        const string translated = "[00:02]合成译文甲\n[00:38]合成译文乙\n[01:29]合成译文丙";
        var http = new AlbumFixture(false, aliasLocation, onlyKeyword: local.Title, translation: translated);
        using var provider = new ResilientLyricsProvider(new EmptyPrimary(), new NetEaseTranslationProvider(http, TimeSpan.Zero));
        var found = await provider.CompleteLookupAsync(local, null, default);
        string[] expected = ["/api/search/get", "/api/search/get", $"/api/album/{AlbumId}"];
        Assert.NotNull(found.TranslationCandidates);
        if (verified)
        {
            var original = Assert.Single(found);
            var recording = Assert.Single(found.TranslationCandidates);
            Assert.True(NetEaseTranslationProvider.RecordingMatches(local, recording));
            Assert.Equal(original, recording.OriginalCandidateFor(local));
            Assert.Equal(translated, recording.Translated);
            var saved = Assert.IsType<NetEaseOriginal>(JsonSerializer.Deserialize<NetEaseOriginal>(original.RawJson));
            Assert.Equal(Source(0), saved.ArtistAliasEvidence?.Source);
            Assert.True(LibraryPrefetcher.QualityOf(Binding(saved), local));
            Assert.Equal(local.Artist, original.Track.Artist);
            Assert.Same(original, AutomaticLyricsMatcher.Select(local, found)?.Candidate);
            expected = [.. expected, "/api/song/lyric"];
        }
        else
        {
            Assert.Empty(found);
            Assert.Empty(found.TranslationCandidates);
        }
        Assert.Equal(expected, http.Paths.ToArray());
    }

    [Fact]
    public async Task SingleSongReleaseReusesCreditsAndLogsOnlyTheRouteAndAssessment()
    {
        var root = Directory.CreateTempSubdirectory("luma-synthetic-alias-");
        try
        {
            var http = new AlbumFixture(false, "artist", size: 1);
            var log = new AppLog(root.FullName) { VerboseEnabled = true };
            using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero, log: log);
            Assert.Single(await provider.LookupAsync(Local(0), default));
            Assert.Single(await provider.LookupAsync(Local(0), default));
            Assert.Equal(1, http.Paths.Count(p => p == $"/api/album/{AlbumId}"));
            var message = File.ReadAllText(log.CurrentLogPath);
            Assert.Contains("[DEBUG] [NetEase]", message);
            Assert.Contains("route=NetEase artist-alias", message);
            Assert.DoesNotContain("Fixture signal", message);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("song id")]
    [InlineData("album id")]
    [InlineData("source track")]
    [InlineData("credit id")]
    [InlineData("uncredited artist")]
    [InlineData("missing alias")]
    [InlineData("substring")]
    [InlineData("missing credits")]
    [InlineData("extra invalid credit")]
    public void OfflineQualityRejectsInconsistentEvidence(string change)
    {
        var local = Local(0);
        var source = Source(0);
        var credit = new NetEaseArtistCredit(730001, Name, [Alias]);
        var valid = new NetEaseArtistAliasEvidence(AlbumId, FirstId, source, [credit]);
        var saved = new NetEaseOriginal("NetEase", FirstId, source, Original, "fixture", CatalogAlbumId: AlbumId, ArtistAliasEvidence: valid);
        Assert.True(LibraryPrefetcher.QualityOf(Binding(saved), local));
        var invalid = change switch
        {
            "song id" => valid with { SourceSongId = FirstId + 1 },
            "album id" => valid with { SourceAlbumId = AlbumId + 1 },
            "source track" => valid with { Source = Source(1) },
            "credit id" => valid with { Artists = [credit with { Id = 0 }] },
            "uncredited artist" => valid with { Artists = [credit with { Name = "合成替身" }] },
            "missing alias" => valid with { Artists = [credit with { Aliases = [Name] }] },
            "substring" => valid with { Artists = [credit with { Aliases = [Alias + "B"] }] },
            "missing credits" => valid with { Artists = null! },
            "extra invalid credit" => valid with { Artists = [credit, new(730002, "合成替身", [])] },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        Assert.False(LibraryPrefetcher.QualityOf(Binding(saved with { ArtistAliasEvidence = invalid }), local));
    }

    [Fact]
    public void EveryLocalCreditNeedsAnExactNameOrAliasAndTheRecordingMustStillMatch()
    {
        var local = Local(0) with { Artist = Alias + " × Fixture Guest" };
        var source = Source(0) with { Artist = Name + " feat. Fixture Guest" };
        var evidence = new NetEaseArtistAliasEvidence(AlbumId, FirstId, source,
            [new(730001, Name, [Alias]), new(730002, "Fixture Guest", [])]);
        var saved = new NetEaseOriginal("NetEase", FirstId, source, Original, "fixture", CatalogAlbumId: AlbumId, ArtistAliasEvidence: evidence);
        var binding = Binding(saved);
        Assert.True(LibraryPrefetcher.QualityOf(binding, local with { DurationMs = 123000 }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { DurationMs = 123001 }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { DurationMs = null }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { Artist = Alias + " & Fixture Guest B" }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { Title = "Fixture Other" }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { Title = local.Title + " (Live)" }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { Album = "Fixture Other" }));
    }

    static LyricsBinding Binding(NetEaseOriginal saved) => new("fixture", "fixture", Original, "NetEase", false, 0, false,
        ProviderJson: JsonSerializer.Serialize(saved));

    [Fact]
    public void OlderProviderJsonStillChecksDirectCreditsWithoutAliasEvidence()
    {
        var track = Source(0);
        string json = JsonSerializer.Serialize(new { Provider = "NetEase", Id = FirstId, Track = track, Original,
            SourceUrl = "fixture", CatalogAlbumId = AlbumId });
        var binding = new LyricsBinding("fixture", "fixture", Original, "NetEase", false, 0, false, ProviderJson: json);
        Assert.Null(JsonSerializer.Deserialize<NetEaseOriginal>(json)!.ArtistAliasEvidence);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));
        Assert.False(LibraryPrefetcher.QualityOf(binding, Local(0)));
    }

    sealed class EmptyPrimary : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }

    sealed class AlbumFixture(bool v1, string aliasLocation, int size = 2, string sourceName = Name,
        string? guest = null, string? onlyKeyword = null, string translation = "") : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        object Credit(string location)
        {
            bool other = location == "artist" && aliasLocation == "other album artist";
            bool namesake = location == "artist" && aliasLocation == "namesake";
            return new { id = other || namesake ? 730002 : 730001, name = other ? "合成替身" : sourceName,
                alias = location == aliasLocation || other || namesake ? new[] { Alias } : [] };
        }

        object Song(int index, bool detail, long albumId = AlbumId)
        {
            var track = Source(index);
            var artists = new[] { Credit(detail ? "song" : "search only") };
            if (guest is not null) artists = [.. artists, new { id = 730003, name = guest }];
            var album = new { id = albumId, name = track.Album };
            if (v1 && detail) return new { id = FirstId + index, name = track.Title, ar = artists, al = album, dt = track.DurationMs };
            return new { id = FirstId + index, name = track.Title, artists, album, duration = track.DurationMs };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            object body;
            if (path == "/api/search/get")
            {
                var songs = aliasLocation == "many albums"
                    ? new[] { AlbumId, AlbumId, AlbumId + 1, AlbumId + 2 }.Select(id => Song(0, false, id)).ToArray()
                    : [Song(0, false)];
                if (onlyKeyword is not null && !request.RequestUri.Query.StartsWith("?s=" + Uri.EscapeDataString(onlyKeyword) + "&", StringComparison.Ordinal))
                    songs = [];
                body = new { code = 200, result = new { songs } };
            }
            else if (path == "/api/song/lyric") body = new { code = 200, lrc = new { lyric = Original }, tlyric = new { lyric = translation } };
            else if (aliasLocation == "many albums") body = new { code = 404 };
            else if (path == $"/api/album/{AlbumId}" && v1)
                body = aliasLocation == "incomplete primary"
                    ? (object)new { code = 200, album = new { id = AlbumId, name = Album, size, artist = Credit(aliasLocation) } }
                    : new { code = -462 };
            else
            {
                Assert.Equal(v1 ? $"/api/v1/album/{AlbumId}" : $"/api/album/{AlbumId}", path);
                var artist = Credit("artist");
                var artists = new[] { Credit("artists") };
                var songs = Enumerable.Range(0, size).Select(i => Song(i, true)).ToArray();
                body = v1 ? (object)new { code = 200, album = new { id = AlbumId, name = Album, artist, artists, size }, songs }
                    : new { code = 200, album = new { id = AlbumId, name = Album, artist, artists, size, songs } };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }
}
