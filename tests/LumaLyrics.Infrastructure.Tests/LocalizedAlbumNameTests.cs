using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class LocalizedAlbumNameTests
{
    const long AppleAlbum = 710100, SourceAlbum = 720100, SourceSong = 720200;
    const string Artist = "Fixture Lantern Ensemble", Singer = "Fixture Guest Vocalist";
    const string Album = "Fixture Lantern Room (with " + Singer + ") - EP";
    const string NativeAlbum = "合成ランタン室";
    const string Original = "[00:03]A lamp in the empty room\n[01:10]We walk through the gentle rain\n[02:20]Morning light on the quiet hills";
    static readonly Track Local = new("Fixture Title 0 (with " + Singer + ")", Artist, Album, 178000);

    [Theory]
    [InlineData("", true)]
    [InlineData("empty-earlier-edition", true)]
    [InlineData("overfull-localized-query", true)]
    [InlineData("unverified-header-candidate", true)]
    [InlineData("different-neighbour-album", false)]
    [InlineData("different-album-guest", false)]
    [InlineData("different-vocalist", false)]
    [InlineData("different-length", false)]
    [InlineData("different-release-type", false)]
    public async Task MemberAlbumNameAndGuestCreditNeedWholeReleaseEvidence(string variant, bool accepted)
    {
        using var provider = new ResilientLyricsProvider(new EmptyLyricsProvider(), new NetEaseTranslationProvider(
            new Handler(NetEase), TimeSpan.Zero, new Handler(Apple)));
        var result = await provider.LookupAsync(Local, default);
        var chosen = AutomaticLyricsMatcher.Select(Local, result)?.Candidate;
        Assert.Equal(accepted, chosen is not null);
        if (chosen is null) return;

        Assert.Equal(SourceSong, chosen.Id);
        Assert.Equal(Original, chosen.Content);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", chosen.Content, chosen.SourceLabel,
            false, 0, false, ProviderJson: chosen.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, Local));

        object Apple(Uri uri)
        {
            bool native = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            var header = new { wrapperType = "collection", collectionId = AppleAlbum, artistId = 710001,
                collectionName = Album, artistName = Artist, trackCount = 6, releaseDate = "2020-01-01" };
            string albumGuest = variant == "different-album-guest" ? "Different Fixture Guest" : Singer;
            var songs = Enumerable.Range(0, 6).Select(i => (object)new
            {
                kind = "song", trackId = AppleAlbum * 10 + i, collectionId = AppleAlbum,
                trackName = (native ? $"合成ソング{i}" : $"Fixture Title {i}") + " (with " + Singer + ")", artistName = Artist,
                collectionName = !native ? Album : i == 2 && variant == "different-neighbour-album"
                    ? "他の作品" : NativeAlbum + " (with " + albumGuest + ") - EP",
                trackTimeMillis = 178000 + 6000 * i, discNumber = 1, trackNumber = i + 1
            }).ToArray();
            object[] results = uri.AbsolutePath == "/lookup" ? [header, .. songs] : songs;
            return new { results };
        }

        object NetEase(Uri uri)
        {
            if (uri.AbsolutePath == "/api/song/lyric")
                return new { code = 200, lrc = new { lyric = uri.Query.StartsWith($"?id={SourceSong + 100}&", StringComparison.Ordinal) ? "" : Original } };
            string sourceAlbum = variant == "different-release-type" ? NativeAlbum + " - Single" : NativeAlbum;
            var songs = Enumerable.Range(0, 6).Select(i => (object)new
            {
                id = SourceSong + i, name = $"合成ソング{i}",
                artists = new[] { new { name = i == 2 && variant == "different-vocalist" ? "Wrong Fixture Guest" : Singer } },
                duration = 178000 + 6000 * i + (i == 2 && variant == "different-length" ? 175 : 40),
                album = new { id = SourceAlbum, name = sourceAlbum }, disc = "1", position = i + 1
            }).ToArray();
            var album = new { id = SourceAlbum, name = sourceAlbum, size = 6, publishTime = 1577923200000L,
                artist = new { name = Artist }, songs };
            var headerCandidate = new { id = SourceAlbum + 100, name = Album, size = 6,
                publishTime = 1577923200000L, artist = new { name = Artist }, songs = songs.Take(1).ToArray() };
            if (uri.AbsolutePath == $"/api/album/{SourceAlbum}") return new { code = 200, album };
            if (uri.AbsolutePath == $"/api/album/{SourceAlbum + 100}") return new { code = 200, album = headerCandidate };
            if (uri.Query.Contains("type=10", StringComparison.Ordinal))
            {
                string query = Uri.UnescapeDataString(uri.Query);
                if (variant == "unverified-header-candidate" && query.StartsWith("?s=Fixture Lantern Room", StringComparison.Ordinal))
                    return new { code = 200, result = new { albumCount = 1, albums = new[] { headerCandidate } } };
                bool usesNativeAlbum = query.StartsWith("?s=" + NativeAlbum + "&", StringComparison.Ordinal);
                bool refined = query.StartsWith($"?s={NativeAlbum} {Artist}&", StringComparison.Ordinal);
                int count = usesNativeAlbum && variant == "overfull-localized-query" ? 27 : usesNativeAlbum || refined ? 1 : 0;
                return new { code = 200, result = new { albumCount = count, albums = count > 0 ? new[] { album } : [] } };
            }
            if (variant == "empty-earlier-edition")
            {
                var earlierEdition = new { id = SourceSong + 100, name = Local.Title,
                    artists = new[] { new { name = Artist } }, duration = 178000, album = new { id = SourceAlbum + 100, name = Album } };
                return new { code = 200, result = new { songs = new[] { earlierEdition } } };
            }
            return new { code = 200, result = new { songs } };
        }
    }

    sealed class Handler(Func<Uri, object> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(response(request.RequestUri!))) });
    }

    sealed class EmptyLyricsProvider : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
