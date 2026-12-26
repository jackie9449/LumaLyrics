using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AppleAlbumCatalogTests
{
    private const long AlbumId = 7100;
    private const string AlbumName = "Paper Lanterns", LocalizedName = "紙の灯り", Artist = "Garden Choir";
    private static readonly Track FirstTrack = new("Evening Song", Artist, AlbumName, 180000);
    private static readonly Track SecondTrack = new("Morning Song", Artist, AlbumName, 192000);
    private static readonly Track LocalizedFirst = FirstTrack with { Title = "夕べの歌", Album = LocalizedName };
    private static readonly Track LocalizedSecond = SecondTrack with { Title = "朝の歌", Album = LocalizedName };

    [Fact]
    public async Task VerifiedReleaseReturnsTracksInThePlayingAlbumsLanguageAndCatalogOrder()
    {
        using var catalog = new AppleAlbumCatalog(new CatalogHandler(japaneseAvailable: true));

        var published = await catalog.FindAlbumAsync(FirstTrack, default);
        Assert.NotNull(published);
        Assert.Equal((AlbumId, AlbumName, Artist), (published.AlbumId, published.Name, published.Artist));
        Assert.Equal([FirstTrack, SecondTrack], published.Tracks);

        var localized = await catalog.FindAlbumAsync(LocalizedFirst, default);
        Assert.NotNull(localized);
        Assert.Equal((AlbumId, LocalizedName, Artist), (localized.AlbumId, localized.Name, localized.Artist));
        Assert.Equal([LocalizedFirst, LocalizedSecond], localized.Tracks);
    }

    [Fact]
    public async Task IdenticalAlbumNamesKeepTheArtistLanguageOfThePlayingRecording()
    {
        const string japaneseArtist = "ウィーザー";
        var playing = new Track("Beach Boys", "Weezer", "Pacific Daydream", 231000);
        var second = playing with { Title = "Feels Like Summer", DurationMs = 195000 };
        using var catalog = new AppleAlbumCatalog(new CatalogHandler(japaneseAvailable: true)
        {
            Published = (playing, second),
            Localized = (playing with { Artist = japaneseArtist }, second with { Artist = japaneseArtist })
        });

        var published = await catalog.FindAlbumAsync(playing, default);
        Assert.NotNull(published);
        Assert.Equal("Weezer", published.Artist);
        Assert.Equal([playing, second], published.Tracks);

        var localized = await catalog.FindAlbumAsync(playing with { Artist = japaneseArtist }, default);
        Assert.NotNull(localized);
        Assert.Equal(japaneseArtist, localized.Artist);
        Assert.All(localized.Tracks, song => Assert.Equal(japaneseArtist, song.Artist));
    }

    [Fact]
    public async Task NativeTitleAndAlbumCannotReplaceALatinPlayingArtist()
    {
        var jpFirst = LocalizedFirst with { Artist = "ガーデン・クワイア" };
        var jpSecond = LocalizedSecond with { Artist = jpFirst.Artist };
        using var catalog = new AppleAlbumCatalog(new CatalogHandler(japaneseAvailable: true)
        {
            Localized = (jpFirst, jpSecond)
        });

        var album = await catalog.FindAlbumAsync(jpFirst with { Artist = Artist }, default);
        Assert.NotNull(album);
        Assert.Equal((AlbumName, Artist), (album.Name, album.Artist));
        Assert.Equal([FirstTrack, SecondTrack], album.Tracks);
    }

    [Fact]
    public async Task TaiwaneseTitlesCanBeSelectedWhenTheLatinArtistIsPreserved()
    {
        var twFirst = FirstTrack with { Title = "夜晚之歌", Album = "紙燈籠" };
        var twSecond = SecondTrack with { Title = "清晨之歌", Album = twFirst.Album };
        using var catalog = new AppleAlbumCatalog(new CatalogHandler(taiwaneseAvailable: true)
        {
            Localized = (twFirst, twSecond)
        });

        var album = await catalog.FindAlbumAsync(twFirst, default);
        Assert.NotNull(album);
        Assert.Equal((twFirst.Album, Artist), (album.Name, album.Artist));
        Assert.Equal([twFirst, twSecond], album.Tracks);
    }

    [Fact]
    public async Task CompilationRejectsAnAliasThatLocalizesAnotherTrackArtist()
    {
        var jpFirst = FirstTrack with { Album = AlbumName + " - Single" };
        var jpSecond = SecondTrack with { Album = jpFirst.Album, Artist = "ガーデン・クワイア" };
        using var catalog = new AppleAlbumCatalog(new CatalogHandler(japaneseAvailable: true)
        {
            Localized = (jpFirst, jpSecond),
            AlbumArtist = "Various Artists"
        });

        var album = await catalog.FindAlbumAsync(jpFirst, default);
        Assert.NotNull(album);
        Assert.Equal((AlbumName, "Various Artists"), (album.Name, album.Artist));
        Assert.Equal([FirstTrack, SecondTrack], album.Tracks);
    }

    [Fact]
    public async Task UsOnlyFallbackRequiresOneAlbumAndOneMatchingRecording()
    {
        using var catalog = new AppleAlbumCatalog(new CatalogHandler());
        var published = await catalog.FindAlbumAsync(FirstTrack, default);
        Assert.NotNull(published);
        Assert.Equal((AlbumId, AlbumName, Artist), (published.AlbumId, published.Name, published.Artist));
        Assert.Equal([FirstTrack, SecondTrack], published.Tracks);

        using var ambiguous = new AppleAlbumCatalog(new CatalogHandler(multipleAlbums: true));
        Assert.Null(await ambiguous.FindAlbumAsync(FirstTrack, default));

        using var repeated = new AppleAlbumCatalog(new CatalogHandler(repeatedRecording: true));
        Assert.Null(await repeated.FindAlbumAsync(FirstTrack, default));
    }

    private sealed class CatalogHandler(bool japaneseAvailable = false, bool multipleAlbums = false,
        bool repeatedRecording = false, bool taiwaneseAvailable = false) : HttpMessageHandler
    {
        public (Track First, Track Second) Published { get; init; } = (FirstTrack, SecondTrack);
        public (Track First, Track Second) Localized { get; init; } = (LocalizedFirst, LocalizedSecond);
        public string? AlbumArtist { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            bool japanese = uri.Query.Contains("country=jp&", StringComparison.Ordinal);
            bool taiwanese = uri.Query.Contains("country=tw&", StringComparison.Ordinal);
            var tracks = japanese || taiwanese ? Localized : Published;
            var first = tracks.First;
            var second = repeatedRecording ? first : tracks.Second;
            object[] rows = (uri.AbsolutePath, japanese && !japaneseAvailable || taiwanese && !taiwaneseAvailable) switch
            {
                (_, true) => [],
                ("/search", false) when multipleAlbums => [Song(AlbumId, first, 1), Song(AlbumId + 1, first, 1)],
                ("/search", false) => [Song(AlbumId, first, 1)],
                ("/lookup", false) when uri.Query.Contains($"id={AlbumId}&", StringComparison.Ordinal) =>
                    [Header(first), Song(AlbumId, second, 2), Song(AlbumId, first, 1)],
                _ => throw new InvalidOperationException($"Unexpected test request: {uri}")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { results = rows }))
            });
        }

        private object Header(Track track) => new
        {
            wrapperType = "collection", collectionId = AlbumId, artistId = 7300, artistName = AlbumArtist ?? track.Artist,
            collectionName = track.Album, trackCount = 2
        };

        private static object Song(long albumId, Track track, int index) => new
        {
            kind = "song", collectionId = albumId, trackId = albumId * 10 + index, artistName = track.Artist,
            collectionName = track.Album, trackName = track.Title, discNumber = 1, trackNumber = index,
            trackTimeMillis = (long)track.DurationMs!.Value
        };
    }
}
