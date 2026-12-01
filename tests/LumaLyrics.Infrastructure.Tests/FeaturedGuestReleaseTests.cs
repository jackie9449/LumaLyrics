using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class FeaturedGuestReleaseTests
{
    const long AppleId = 541100, AlbumId = 542100, RecordingId = 543100;
    const string Album = "Fixture Paper Lanterns", Artist = "Fixture Brass Choir", Guest = "合成歌手";
    const string Original = "[00:05]A lantern travels through the rain\n[01:10]The quiet windows shine again\n[02:30]We wait until the morning";
    static readonly Track Local = new("Fixture Track 1 (feat. Fixture Singer)", Artist, Album, 180000);

    [Theory]
    [InlineData("", true)]
    [InlineData("group-and-guest", true)]
    [InlineData("wrong-guest", false)]
    [InlineData("wrong-album-artist", false)]
    [InlineData("wrong-edition", false)]
    [InlineData("misplaced-recording", false)]
    [InlineData("different-timing", false)]
    [InlineData("wrong-neighbour-title", false)]
    public async Task NamedGuestMustBeVerifiedAtTheSameReleasePosition(string variant, bool accepted)
    {
        var lyricRequests = new List<long>();
        using var provider = new ResilientLyricsProvider(new EmptyLyricsProvider(), new NetEaseTranslationProvider(
            new Handler(NetEase), TimeSpan.Zero, new Handler(Apple)));
        var result = await provider.LookupAsync(Local, default);
        var selected = AutomaticLyricsMatcher.Select(Local, result)?.Candidate;
        Assert.Equal(accepted, selected is not null);
        if (selected is null)
        {
            Assert.DoesNotContain(RecordingId, lyricRequests);
            return;
        }

        Assert.Equal(RecordingId, selected.Id);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", selected.Content, selected.SourceLabel,
            false, 0, false, ProviderJson: selected.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, Local));
        var json = JsonNode.Parse(selected.RawJson)!;
        json["ReleaseEvidence"]!["FeaturedTrack"]!["TrackIndex"] = 3;
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = json.ToJsonString() }, Local));

        object Apple(Uri uri)
        {
            bool japanese = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            object header = new { wrapperType = "collection", collectionId = AppleId, artistId = AppleId * 10,
                collectionName = Album, artistName = Artist, trackCount = 6, releaseDate = "2022-01-01" };
            var songs = Enumerable.Range(0, 6).Select(index => (object)new
            {
                kind = "song", collectionId = AppleId, trackId = AppleId * 100 + index,
                trackName = index == 0 && !japanese ? Local.Title : $"合成曲{index} (feat. {Guest})",
                artistName = Artist, collectionName = Album, discNumber = 1, trackNumber = index + 1,
                trackTimeMillis = 180000 + index * 9000
            });
            return new { results = uri.AbsolutePath == "/lookup" ? songs.Prepend(header) : songs };
        }

        object NetEase(Uri uri)
        {
            if (uri.AbsolutePath == "/api/song/lyric")
            {
                lyricRequests.Add(long.Parse(uri.Query.Split('&')[0][4..]));
                return new { code = 200, lrc = new { lyric = Original } };
            }
            var songs = Enumerable.Range(0, 6).Select(index => new
            {
                id = RecordingId + index,
                name = index == 3 && variant == "wrong-neighbour-title" ? "Unrelated fixture title" : $"合成曲{index}",
                artists = (index != 0 || variant == "wrong-guest" ? new[] { "Other Fixture Performer" }
                    : variant == "group-and-guest" ? [Artist, Guest] : [Guest]).Select(name => new { name }).ToArray(),
                duration = 180000 + index * 9000 + (index == 3 && variant == "different-timing" ? 170 : 30),
                album = new { id = AlbumId, name = Album }, disc = 1,
                position = index < 2 && variant == "misplaced-recording" ? 2 - index : index + 1
            }).ToArray();
            var album = new { id = AlbumId, name = Album, size = songs.Length, songs,
                artist = new { name = variant == "wrong-album-artist" ? "Different Fixture Group" : Artist },
                publishTime = variant == "wrong-edition" ? 1642982400000L : 1640995200000L };
            if (uri.AbsolutePath == $"/api/album/{AlbumId}") return new { code = 200, album };
            if (uri.Query.Contains("type=10", StringComparison.Ordinal))
                return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            return new { code = 200, result = new { songs = Array.Empty<object>() } };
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
