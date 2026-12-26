using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class NetEaseAnchoredAlbumTests
{
    const long AppleAlbumId = 93001, NetEaseAlbumId = 94001;
    const string Album = "Synthetic Album R6", Artist = "Synthetic Artist R6";
    const string Original = "[00:02]Fixture signal seven\n[00:38]Fixture signal eight\n[01:29]Fixture signal nine";
    const string Translation = "[00:02]信号甲\n[00:38]信号乙\n[01:29]信号丙";
    static Track TrackAt(int n) => new($"Synthetic Track {n}", Artist, Album, 122000 + 17000 * n);

    [Theory]
    [InlineData("accepted", true)]
    [InlineData("no manual anchor", false)]
    [InlineData("wrong anchor position", false)]
    [InlineData("wrong album artist", false)]
    [InlineData("wrong album count", false)]
    [InlineData("swapped tracks", false)]
    [InlineData("missing duration", false)]
    [InlineData("duration off", false)]
    [InlineData("missing disc", false)]
    [InlineData("different edition", false)]
    [InlineData("independent editions", true)]
    [InlineData("wrong secondary position", false)]
    public async Task FetchesOnlyVerifiedAlbumPosition(string variant, bool accepted)
    {
        var http = new Handler(NetEase);
        using var provider = new NetEaseTranslationProvider(http, TimeSpan.Zero, new Handler(Apple));
        var answer = await provider.LookupAnchoredAlbumAsync(TrackAt(2), ReadBinding, default);
        if (accepted)
        {
            Assert.NotNull(answer);
            Assert.Equal(variant == "independent editions" ? 95102L : 94102L, answer.Id);
            Assert.Equal(Translation, answer.Translated);
            var requests = http.Paths.Where(uri => uri.AbsolutePath == "/api/song/lyric").ToArray();
            Assert.Equal(variant == "independent editions" ? 2 : 1, requests.Length);
            Assert.Contains($"id={answer.Id}", requests.Last().Query);
            var provenance = answer.OriginalCandidate.RawJson;
            var binding = new LyricsBinding("1", "2", answer.Original, "NetEase album", false, 0, false, ProviderJson: provenance);
            Assert.True(LibraryPrefetcher.QualityOf(binding, TrackAt(2)));
        }
        else
        {
            Assert.Null(answer);
            Assert.DoesNotContain(http.Paths, uri => uri.AbsolutePath == "/api/song/lyric");
        }

        LyricsBinding? ReadBinding(Track local)
        {
            if (local == TrackAt(1) && variant != "no manual anchor") return Anchor(local, variant is "wrong anchor position" or "wrong secondary position" ? 94102 : 94101, NetEaseAlbumId);
            if (local == TrackAt(3) && variant is "independent editions" or "wrong secondary position")
                return Anchor(local, variant == "independent editions" ? 95103 : 95101, 95001);
            return null;
        }

        object Apple(Uri uri)
        {
            var header = new { wrapperType = "collection", collectionId = AppleAlbumId, artistId = 93002,
                collectionName = Album, artistName = Artist, trackCount = 3, releaseDate = "2020-01-15T00:00:00Z" };
            object Song(int i) => new { kind = "song", collectionId = AppleAlbumId, trackId = 93100 + i,
                discNumber = 1, trackNumber = i, collectionName = Album, trackName = TrackAt(i).Title,
                artistName = Artist, trackTimeMillis = TrackAt(i).DurationMs };
            return uri.AbsolutePath == "/search"
                ? new { results = new[] { Song(2) } }
                : new { results = new[] { (object)header, Song(1), Song(2), Song(3) } };
        }

        object NetEase(Uri uri)
        {
            if (variant == "independent editions" && uri.Query.Contains("id=94102"))
                return new { code = 200, lrc = new { lyric = "[00:00.00-1] 作词 : Composer A" } };
            if (uri.AbsolutePath == "/api/song/lyric")
                return new { code = 200, lrc = new { lyric = Original }, tlyric = new { lyric = Translation } };
            Assert.Contains("/album/", uri.AbsolutePath);
            var second = uri.AbsolutePath.EndsWith("/95001");
            var album = new { id = second ? 95001 : NetEaseAlbumId, name = variant == "different edition" ? Album + " Deluxe" : Album,
                size = variant == "wrong album count" ? 4 : 3,
                artist = new { id = 94002, name = variant == "wrong album artist" ? "Another artist" : Artist } };
            object Song(int i) => new { id = (second ? 95100 : 94100) + i, name = TrackAt(i).Title,
                no = variant == "swapped tracks" && i < 3 ? 3 - i : i,
                cd = i == 3 && variant == "missing disc" ? "" : "1",
                duration = i == 3 ? variant == "missing duration" ? null : TrackAt(i).DurationMs + (variant == "duration off" ? 3000 : 0) : TrackAt(i).DurationMs,
                artists = new[] { new { id = 94002, name = Artist } } };
            return new { code = 200, album, songs = new[] { Song(1), Song(2), Song(3) } };
        }
    }

    [Fact]
    public void ConfirmedCrossStorefrontReleaseEvidenceSurvivesCacheValidation()
    {
        var native = TrackAt(2) with { Title = "\u5408\u6210\u697d\u66f2", Album = "\u5408\u6210\u76e4" };
        var displayed = TrackAt(2) with { Title = "Gosei Gakkyoku", Album = "Goseiban" };
        var candidate = new TranslationCandidate(94102, native, Original, Translation,
            "https://music.163.com/#/song?id=94102") { CatalogAlbumId = NetEaseAlbumId };
        Assert.False(NetEaseTranslationProvider.RecordingMatches(displayed, candidate));
        var verified = candidate with
        {
            ReleaseEvidence = new(93011, 93112, NetEaseAlbumId, candidate.Id, 3, displayed, native, native)
            { ApplePublished = new(AppleAlbumId, 93102) }
        };
        Assert.True(NetEaseTranslationProvider.RecordingMatches(displayed, verified));
        var binding = new LyricsBinding("1", "2", Original, "NetEase album", false, 0, false,
            ProviderJson: verified.OriginalCandidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, displayed));
        Assert.False(LibraryPrefetcher.QualityOf(binding, displayed with { Title = "Unrelated synthetic title" }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, displayed with { DurationMs = displayed.DurationMs + 5000 }));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task AnchoredLookupUsesTheVerifiedNativeEdition(bool unrelatedRelease, bool wrongAnchor, bool succeeds)
    {
        const long nativeAlbumId = 93011;
        const string nativeAlbum = "\u5408\u6210\u30a2\u30eb\u30d0\u30e0 - " + Album;
        Track Native(int index) => TrackAt(index) with { Title = "\u5408\u6210\u697d\u66f2" + index,
            Album = unrelatedRelease ? "Another fixture album" : nativeAlbum };
        object Header(long id, string album) => new { wrapperType = "collection", collectionId = id, artistName = Artist,
            artistId = 93002L, collectionName = album, releaseDate = "2020-01-01", trackCount = 6 };
        object Song(long id, Track track, int pos) => new { kind = "song", collectionId = id, trackId = id * 100 + pos,
            trackName = track.Title, collectionName = track.Album, artistName = track.Artist, discNumber = 1,
            trackNumber = pos, trackTimeMillis = track.DurationMs };
        object Apple(Uri uri)
        {
            bool jp = uri.Query.Contains("country=jp", StringComparison.Ordinal);
            bool lookup = uri.AbsolutePath == "/lookup";
            bool album = uri.Query.Contains("entity=album", StringComparison.Ordinal);
            long id = jp ? nativeAlbumId : AppleAlbumId;
            IEnumerable<object> rows = Enumerable.Range(1, 6).Select(i => Song(id, jp ? Native(i) : TrackAt(i), i));
            if (jp && lookup && uri.Query.Contains($"id={AppleAlbumId}&", StringComparison.Ordinal)) rows = [];
            else if (jp && album) rows = [Header(id, Native(1).Album)];
            else if (lookup) rows = rows.Prepend(Header(id, jp ? Native(1).Album : Album));
            return new { results = rows };
        }
        var netEase = new Handler(uri => uri.AbsolutePath == "/api/song/lyric"
            ? new { code = 200, lrc = new { lyric = Original }, tlyric = new { lyric = Translation } }
            : (object)new { code = 200, album = new { id = NetEaseAlbumId, name = nativeAlbum, size = 6,
                artist = new { id = 94002, name = Artist } }, songs = Enumerable.Range(1, 6).Select(i => new
                {
                    id = 94100 + i, name = Native(i).Title, duration = Native(i).DurationMs, no = i, cd = "1",
                    artists = new[] { new { id = 94002, name = Artist } }
                }) });
        using var provider = new NetEaseTranslationProvider(netEase, TimeSpan.Zero, new Handler(Apple));
        var requested = TrackAt(2);
        var result = await provider.LookupAnchoredAlbumDetailedAsync(requested, track =>
            track == TrackAt(1) ? Anchor(track, wrongAnchor ? 94102 : 94101, NetEaseAlbumId) : null, default);
        Assert.False(result.TransientError);
        if (!succeeds)
        {
            Assert.Null(result.Candidate);
            Assert.DoesNotContain(netEase.Paths, uri => uri.AbsolutePath == "/api/song/lyric");
            return;
        }

        var lyric = Assert.IsType<TranslationCandidate>(result.Candidate);
        var proof = Assert.IsType<NetEaseReleaseEvidence>(lyric.ReleaseEvidence);
        Assert.Equal(nativeAlbumId, proof.AppleReleaseId);
        Assert.Equal(AppleAlbumId, proof.ApplePublished?.ReleaseId);
        Assert.Equal(94102L, lyric.Id);
        var binding = new LyricsBinding("1", "2", Original, "NetEase album", false, 0, false,
            ProviderJson: lyric.OriginalCandidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, requested));
        var parser = new LrcParser();
        var parsed = parser.Parse(Original);
        Assert.NotNull(TranslationAlignment.Align(parsed, parser.Parse(lyric.Original),
            parser.Parse(lyric.Translated), "Fixture provider", lyric.SourceUrl));
    }

    static LyricsBinding Anchor(Track track, long songId, long albumId)
        => new("manual", "track", Original, "NetEase", true, 0, false,
            ProviderJson: JsonSerializer.Serialize(new NetEaseOriginal("NetEase", songId, track, Original,
                "https://music.163.com/#/song?id=" + songId, CatalogAlbumId: albumId)));

    sealed class Handler(Func<Uri, object> respond) : HttpMessageHandler
    {
        internal List<Uri> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(respond(uri))) });
        }
    }
}
