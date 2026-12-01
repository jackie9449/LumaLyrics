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
    [InlineData("ep-catalog-suffix", 0, true)]
    [InlineData("conflicting-release-kinds", 0, false)]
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

    [Theory]
    [InlineData("", true)]
    [InlineData("multiplication-credit", true)]
    [InlineData("legacy-no-positions", true)]
    [InlineData("legacy-conflicting-positions", false)]
    [InlineData("conflicting-guest-credit", false)]
    [InlineData("wrong-version", false)]
    [InlineData("different-album-artist", false)]
    [InlineData("different-recording-length", false)]
    [InlineData("same-script-mismatch", false)]
    [InlineData("unknown-release-date", false)]
    [InlineData("ambiguous-duration", false)]
    public async Task DisplayCreditsRequireTheVerifiedRelease(string variant, bool accepted)
    {
        var fixture = new Fixture(variant, creditedTitles: true);
        using var provider = fixture.Provider();
        var track = fixture.Tracks[0];
        var result = await provider.LookupAsync(track, default);
        var chosen = AutomaticLyricsMatcher.Select(track, result)?.Candidate;
        if (!accepted)
        {
            Assert.Null(chosen);
            Assert.DoesNotContain(NetEaseSong, fixture.LyricRequests);
            Assert.False(fixture.UsedNumberedAlbumEndpoint);
            return;
        }

        Assert.NotNull(chosen);
        Assert.Equal(NetEaseSong, chosen.Id);
        Assert.Equal(variant == "legacy-no-positions", fixture.UsedNumberedAlbumEndpoint);
        if (variant != "multiplication-credit") Assert.Contains("(feat.", track.Title, StringComparison.Ordinal);
        Assert.Equal("Fixture Title 0", chosen.Track.Title);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", chosen.Content, chosen.SourceLabel,
            false, 0, false, ProviderJson: chosen.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));

        var raw = JsonNode.Parse(chosen.RawJson)!.AsObject();
        var evidence = raw["ReleaseEvidence"]!["CreditDisplay"]!.AsObject();
        evidence["SourceAlbumArtist"] = "Other Fixture Artist";
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
    }

    [Theory]
    [InlineData("bilingual", true)]
    [InlineData("bilingual-date", false)]
    [InlineData("bilingual-position", false)]
    [InlineData("bilingual-title", false)]
    [InlineData("bilingual-single", false)]
    [InlineData("published-label", true)]
    [InlineData("published-label-date", false)]
    [InlineData("published-label-order", false)]
    [InlineData("published-label-title", false)]
    public async Task BilingualAlbumNameNeedsTheExactNativeRelease(string variant, bool accepted)
    {
        var fixture = new Fixture(variant);
        using var provider = fixture.Provider();
        var track = fixture.Tracks[0];
        var result = await provider.LookupAsync(track, default);
        var candidate = AutomaticLyricsMatcher.Select(track, result)?.Candidate;
        Assert.Equal(accepted, candidate is not null);
        if (candidate is null)
        {
            Assert.DoesNotContain(NetEaseSong, fixture.LyricRequests);
            return;
        }

        Assert.Equal(NetEaseSong, candidate.Id);
        Assert.True(fixture.UsedNumberedAlbumEndpoint);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", candidate.Content, candidate.SourceLabel,
            false, 0, false, ProviderJson: candidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));
        var raw = JsonNode.Parse(candidate.RawJson)!;
        var proof = raw["ReleaseEvidence"]!["BilingualAlbum"]!;
        if (variant == "published-label")
        {
            Assert.Equal(Album, proof["PublishedAlbum"]!.GetValue<string>());
            var localizedAlbum = proof["AppleAlbum"]!.GetValue<string>();
            proof["AppleAlbum"] = "An unverified localized album";
            Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
            proof["AppleAlbum"] = localizedAlbum;
            proof["PublishedAlbum"] = "An unverified alternate album";
        }
        else proof["TrackIndex"] = 1;
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
    }

    sealed class Fixture(string variant, bool creditedTitles = false)
    {
        const string NativeAlbum = "合成ランタン室";
        bool Bilingual => variant.StartsWith("bilingual", StringComparison.Ordinal);
        bool PublishedName => variant.StartsWith("published-label", StringComparison.Ordinal);

        public Track[] Tracks { get; } = Enumerable.Range(0, 6).Select(i =>
            new Track($"Fixture Title {i}" + (creditedTitles && variant != "multiplication-credit"
                ? i == 4 ? " (feat. Fixture Singer (Choir))" : " (feat. Fixture Singer)" : ""), Artist,
                creditedTitles && variant != "multiplication-credit" ? Album + " (feat. Fixture Singer)"
                    : variant is "ep-catalog-suffix" or "conflicting-release-kinds" ? Album + " - EP" : Album,
                178000 + (variant == "ambiguous-duration" && i == 2 ? 0 : i) * 6000)).ToArray();
        public List<long> LyricRequests { get; } = [];
        public bool UsedNumberedAlbumEndpoint { get; private set; }

        public ResilientLyricsProvider Provider() => new(new EmptyLyricsProvider(), new NetEaseTranslationProvider(
            new Handler(NetEase), TimeSpan.Zero, new Handler(Apple)));

        object Apple(Uri uri)
        {
            bool japanese = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            if (creditedTitles && variant != "multiplication-credit" && japanese)
                return new { results = Array.Empty<object>() };
            string appleAlbum = !japanese ? Tracks[0].Album : Bilingual ? NativeAlbum + " - " + Album + " - EP"
                : PublishedName ? NativeAlbum : Tracks[0].Album;
            var header = new { wrapperType = "collection", collectionId = AppleAlbum, artistId = 920001,
                collectionName = appleAlbum, artistName = !creditedTitles ? Artist
                    : variant == "multiplication-credit" ? Artist + "×Fixture Guests" : Artist + " Vs. Fixture Guests",
                trackCount = Tracks.Length, releaseDate = "2020-01-01" };
            var songs = Tracks.Select((t, i) => (object)new
            {
                kind = "song", trackId = AppleSong + i, collectionId = AppleAlbum,
                trackName = japanese && (Bilingual || PublishedName) ? $"合成曲名{i}"
                    : japanese && variant is "ep-catalog-suffix" or "conflicting-release-kinds" ? $"仮題{i}" : t.Title,
                artistName = t.Artist, collectionName = japanese && Bilingual ? NativeAlbum + " - EP" : appleAlbum,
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
            bool numberedEndpoint = uri.AbsolutePath == $"/api/v1/album/{NetEaseAlbum}";
            UsedNumberedAlbumEndpoint |= numberedEndpoint;
            string sourceAlbum = Bilingual ? NativeAlbum + (variant == "bilingual-single" ? " - Single" : "")
                : variant == "conflicting-release-kinds" ? Album + " - Single" : Album;
            var songs = Tracks.Select((t, i) => (object)new
            {
                id = NetEaseSong + i,
                name = i == 1 && variant is "same-script-mismatch" or "bilingual-title" or "published-label-title" ? "Unrelated Fixture Name"
                    : (creditedTitles ? $"Fixture Title {i}" : $"合成曲名{i}") + SourceAnnotation(i),
                artists = new[] { new { name = creditedTitles ? "合成ボーカル" : Artist } },
                duration = t.DurationMs + (variant == "different-recording-length" && i == 1 ? 175
                    : !creditedTitles && !Bilingual && !PublishedName && (i == 5 || variant == "second-edit" && i == 1) ? 4800 : 45),
                album = new { id = NetEaseAlbum, name = sourceAlbum },
                disc = "1", position = variant == "ep-catalog-suffix" && !numberedEndpoint ? 1
                    : variant == "legacy-no-positions" && !numberedEndpoint ? 0
                    : (variant is "reordered" or "bilingual-position" or "published-label-order"
                        || variant == "legacy-conflicting-positions" && !numberedEndpoint) && i < 2 ? 2 - i : i + 1
            }).ToArray();
            var album = new { id = NetEaseAlbum, name = sourceAlbum, size = Tracks.Length,
                publishTime = variant == "unknown-release-date" ? 0L
                    : creditedTitles || Bilingual && variant != "bilingual-date" || PublishedName && variant != "published-label-date"
                        ? 1577923200000L : 1579046400000L,
                artist = new { name = variant == "different-album-artist" ? "Other Fixture Artist" : Artist }, songs };
            if (uri.AbsolutePath == $"/api/album/{NetEaseAlbum}" || numberedEndpoint) return new { code = 200, album };
            if (uri.Query.Contains("type=10", StringComparison.Ordinal))
            {
                string query = Uri.UnescapeDataString(uri.Query);
                if (creditedTitles && query.Contains("(feat.", StringComparison.Ordinal)
                    || Bilingual && !query.StartsWith("?s=" + NativeAlbum + "&", StringComparison.Ordinal)
                    || PublishedName && !query.StartsWith("?s=" + Album + "&", StringComparison.Ordinal))
                    return new { code = 200, result = new { albumCount = 0, albums = Array.Empty<object>() } };
                return new { code = 200, result = new { albumCount = 1, albums = new[] { album } } };
            }
            if (variant is "ep-catalog-suffix" or "conflicting-release-kinds")
                return new { code = 200, result = new { songs = Array.Empty<object>() } };
            return new { code = 200, result = new { songs } };
        }

        string SourceAnnotation(int index) => (index, variant) switch
        {
            (1, "wrong-version") => " (Demo)",
            (1, "conflicting-guest-credit") => " (feat. Other Fixture Singer)",
            _ => ""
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
