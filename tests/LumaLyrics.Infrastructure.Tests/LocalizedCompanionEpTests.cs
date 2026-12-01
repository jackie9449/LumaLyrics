using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class LocalizedCompanionEpTests
{
    const long ArtistId = 542100, PublishedId = 542200, LocalizedId = 542300;
    const string PublishedAlbum = "Fixture Evening Ballads - EP", LocalizedAlbum = "合成夕暮曲集 - EP";
    const string Artist = "Fixture Night Choir", LocalizedArtist = "合成合唱団";

    [Theory]
    [InlineData("", true)]
    [InlineData("wrong-artist", false)]
    [InlineData("wrong-date", false)]
    [InlineData("wrong-number", false)]
    [InlineData("shifted-duration", false)]
    [InlineData("wrong-version", false)]
    [InlineData("ambiguous-vocal-duration", false)]
    [InlineData("two-editions", false)]
    public async Task NativeEpCanBeIdentifiedByArtistAndCompleteVocalAndBackingPositions(string variant, bool matched)
    {
        using var catalog = new AppleReleaseCatalog(new Handler(variant));
        var local = new Track("Fixture Song 1", Artist, PublishedAlbum, 170000);
        var release = await catalog.FindAsync(local, CancellationToken.None);
        Assert.Equal(matched, release is not null);
        if (release is null) return;
        Assert.Equal(LocalizedId, release.Localized.Id);
        Assert.Equal("合成曲1", release.FindDistinctRecording(local)!.Value.Localized.Title);
        var backing = local with { Title = local.Title + " (Off Vocal)" };
        Assert.Equal("合成曲1 (off vocal)", (await catalog.FindAsync(backing, default))!.FindDistinctRecording(backing)!.Value.Localized.Title);
    }

    sealed class Handler(string variant) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            bool japan = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            bool lookup = uri.AbsolutePath == "/lookup";
            bool album = uri.Query.Contains("entity=album", StringComparison.Ordinal);
            object[] rows;
            if (japan && lookup && album)
            {
                Assert.Contains($"id={ArtistId}&", uri.Query, StringComparison.Ordinal);
                rows = variant == "two-editions" ? [Header(LocalizedId), Header(LocalizedId + 1)] : [Header(LocalizedId)];
            }
            else if (japan && (!lookup || uri.Query.Contains($"id={PublishedId}&", StringComparison.Ordinal)))
            {
                rows = [];
            }
            else
            {
                long id = !japan ? PublishedId : uri.Query.Contains($"id={LocalizedId + 1}&", StringComparison.Ordinal)
                    ? LocalizedId + 1 : LocalizedId;
                var songs = Enumerable.Range(1, 6).Select(index => Song(id, index)).ToArray();
                rows = lookup ? [Header(id), .. songs] : songs;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(new { results = rows })) });
        }

        object Header(long id) => new
        {
            wrapperType = "collection", collectionId = id, artistId = id != PublishedId && variant == "wrong-artist" ? ArtistId + 1 : ArtistId,
            artistName = id == PublishedId ? Artist : LocalizedArtist, collectionName = id == PublishedId ? PublishedAlbum : LocalizedAlbum,
            releaseDate = id != PublishedId && variant == "wrong-date" ? "2024-02-02" : "2024-02-01", trackCount = 6
        };

        object Song(long id, int index)
        {
            bool native = id != PublishedId;
            int song = index > 3 ? index - 3 : index;
            bool namedBacking = index > 3 && !(native && variant == "wrong-version" && index == 4);
            return new
            {
                kind = "song", collectionId = id, trackId = id * 100 + index,
                trackName = (native ? $"合成曲{song}" : $"Fixture Song {song}") + (namedBacking ? " (off vocal)" : ""),
                artistName = native ? LocalizedArtist : Artist, collectionName = native ? LocalizedAlbum : PublishedAlbum,
                discNumber = 1, trackNumber = native && variant == "wrong-number" && index <= 2 ? 3 - index : index,
                trackTimeMillis = 170000 + (variant == "ambiguous-vocal-duration" && song == 2 ? 0 : 8000 * (song - 1))
                    + (native && variant == "shifted-duration" && index == 3 ? 1 : 0)
            };
        }
    }
}
