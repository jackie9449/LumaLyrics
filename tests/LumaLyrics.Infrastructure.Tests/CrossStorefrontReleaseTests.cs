using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class CrossStorefrontReleaseTests
{
    const long PublishedAlbum = 910101, AlternateAlbum = 910102;
    const string Album = "Fixture Paper Lanterns", Artist = "Fixture Garden Choir";
    static readonly Track Local = new("Fixture Track 1", Artist, Album, 180000);

    [Theory]
    [InlineData("", true)]
    [InlineData("bilingual-album", true)]
    [InlineData("bilingual-album-shared-duration", true)]
    [InlineData("bilingual-album-target-duration", false)]
    [InlineData("wrong-bilingual-album", false)]
    [InlineData("featured-japanese-edition", true)]
    [InlineData("different-album", false)]
    [InlineData("different-artist", false)]
    [InlineData("different-date", false)]
    [InlineData("different-duration", false)]
    [InlineData("different-order", false)]
    [InlineData("different-version", false)]
    [InlineData("ambiguous-pressings", false)]
    public async Task RegionalIdsCanDifferWhenTheEntireAppleReleaseAgrees(string variant, bool matched)
    {
        using var catalog = new AppleReleaseCatalog(new Handler(variant));
        bool featured = variant == "featured-japanese-edition";
        var track = featured ? Local with { Title = Local.Title + " (feat. Fixture Singer)" } : Local;
        var release = await catalog.FindAsync(track, default, preferChinese: featured);
        Assert.Equal(matched, release is not null);
        if (matched)
        {
            Assert.Equal(PublishedAlbum, release!.Published.Id);
            Assert.Equal(AlternateAlbum, release.Localized.Id);
            Assert.Equal(featured ? "合成曲名1 (feat. 合成歌手)" : "合成曲名1", release.FindDistinctRecording(track)!.Value.Localized.Title);
            if (variant == "bilingual-album-shared-duration")
            {
                var ambiguous = Local with { Title = "Fixture Track 2", DurationMs = 185000 };
                Assert.Null(release.FindDistinctRecording(ambiguous));
                Assert.Null(await catalog.FindAsync(ambiguous, default));
            }
        }
    }

    sealed class Handler(string variant) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            bool japanese = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            bool isLookup = uri.AbsolutePath == "/lookup";
            bool albumSearch = uri.Query.Contains("entity=album", StringComparison.Ordinal);
            IEnumerable<object> rows;
            if (japanese && isLookup && uri.Query.Contains($"id={PublishedAlbum}&", StringComparison.Ordinal)) rows = [];
            else if (japanese && albumSearch)
            {
                rows = variant == "ambiguous-pressings" ? [Header(AlternateAlbum), Header(AlternateAlbum + 1)] : [Header(AlternateAlbum)];
            }
            else
            {
                long id = !japanese ? PublishedAlbum : uri.Query.Contains($"id={AlternateAlbum + 1}&", StringComparison.Ordinal)
                    ? AlternateAlbum + 1 : AlternateAlbum;
                var tracks = Enumerable.Range(1, 6).Select(i => Song(id, i));
                rows = isLookup ? tracks.Prepend(Header(id)) : tracks;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { results = rows }))
            });
        }

        object Header(long id) => new
        {
            wrapperType = "collection", collectionId = id, artistName = Artist,
            artistId = id != PublishedAlbum && variant == "different-artist" ? 83002 : 83001,
            collectionName = AlbumName(id),
            releaseDate = id != PublishedAlbum && variant == "different-date" ? "2020-01-02" : "2020-01-01", trackCount = 6
        };

        object Song(long id, int index) => new
        {
            kind = "song", collectionId = id, trackId = id * 100 + index, artistName = Artist, collectionName = AlbumName(id),
            trackName = (id == PublishedAlbum ? $"Fixture Track {index}" : $"合成曲名{index}")
                + (variant == "different-version" && id != PublishedAlbum && index == 2 ? " (Demo)" : "")
                + (variant == "featured-japanese-edition" && index == 1
                    ? id == PublishedAlbum ? " (feat. Fixture Singer)" : " (feat. 合成歌手)" : ""),
            discNumber = 1, trackNumber = id != PublishedAlbum && variant == "different-order" && index <= 2 ? 3 - index : index,
            trackTimeMillis = 180000 + DurationIndex(index) * 5000 + (id != PublishedAlbum && variant == "different-duration" && index == 2 ? 1 : 0)
        };

        string AlbumName(long id) => id == PublishedAlbum ? Album : variant switch
        {
            "different-album" => "Other Fixture Album",
            "wrong-bilingual-album" => "合成ランタン - Other Fixture Album",
            "bilingual-album" or "bilingual-album-shared-duration" or "bilingual-album-target-duration" => "合成ランタン - " + Album,
            _ => Album
        };

        int DurationIndex(int index) => (variant, index) switch
        {
            ("bilingual-album-shared-duration", 3) => 1,
            ("bilingual-album-target-duration", 3) => 0,
            _ => index - 1
        };
    }
}
