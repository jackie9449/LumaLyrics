using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class TranslatedTitleReleaseTests
{
    const long AppleAlbum = 920100, AppleSong = 921100, NetEaseAlbum = 930100, NetEaseSong = 931100;
    const string Artist = "Fixture Oak Ensemble", Album = "Fixture Oak Room";
    const string Original = "[00:03]A lamp in the empty room\n[01:10]We walk through the gentle rain\n[02:20]Morning light on the quiet hills";

    [Theory]
    [InlineData("", 0, true)]
    [InlineData("", 5, false)]
    [InlineData("ambiguous-duration", 0, false)]
    [InlineData("second-edit", 0, false)]
    [InlineData("reordered", 0, false)]
    [InlineData("same-script-mismatch", 0, false)]
    [InlineData("wrong-version", 0, false)]
    [InlineData("different-album-artist", 0, false)]
    public async Task TranslatedTitleRequiresTheWholeRelease(string variant, int index, bool accepted)
    {
        var fixture = new Fixture(variant);
        using var provider = fixture.Provider();
        var track = fixture.Tracks[index];
        var result = await provider.LookupAsync(track, default);
        var chosen = AutomaticLyricsMatcher.Select(track, result)?.Candidate;
        if (!accepted)
        {
            Assert.Null(chosen);
            Assert.DoesNotContain(NetEaseSong + index, fixture.LyricRequests);
            return;
        }

        Assert.NotNull(chosen);
        Assert.Equal(NetEaseSong + index, chosen.Id);
        Assert.StartsWith("合成曲名", chosen.Track.Title);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", chosen.Content, chosen.SourceLabel,
            false, 0, false, ProviderJson: chosen.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));

        var raw = JsonNode.Parse(chosen.RawJson)!.AsObject();
        var evidence = raw["ReleaseEvidence"]!["TranslatedTitle"]!.AsObject();
        evidence["TrackIndex"] = 1;
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
    }

    sealed class Fixture(string variant)
    {
        public Track[] Tracks { get; } = Enumerable.Range(0, 6).Select(i =>
            new Track($"Fixture Title {i}", Artist, Album,
                178000 + (variant == "ambiguous-duration" && i == 2 ? 0 : i) * 6000)).ToArray();
        public List<long> LyricRequests { get; } = [];

        public ResilientLyricsProvider Provider() => new(new EmptyLyricsProvider(), new NetEaseTranslationProvider(
            new Handler(NetEase), TimeSpan.Zero, new Handler(Apple)));

        object Apple(Uri uri)
        {
            var header = new { wrapperType = "collection", collectionId = AppleAlbum, artistId = 920001,
                collectionName = Album, artistName = Artist, trackCount = Tracks.Length, releaseDate = "2020-01-01" };
            var songs = Tracks.Select((t, i) => (object)new
            {
                kind = "song", trackId = AppleSong + i, collectionId = AppleAlbum,
                trackName = t.Title, artistName = t.Artist, collectionName = t.Album,
                trackTimeMillis = (long)t.DurationMs!.Value, discNumber = 1, trackNumber = i + 1
            }).ToArray();
            object[] results = uri.AbsolutePath == "/lookup" ? [header, .. songs] : songs;
            return new { results };
        }

        object NetEase(Uri uri)
        {
            if (uri.AbsolutePath == "/api/song/lyric")
            {
                long id = long.Parse(uri.Query.Split('&')[0][4..]);
                LyricRequests.Add(id);
                return new { code = 200, lrc = new { lyric = Original } };
            }
            var songs = Tracks.Select((t, i) => (object)new
            {
                id = NetEaseSong + i,
                name = i == 1 && variant == "same-script-mismatch" ? "Unrelated Fixture Name"
                    : $"合成曲名{i}" + (i == 1 && variant == "wrong-version" ? " (Demo)" : ""),
                artists = new[] { new { name = Artist } },
                duration = t.DurationMs + (i == 5 || variant == "second-edit" && i == 1 ? 4800 : 45),
                album = new { id = NetEaseAlbum, name = Album },
                disc = "1", position = variant == "reordered" && i < 2 ? 2 - i : i + 1
            }).ToArray();
            var album = new { id = NetEaseAlbum, name = Album, size = Tracks.Length, publishTime = 1579046400000L,
                artist = new { name = variant == "different-album-artist" ? "Other Fixture Artist" : Artist }, songs };
            if (uri.AbsolutePath == $"/api/album/{NetEaseAlbum}") return new { code = 200, album };
            if (uri.Query.Contains("type=10", StringComparison.Ordinal))
                return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            return new { code = 200, result = new { songs } };
        }
    }

    sealed class Handler(Func<Uri, object> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(respond(request.RequestUri!))) });
    }

    sealed class EmptyLyricsProvider : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
