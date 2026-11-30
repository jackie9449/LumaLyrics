using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class LiveCastReleaseTests
{
    const long AppleAlbum = 815100, NetEaseAlbum = 825100, NetEaseSong = 826100;
    const string PublishedAlbum = "Fixture Festival - Das Musical (Gesamtaufnahme Live)";
    const string SourceAlbum = "Fixture Festival-Das Musical-Gesamtaufnahme (Original Cast Fixture City) (Live)";
    const string Cast = "Original Cast Fixture City";
    const string Original = "[00:02]We cross the garden together\n[01:02]The evening flowers are open\n[02:10]We leave the lantern burning";

    [Theory]
    [InlineData("", 0, true)]
    [InlineData("legacy-offset-number", 0, true)]
    [InlineData("same-duration-distinct-titles", 0, true)]
    [InlineData("same-duration-shared-title", 0, false)]
    [InlineData("one-other-title", 0, true)]
    [InlineData("one-other-title", 2, false)]
    [InlineData("one-other-title", 3, true)]
    [InlineData("two-other-titles", 0, false)]
    [InlineData("named-anchor-missing", 0, false)]
    [InlineData("different-cast", 0, false)]
    [InlineData("different-date", 0, false)]
    [InlineData("wrong-track-order", 0, false)]
    [InlineData("different-duration", 0, false)]
    [InlineData("different-version", 0, false)]
    public async Task LiveCastCreditRequiresTheSameFullRecording(string variant, int index, bool accepted)
    {
        var fixture = new Fixture(variant);
        using var provider = new ResilientLyricsProvider(new EmptyLyricsProvider(), new NetEaseTranslationProvider(
            new Handler(fixture.NetEase), TimeSpan.Zero, new Handler(fixture.Apple)));
        var track = fixture.Tracks[index];
        var candidates = await provider.LookupAsync(track, default);
        var candidate = AutomaticLyricsMatcher.Select(track, candidates)?.Candidate;
        Assert.Equal(accepted, candidate is not null);
        if (candidate is null)
        {
            Assert.DoesNotContain(NetEaseSong + index, fixture.LyricRequests);
            return;
        }

        Assert.Equal(NetEaseSong + index, candidate.Id);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", candidate.Content, candidate.SourceLabel,
            false, 0, false, ProviderJson: candidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));
        var raw = JsonNode.Parse(candidate.RawJson)!;
        if (variant == "same-duration-distinct-titles")
        {
            var titles = raw["ReleaseEvidence"]!["LiveCast"]!["SimilarTitles"]!.AsArray();
            Assert.Single(titles);
            var saved = titles[0]!.DeepClone();
            titles.Clear();
            Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
            titles.Add(saved);
        }
        raw["ReleaseEvidence"]!["LiveCast"]!["SourceAlbumArtist"] = "Original Cast Other City";
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
    }

    sealed class Fixture(string variant)
    {
        public List<long> LyricRequests { get; } = [];
        public Track[] Tracks { get; } = Enumerable.Range(0, 6).Select(i =>
            new Track(i == 3 ? "Fixture Song für's Fest [Live]" : $"Fixture Act {(i == 2 && variant == "same-duration-shared-title" ? 0 : i)} (Live)",
                $"Fixture Performer {i}", PublishedAlbum,
                162000 + (i == 2 && variant is "same-duration-distinct-titles" or "same-duration-shared-title" ? 0 : 5000 * i))).ToArray();

        public object Apple(Uri uri)
        {
            var header = new { wrapperType = "collection", collectionId = AppleAlbum, artistId = 815010,
                collectionName = PublishedAlbum, artistName = "Fixture Theatre Ensemble", trackCount = 6, releaseDate = "2020-01-01" };
            var songs = Tracks.Select((t, i) => (object)new
            {
                kind = "song", collectionId = AppleAlbum, trackId = AppleAlbum * 10 + i, trackName = t.Title,
                artistName = t.Artist, collectionName = t.Album, trackTimeMillis = (long)t.DurationMs!.Value, discNumber = 1, trackNumber = i + 1
            }).ToArray();
            object[] results = uri.AbsolutePath == "/lookup" ? [header, .. songs] : songs;
            return new { results };
        }

        public object NetEase(Uri uri)
        {
            if (uri.AbsolutePath == "/api/song/lyric")
            {
                LyricRequests.Add(long.Parse(uri.Query.Split('&')[0][4..]));
                return new { code = 200, lrc = new { lyric = Original } };
            }

            string headerArtist = variant == "different-cast" ? "Original Cast Other City" : Cast;
            var songs = Tracks.Select((t, i) => (object)new
            {
                id = NetEaseSong + i, name = Title(i), artists = new[] { new { name = i == 1 && variant != "named-anchor-missing" ? t.Artist : Cast } },
                duration = t.DurationMs + (i == 3 && variant == "different-duration" ? 170 : 30),
                album = new { id = NetEaseAlbum, name = SourceAlbum }, disc = "1",
                position = variant == "legacy-offset-number" && uri.AbsolutePath == $"/api/album/{NetEaseAlbum}"
                    ? 50 + i : variant == "wrong-track-order" && i < 2 ? 2 - i : i + 1
            }).ToArray();
            var album = new { id = NetEaseAlbum, name = SourceAlbum, size = 6,
                publishTime = variant == "different-date" ? 1579046400000L : 1577923200000L, artist = new { name = headerArtist }, songs };
            if (uri.AbsolutePath == $"/api/album/{NetEaseAlbum}" || uri.AbsolutePath == $"/api/v1/album/{NetEaseAlbum}")
                return new { code = 200, album };
            if (uri.Query.Contains("type=10", StringComparison.Ordinal)) return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            return new { code = 200, result = new { songs } };
        }

        string Title(int index) => (variant, index) switch
        {
            ("one-other-title" or "two-other-titles", 2) => "Different Fixture Song",
            ("same-duration-shared-title", 2) => "Fixture Act 0",
            ("two-other-titles", 3) => "Another Fixture Song",
            ("different-version", 3) => "Fixture Act 3 (Radio Edit)",
            (_, 3) => "Fixture Song für´s Fest",
            _ => $"Fixture Act {index}"
        };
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
