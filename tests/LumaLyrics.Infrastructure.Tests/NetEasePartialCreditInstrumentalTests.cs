using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class NetEasePartialCreditInstrumentalTests
{
    const string Album = "Fixture Glass Studies";
    const string PrimaryArtist = "Fixture Composer";
    const string CombinedArtists = PrimaryArtist + " & Fixture Ensemble";
    const string Notice = "[00:00.00]Instrumental only";
    const long AppleAlbumId = 610001, NetEaseAlbumId = 710001, NetEaseSongId = 711001;
    static readonly Track[] Release =
    [
        new("Fixture Morning", CombinedArtists, Album, 131001),
        new("Fixture Noon", CombinedArtists, Album, 156002),
        new("Fixture Evening", CombinedArtists, Album, 146003),
        new("Fixture Dusk", PrimaryArtist, Album, 185004),
        new("Fixture Night", PrimaryArtist, Album, 196005)
    ];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, -1)]
    public async Task RepeatedCreditDifferenceWithVerifiedReleaseConfirmsNotice(int index, int sourceDelta)
    {
        var fixture = new Fixture(index, sourceDelta: sourceDelta);
        using var provider = fixture.Provider();
        var local = Release[index];
        var candidates = await provider.LookupAsync(local, default);
        var selected = Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(local, candidates)).Candidate;
        Assert.True(selected.Instrumental);
        Assert.Equal(PrimaryArtist, selected.Track.Artist);
        Assert.Empty(selected.Content);
        Assert.Equal(NetEaseSongId + index, selected.Id);
        Assert.NotNull(selected.CatalogMatch);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", "", selected.SourceLabel,
            false, 0, true, ProviderJson: selected.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, local));
        Assert.False(LibraryPrefetcher.QualityOf(binding, local with { Album = "Fixture Other Album" }));
    }

    [Theory]
    [InlineData("no-apple-anchor")]
    [InlineData("wrong-apple-credit")]
    [InlineData("wrong-album-credit")]
    [InlineData("wrong-date")]
    [InlineData("incomplete")]
    [InlineData("positions")]
    [InlineData("edition")]
    [InlineData("sibling-duration")]
    [InlineData("target-duration")]
    [InlineData("duplicate-title")]
    [InlineData("duplicate-duration")]
    [InlineData("no-repeated-credit")]
    [InlineData("uncollected")]
    [InlineData("flag-only")]
    [InlineData("vocal-conflict")]
    [InlineData("expanded-vocal-conflict")]
    public async Task IncompleteOrConflictingEvidenceDoesNotConfirmInstrumental(string change)
    {
        var fixture = new Fixture(0, change);
        using var provider = fixture.Provider();
        var candidates = await provider.LookupAsync(Release[0], default);
        Assert.Null(AutomaticLyricsMatcher.Select(Release[0], candidates));
        if (change is "vocal-conflict" or "expanded-vocal-conflict")
            Assert.Contains(candidates, c => c.Instrumental && c.CatalogMatch is not null);
    }

    sealed class Fixture(int index, string change = "", int sourceDelta = 0)
    {
        static readonly long ReleaseTime = DateTimeOffset.Parse("2020-01-15T00:00:00Z").ToUnixTimeMilliseconds();

        public ResilientLyricsProvider Provider()
            => new(new Primary(change),
                new NetEaseTranslationProvider(new Handler(NetEase), TimeSpan.Zero, new Handler(Apple)));

        object Apple(Uri uri)
        {
            var header = new { wrapperType = "collection", collectionId = AppleAlbumId, artistId = 610099L,
                collectionName = Album, artistName = PrimaryArtist, trackCount = Release.Length, releaseDate = "2020-01-15T00:00:00Z" };
            object Song(Track t, int i) => new { kind = "song", collectionId = AppleAlbumId, trackId = 611001L + i,
                discNumber = 1, trackNumber = i + 1, collectionName = t.Album, trackName = t.Title,
                artistName = change == "wrong-apple-credit" ? PrimaryArtist : t.Artist, trackTimeMillis = t.DurationMs };
            if (change == "no-apple-anchor") return new { results = Array.Empty<object>() };
            if (uri.AbsolutePath == "/search") return new { results = new[] { Song(Release[index], index) } };
            return new { results = new object[] { header }.Concat(Release.Select(Song)) };
        }

        object NetEase(Uri uri)
        {
            var header = new { id = NetEaseAlbumId, name = Album, size = Release.Length,
                publishTime = ReleaseTime + (change == "wrong-date" ? 864000000L : 0),
                artist = new { id = 710099, name = change == "wrong-album-credit" ? "Fixture Other Composer" : PrimaryArtist } };
            object Song(Track t, int i, bool directory)
            {
                string artist = directory && change == "no-repeated-credit" && i != index ? t.Artist : PrimaryArtist;
                string title = directory && i == Release.Length - 1 ? change switch
                {
                    "edition" => t.Title + " (Live)",
                    "duplicate-title" => Release[index].Title,
                    _ => t.Title
                } : t.Title;
                double? duration = t.DurationMs + (i == index ? change == "target-duration" ? 2 : sourceDelta : 0);
                if (directory && i == Release.Length - 1)
                    duration = change == "sibling-duration" ? t.DurationMs + 151
                        : change == "duplicate-duration" ? Release[index].DurationMs : duration;
                return new { id = NetEaseSongId + i, name = title, duration,
                    no = directory && change == "positions" && i == 1 ? 1 : i + 1, cd = "1",
                    artists = new[] { new { id = 710099, name = artist } }, album = new { id = NetEaseAlbumId, name = Album } };
            }

            if (uri.AbsolutePath.StartsWith("/api/v1/album/", StringComparison.Ordinal)
                || uri.AbsolutePath.StartsWith("/api/album/", StringComparison.Ordinal))
                return new { code = 200, album = header, songs = Release.Take(change == "incomplete" ? 4 : 5)
                    .Select((t, i) => Song(t, i, directory: true)) };
            if (uri.AbsolutePath == "/api/search/get")
                return new { code = 200, result = new { songs = new[] { Song(Release[index], index, directory: false) } } };
            Assert.Equal("/api/song/lyric", uri.AbsolutePath);
            return new { code = 200, nolyric = change == "flag-only", uncollected = change == "uncollected",
                lrc = new { lyric = change == "flag-only" ? "" : Notice } };
        }
    }

    sealed class Primary(string change) : ILyricsProvider, IAutomaticLyricsSearch
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => VocalCandidate(track, "vocal-conflict");

        public Task<IReadOnlyList<LyricsCandidate>> SearchAutomaticAsync(Track track, IReadOnlyList<LyricsCandidate> known,
            CancellationToken token) => VocalCandidate(track, "expanded-vocal-conflict");

        Task<IReadOnlyList<LyricsCandidate>> VocalCandidate(Track track, string stage)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>(change == stage
                ? [new(91, track, null, "Synthetic words at the morning window", false)]
                : []);
    }

    sealed class Handler(Func<Uri, object> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(respond(request.RequestUri!)))
            });
    }
}
