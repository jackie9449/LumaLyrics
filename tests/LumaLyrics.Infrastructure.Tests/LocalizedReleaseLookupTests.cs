using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class LocalizedReleaseLookupTests
{
    const long AppleAlbumId=600001,AppleSongId=601001,SourceAlbumId=710001,SourceSongId=711001;
    static readonly Track[] Published=[new("Kaze No Josho","Sora Choir","Yume No Izumi",180400),
        new("Hoshi No Yakusoku","Sora Choir","Yume No Izumi",203200)];
    static readonly Track[] Japanese=[new("風の序章","そら合唱団","夢の泉",180400),
        new("星の約束","そら合唱団","夢の泉",203200)];
    static readonly Track[] Source=[Japanese[0] with{Artist="Aki",DurationMs=180440},
        Japanese[1] with{Artist="Aoi & Nene",DurationMs=203240}];
    static readonly Track[] MultiPublished=[..Published,new("Nami No Hikari","Sora Choir","Yume No Izumi",190400)];
    static readonly Track[] MultiJapanese=[..Japanese,new("波の光","そら合唱団","夢の泉",190400)];
    static readonly Track[] MultiSource=[..Source,MultiJapanese[^1] with{Artist="Aki & Nene",DurationMs=190440}];
    static readonly Track[] SectionPublished=[..MultiPublished,new("Tsuki No Uta","Sora Choir","Yume No Izumi",180800),
        new("Mori No Asa","Sora Choir","Yume No Izumi",221000),new("Minato No Yume","Sora Choir","Yume No Izumi",201000)];
    static readonly Track[] SectionJapanese=[..MultiJapanese,new("月の歌","そら合唱団","夢の泉",180800),
        new("森の朝","そら合唱団","夢の泉",221000),new("港の夢","そら合唱団","夢の泉",201000)];
    static readonly Track[] SectionSource=SectionJapanese.Select(track=>track with{Artist="Aki",DurationMs=track.DurationMs+40}).ToArray();
    const string Original="[00:04]静かな窓にひかりが差す\n[01:20]空を見上げて歩き出す\n[02:25]あたらしい風が吹く";
    const string Chinese="[00:04]光照进安静的窗\n[01:20]抬头望着天空启程\n[02:25]一阵新风吹来";
    static readonly Track[] WeezerPublished = [new("Beach Boys", "Weezer", "Pacific Daydream", 231000),
        new("Feels Like Summer", "Weezer", "Pacific Daydream", 195000)];
    static readonly Track[] WeezerLocalized = WeezerPublished.Select(track => track with { Artist = "ウィーザー" }).ToArray();

    [Fact]
    public async Task KatakanaPlaybackFindsPublishedLrclibArtistAndRoundTripsItsEvidence()
    {
        var track = WeezerLocalized[0];
        var published = WeezerPublished[0];
        var requests = new List<string>();
        const long id = 81922;
        var primary = new LrclibProvider(new Handler((uri, _) =>
        {
            string query = Uri.UnescapeDataString(uri.PathAndQuery);
            requests.Add(query);
            if (query == "/api/get?track_name=Beach Boys&artist_name=Weezer&album_name=Pacific Daydream&duration=231")
                return Task.FromResult(Json(new { id, trackName = published.Title, artistName = published.Artist,
                    albumName = published.Album, duration = 231, syncedLyrics = Original, instrumental = false }));
            Assert.DoesNotContain("Weezer", query);
            return Task.FromResult(uri.AbsolutePath == "/api/get" ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(Array.Empty<object>()));
        }), minimumInterval: TimeSpan.Zero);
        var fixture = new Fixture(keywordHit: false) { CatalogPublished = WeezerPublished, CatalogLocalized = WeezerLocalized };
        using var provider = fixture.Provider(primary: primary);

        var result = await provider.CompleteLookupAsync(track, null, default);
        var selected = Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(track, result)).Candidate;
        Assert.Equal(published, selected.Track);
        Assert.Equal(new CatalogRecordingMatch("LRCLIB", id, published, published, track), selected.CatalogMatch);
        Assert.Single(requests, query => query.Contains("artist_name=Weezer", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(selected.RawJson);
        var restored = LrclibProvider.Parse(json.RootElement);
        Assert.Equal(selected, restored);
        Assert.True(restored.CatalogMatch!.Confirms(track, restored));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KatakanaPlaybackConfirmsNetEaseAlbumAndTranslationEvenWithRepeatedPosition(bool repeatedPosition)
    {
        var track = WeezerLocalized[0];
        var fixture = new Fixture(repeatedPosition ? "repeated-position" : "", keywordHit: false)
        {
            CatalogPublished = WeezerPublished, CatalogLocalized = WeezerLocalized, CatalogSource = WeezerPublished,
            RequiresPublishedArtistSearch = true
        };
        using var provider = fixture.Provider();
        var result = await provider.CompleteLookupAsync(track, null, default);
        var selected = Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(track, result)).Candidate;
        Assert.Equal(SourceSongId, selected.Id);
        Assert.Equal(Original, selected.SyncedLyrics);
        Assert.Equal(new[] { "Pacific Daydream", "Pacific Daydream ウィーザー", "Pacific Daydream Weezer" },
            fixture.NetEaseRequests.Where(path => path.Contains("type=10", StringComparison.Ordinal))
                .Select(path => Uri.UnescapeDataString(path.Split('=', 2)[1].Split('&')[0])));

        string root = Path.Combine(Path.GetTempPath(), "Luma-PublishedArtist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using (var repo = new LyricsRepository(Path.Combine(root, "lyrics.db")))
                repo.Save(track, selected.Content, selected.SourceLabel, manual: false, providerJson: selected.RawJson);
            var translated = await new TranslationWorkflow(root, provider).PrepareAsync(track, true, false, default, result.TranslationCandidates);
            Assert.Equal(TranslationLookupState.Found, translated.Lookup.State);
            using var translations = new TranslationRepository(root, readOnly: true);
            var translation = translations.Find(track, new LrcParser().Parse(Original));
            Assert.NotNull(translation);
            Assert.Equal("光照进安静的窗", translation.TextAt(0));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("apple-multiple-albums", true, 3)]
    [InlineData("apple-multiple-exact", false, 1)]
    [InlineData("apple-artist-id", false, 3)]
    [InlineData("apple-album-id", false, 3)]
    [InlineData("apple-disc", false, 3)]
    [InlineData("apple-number", false, 3)]
    [InlineData("apple-duration", false, 3)]
    [InlineData("apple-version", false, 3)]
    public async Task AsciiAlbumAnchorRequiresAVerifiedJapaneseStorefront(string change, bool verified, int requests)
    {
        var fixture=new Fixture(change);
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Equal(verified,AutomaticLyricsMatcher.Select(Published[0],result) is not null);
        Assert.Equal(requests,fixture.AppleRequests.Count);
        Assert.EndsWith("entity=song&limit=24&country=us",fixture.AppleRequests[0]);
        if(requests==3)
            Assert.Equal(new[]{$"/lookup?id={AppleAlbumId}&entity=song&limit=200&country=us",
                $"/lookup?id={AppleAlbumId}&entity=song&limit=200&country=jp&lang=ja_jp"},fixture.AppleRequests.Skip(1));
    }

    [Theory]
    [InlineData(-7, "", true)]
    [InlineData(7, "", true)]
    [InlineData(8, "", false)]
    [InlineData(7, "positions", false)]
    [InlineData(7, "duration", false)]
    [InlineData(7, "version", false)]
    [InlineData(7, "off-vocal", false)]
    public async Task IssueDatesMayDifferOnlyWhenTheCompleteSequenceMatches(int days, string change, bool verified)
    {
        var fixture=new Fixture(change, issueShift:days);
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Equal(verified,AutomaticLyricsMatcher.Select(Published[0],result) is not null);
        if(!verified)Assert.DoesNotContain(fixture.NetEaseRequests,path=>path.StartsWith("/api/song/lyric?",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", LyricsCatalogStatus.MatchedWithoutLyrics, 2000, false)]
    [InlineData("wrong-source-album", LyricsCatalogStatus.Unconfirmed, 2000, true)]
    [InlineData("ordinary", LyricsCatalogStatus.MatchedWithoutLyrics, 1000, false)]
    public async Task VerifiedAppleReleaseUpgradesRomanizedStaticLyricsThroughLrclib(string change,
        LyricsCatalogStatus status,int delta,bool search)
    {
        var track=Published[0];
        var localized=Japanese[0];
        var source=localized with{DurationMs=localized.DurationMs+delta,
            Album=delta==1000?"Fixture Alternate Album":localized.Album};
        var fixture=new Fixture(change,lyric:"");
        var requests=new List<Uri>();
        const long id=81921;
        object LrclibRow(Track row,bool timed)=>new { id,trackName=row.Title,artistName=row.Artist,albumName=row.Album,
            duration=row.DurationMs/1000,syncedLyrics=timed?Original:null,plainLyrics=timed?null:"Fixture static fallback line",
            instrumental=false };
        var primary=new LrclibProvider(new Handler((uri,token)=>
        {
            requests.Add(uri);
            var query=Uri.UnescapeDataString(uri.Query);
            bool native=query.Contains(localized.Title,StringComparison.Ordinal);
            if(uri.AbsolutePath=="/api/get")
            {
                if(!native)return Task.FromResult(Json(LrclibRow(track,false)));
                Assert.Contains("artist_name="+localized.Artist,query);
                Assert.Contains("album_name="+localized.Album,query);
                Assert.Contains("duration=180.4",query);
                return Task.FromResult(Json(LrclibRow(search?source with{Album="Fixture Wrong Album"}:source,true)));
            }
            return Task.FromResult(Json(native?new[]{LrclibRow(source,true)}:Array.Empty<object>()));
        }),minimumInterval:TimeSpan.Zero);
        using var provider=fixture.Provider(primary:primary);
        var result=await provider.CompleteLookupAsync(track,null,default);
        Assert.Equal(status,result.CatalogStatus);
        Assert.Empty(result.TranslationCandidates!);
        Assert.Equal(search?4:3,requests.Count);
        var selected=Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(track,result)).Candidate;
        Assert.Equal(source,selected.Track);
        Assert.Equal(new CatalogRecordingMatch("LRCLIB",id,source,track,localized),selected.CatalogMatch);
        Assert.Equal(3,fixture.AppleRequests.Count);
        if(change=="wrong-source-album")Assert.DoesNotContain(fixture.NetEaseRequests,path=>path.StartsWith("/api/song/lyric?",StringComparison.Ordinal));

        var binding=new LyricsBinding("fixture-binding","fixture-track",selected.Content,selected.SourceLabel,false,0,false,
            ProviderJson:selected.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding,track));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{Title="Fixture Different Song"}));
        var payload=JsonNode.Parse(selected.RawJson)!.AsObject();
        var proof=payload["lumaCatalogMatch"]!["Localized"]!;
        foreach(var property in new[]{"Title","Artist","Album","DurationMs"})
        {
            var original=proof[property]!.DeepClone();
            proof[property]=property=="DurationMs"?JsonValue.Create(localized.DurationMs+1):JsonValue.Create("Fixture Tamper");
            Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=payload.ToJsonString()},track));
            proof[property]=original;
        }
        payload["duration"]=source.DurationMs/1000-0.001;
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=payload.ToJsonString()},track));
    }

    [Theory]
    [InlineData("title")]
    [InlineData("artist")]
    [InlineData("duration")]
    [InlineData("version")]
    [InlineData("off-vocal")]
    public async Task LocalizedLrclibLookupRejectsConflictingRecordingMetadata(string change)
    {
        var localized=Japanese[0];
        var source=change switch
        {
            "title"=>localized with{Title="架空の別試験曲"},
            "artist"=>localized with{Artist="Fixture Different Singer"},
            "duration"=>localized with{DurationMs=localized.DurationMs+2001},
            "off-vocal"=>localized with{Album=localized.Album+" (Off Vocal)"},
            _=>localized with{Album=localized.Album+" (Live)"}
        };
        var row=new {id=81921,trackName=source.Title,artistName=source.Artist,albumName=source.Album,
            duration=source.DurationMs/1000,syncedLyrics=Original,instrumental=false };
        using var primary=new LrclibProvider(new Handler((uri,token)=>Task.FromResult(
            Json(uri.AbsolutePath=="/api/get"?row:new[]{row}))),minimumInterval:TimeSpan.Zero);
        Assert.Empty(await primary.LookupLocalizedAsync(Published[0],Published[0],localized,default));
    }

    [Fact]
    public async Task AsciiWesternAlbumNameAloneDoesNotTriggerAppleLookups()
    {
        var fixture=new Fixture { NetEaseOverride=uri=>Json(new {code=200,result=new {songs=new[]{new {id=81000,
            name="Fixture Different Track",artists=new[]{new {name="Fixture West Group"}},duration=180000,
            album=new {id=81001,name="Fixture West Record"}}}}}) };
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(new("Fixture West Track","Fixture West Group","Fixture West Record",180000),default);
        Assert.Empty(result);
        Assert.Empty(fixture.AppleRequests);
    }

    [Fact]
    public async Task MultipleShortRomajiFieldsCanCueAppleWithoutNetEaseHits()
    {
        var fixture=new Fixture(keywordHit:false);
        using var provider=fixture.Provider();
        Assert.Empty(await provider.LookupAsync(new("Fuku","Runa","Nami",180000),default));
        Assert.StartsWith("/search?term=Fuku%20Runa",fixture.AppleRequests[0]);
        Assert.DoesNotContain(fixture.AppleRequests,path=>path.Contains("country=tw",StringComparison.Ordinal));
    }

    [Fact]
    public async Task AlbumEvidenceResolvesLocalNamesAndDifferentVocalCreditsAndIsReused()
    {
        var fixture=new Fixture();
        using var provider=fixture.Provider();
        var track=Published[0];
        var session=track with{Artist=track.Artist+" — "+track.Album,Album="",DurationMs=180000};
        // Concurrent songs in the same release share a single set of catalogue requests.
        var both=await Task.WhenAll(provider.CompleteLookupAsync(session,null,default),
            provider.CompleteLookupAsync(Published[1],null,default));
        var result=both[0];
        var selected=Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(session,result));
        Assert.Equal(SourceSongId,selected.Candidate.Id);
        Assert.Equal(Source[0],selected.Candidate.Track);
        Assert.Contains("发行曲目已核对",MatchRules.Score(track,selected.Candidate).Reason);
        Assert.Equal(SourceSongId+1,AutomaticLyricsMatcher.Select(Published[1],both[1])?.Candidate.Id);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Japanese[0],result)?.Candidate.Id);
        Assert.Null(AutomaticLyricsMatcher.Select(track with{Title=track.Title+" (Live)"},result));
        Assert.Null(AutomaticLyricsMatcher.Select(track with{Artist="Different group"},result));
        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.Single(fixture.NetEaseRequests,path=>path.Equals($"/api/album/{SourceAlbumId}",StringComparison.Ordinal));
        Assert.Equal(2,fixture.NetEaseRequests.Count(path=>path.StartsWith("/api/song/lyric?",StringComparison.Ordinal)));

        string root=Path.Combine(Path.GetTempPath(),"LumaCatalogue-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var database=Path.Combine(root,"lyrics.db");
            using(var repo=new LyricsRepository(database))
                repo.Save(track,selected.Candidate.Content,selected.Candidate.SourceLabel,false,providerJson:selected.Candidate.RawJson);
            using(var repo=new LyricsRepository(database,true))
            {
                var saved=Assert.IsType<LyricsBinding>(repo.FindReadOnly(track));
                Assert.True(LibraryPrefetcher.QualityOf(saved,track));
                var raw=Assert.IsType<NetEaseOriginal>(JsonSerializer.Deserialize<NetEaseOriginal>(saved.ProviderJson!));
                var proof=Assert.IsType<NetEaseReleaseEvidence>(raw.ReleaseEvidence);
                Assert.Equal(AppleAlbumId,proof.AppleReleaseId);
                Assert.Equal(AppleSongId,proof.AppleSongId);
                Assert.False(LibraryPrefetcher.QualityOf(saved with
                {
                    ProviderJson=JsonSerializer.Serialize(raw with{ReleaseEvidence=proof with{SourceAlbumId=888}})
                },track));
            }
            var translated=await new TranslationWorkflow(root,provider).PrepareAsync(track,true,false,default,result.TranslationCandidates);
            Assert.Equal(TranslationLookupState.Found,translated.Lookup.State);
            using var translations=new TranslationRepository(root,true);
            Assert.Equal(TranslationAlignment.Hash(Original),translations.Find(track,new LrcParser().Parse(Original))?.SourceHash);
            Assert.Equal(3,fixture.AppleRequests.Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }

    [Theory]
    [InlineData("album-id")]
    [InlineData("album-artist")]
    [InlineData("positions")]
    [InlineData("extra-track")]
    [InlineData("duration")]
    [InlineData("version")]
    [InlineData("other-issue-date")]
    [InlineData("ambiguous")]
    [InlineData("apple-id")]
    [InlineData("apple-incomplete")]
    [InlineData("missing-title-credit")]
    [InlineData("single-different-artist")]
    public async Task UnconfirmedReleaseRemainsManual(string change)
    {
        var fixture=new Fixture(change);
        using var provider=fixture.Provider();
        var automatic=await provider.LookupAsync(Published[0],default);
        Assert.Empty(automatic);
        Assert.Equal("来源返回了曲目，但未能确认相同录音",LyricsLookupDiagnosis.Describe(Published[0],automatic));
        Assert.DoesNotContain(fixture.NetEaseRequests,path=>path.StartsWith("/api/song/lyric?",StringComparison.Ordinal));
        var manual=Assert.Single(await provider.SearchManualAsync(Published[0],default));
        Assert.Null(manual.CatalogMatch);
        Assert.False(AutomaticLyricsMatcher.Decide(Published[0],manual).Accepted);
    }

    [Fact]
    public async Task ManualSearchUsesReleaseWhenKeywordsReturnNoResults()
    {
        var fixture=new Fixture("album-search",keywordHit:false);
        using var provider=fixture.Provider();
        var candidate=Assert.Single(await provider.SearchManualAsync(Published[0],default));
        Assert.Equal(SourceSongId,candidate.Id);
        Assert.True(AutomaticLyricsMatcher.Decide(Published[0],candidate).Accepted);
        Assert.Contains(fixture.AppleRequests,path=>path.Contains("entity=album",StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommonReleaseTitleIsRefinedWithThePublishedArtist()
    {
        var fixture=new Fixture("common-title");
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],result)?.Candidate.Id);
        Assert.Equal(2,fixture.NetEaseRequests.Count(path=>path.Contains("type=10",StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(-462)]
    [InlineData(200)]
    public async Task V1AlbumDetailConfirmsLocalizedReleaseWhenPrimaryHasNoSongs(int primaryCode)
    {
        var fixture=new Fixture(primaryAlbumCode:primaryCode);
        using var provider=fixture.Provider();

        for(int i=0;i<Published.Length;i++)
        {
            var result=await provider.LookupAsync(Published[i],default);
            var selected=Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(Published[i],result));
            Assert.Equal(SourceSongId+i,selected.Candidate.Id);
            Assert.Equal(Source[i],selected.Candidate.Track);
            Assert.NotNull(selected.Candidate.CatalogMatch);
        }

        Assert.Equal(new[]{$"/api/album/{SourceAlbumId}",$"/api/v1/album/{SourceAlbumId}"},
            fixture.NetEaseRequests.Where(path=>path.Contains("/album/",StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("positions", false)]
    [InlineData("reference-duration", false)]
    [InlineData("off-vocal", false)]
    [InlineData("disc-conflict", false)]
    [InlineData("disc-missing", false)]
    public async Task FlattenedV1ReleaseNeedsAnExactNumberedSequence(string change, bool expected)
    {
        var fixture = new Fixture(change, primaryAlbumCode: -462, issueShift: 60, multiDisc: true);
        using var provider = fixture.Provider();
        var track = MultiPublished[^1];
        var result = await provider.LookupAsync(track, default);
        var choice = AutomaticLyricsMatcher.Select(track, result);
        Assert.Equal(expected, choice is not null);
        if (!expected)
        {
            Assert.DoesNotContain(fixture.NetEaseRequests, path => path.StartsWith("/api/song/lyric?", StringComparison.Ordinal));
            return;
        }

        Assert.Equal(SourceSongId + 2, choice!.Candidate.Id);
        Assert.Equal(MultiSource[^1], choice.Candidate.Track);
        var cached = await provider.LookupAsync(Published[0], default);
        Assert.Equal(SourceSongId, AutomaticLyricsMatcher.Select(Published[0], cached)?.Candidate.Id);
        Assert.Single(fixture.NetEaseRequests, path => path == $"/api/v1/album/{SourceAlbumId}");
    }

    [Theory]
    [InlineData("", 0, true, 0)]
    [InlineData("section-break", 0, false, 0)]
    [InlineData("off-vocal", 0, false, 0)]
    [InlineData("", 8, false, 0)]
    [InlineData("", 3, false, 3)]
    [InlineData("", 1, false, 4)]
    public async Task AnExactRecordingSectionSurvivesOtherEdits(string change, int issueShift, bool expected, int index)
    {
        var fixture = new Fixture(change, primaryAlbumCode: -462, issueShift: issueShift, sectionDurations: true);
        using var provider = fixture.Provider();
        var track = SectionPublished[index];
        var result = await provider.LookupAsync(track, default);
        var selected = AutomaticLyricsMatcher.Select(track, result)?.Candidate;
        if (!expected)
        {
            Assert.Null(selected);
            Assert.DoesNotContain(fixture.NetEaseRequests, path => path.StartsWith("/api/song/lyric?", StringComparison.Ordinal));
            return;
        }

        Assert.NotNull(selected);
        Assert.Equal(SourceSongId + index, selected.Id);
        var binding = new LyricsBinding("fixture-binding","fixture-track",selected.Content,selected.SourceLabel,
            false,0,false,ProviderJson:selected.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("hash", false)]
    [InlineData("trial", false)]
    [InlineData("duration", false)]
    [InlineData("absent", false)]
    public async Task VerifiedReleaseCanUseAnIdenticalAudioFile(string difference, bool accepted)
    {
        const long alternateId = SourceSongId + 900, alternateAlbum = SourceAlbumId + 900;
        const string digest = "fedcba9865432101fedcba9865432101";
        var fixture = new Fixture(lyric: "", keywordHit: false);
        fixture.NetEaseOverride = uri =>
        {
            var query = Uri.UnescapeDataString(uri.Query);
            if (uri.AbsolutePath == "/api/search/get" && query.Contains("type=1&", StringComparison.Ordinal)
                && query.Contains(Source[0].Title, StringComparison.Ordinal))
                return Json(new { code = 200, result = new { songs = new[]
                {
                    new { id = alternateId, name = Source[0].Title, artists = new[] { new { name = Source[0].Artist } },
                        album = new { id = alternateAlbum, name = "Fixture Original Release" }, duration = Source[0].DurationMs }
                } } });
            if (uri.AbsolutePath == "/api/song/enhance/player/url")
                return Json(new { code = 200, data = new[]
                {
                    new { id = SourceSongId, code = 200, type = "mp3", br = 320000, size = 7654321L,
                        time = 180440, md5 = (string?)digest, freeTrialInfo = (object?)null },
                    new { id = alternateId, code = 200, type = "mp3", br = 320000, size = 7654321L,
                        time = difference == "duration" ? 179940 : 180440,
                        md5 = difference == "hash" ? new string('a', 32) : difference == "absent" ? null : digest,
                        freeTrialInfo = (object?)(difference == "trial" ? new { start = 10, end = 40 } : null) }
                } });
            if (uri.AbsolutePath == "/api/song/lyric" && query.Contains($"id={alternateId}&", StringComparison.Ordinal))
                return Json(new { code = 200, lrc = new { lyric = Original } });
            return null;
        };
        using var provider = fixture.Provider();
        var track = Published[0];
        var selected = AutomaticLyricsMatcher.Select(track, await provider.LookupAsync(track, default))?.Candidate;
        Assert.Single(fixture.NetEaseRequests, path => path.StartsWith("/api/song/enhance/player/url?", StringComparison.Ordinal));
        if (!accepted)
        {
            Assert.Null(selected);
            Assert.DoesNotContain(fixture.NetEaseRequests, path => path.StartsWith($"/api/song/lyric?id={alternateId}&", StringComparison.Ordinal));
            return;
        }

        Assert.NotNull(selected);
        Assert.Equal(alternateId, selected.Id);
        var binding = new LyricsBinding("fixture-binding", "fixture-track", selected.Content, selected.SourceLabel,
            false, 0, false, ProviderJson: selected.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding, track));
        var raw = JsonNode.Parse(selected.RawJson)!.AsObject();
        raw["SameAudioEvidence"]!["SourceFile"]!["Md5"] = new string('a', 32);
        Assert.False(LibraryPrefetcher.QualityOf(binding with { ProviderJson = raw.ToJsonString() }, track));
    }

    [Theory]
    [InlineData(" - EP")]
    [InlineData(" - Single")]
    [InlineData(" – EP")]
    [InlineData(" — Single")]
    public async Task AppleAlbumSearchOmitsTheReleaseSuffix(string suffix)
    {
        var fixture=new Fixture("album-search",keywordHit:false);
        using var provider=fixture.Provider();
        var track=Published[0] with{Album=Published[0].Album+suffix};

        var result=await provider.LookupAsync(track,default);

        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(track,result)?.Candidate.Id);
        var search=Assert.Single(fixture.AppleRequests,path=>path.Contains("entity=album",StringComparison.Ordinal));
        Assert.Equal($"/search?term={Published[0].Album} {track.Artist}&media=music&entity=album&limit=24&country=us",
            Uri.UnescapeDataString(search));
    }

    [Fact]
    public async Task LocalizedUsLookupUsesTheVerifiedSearchNamesForCachedTracks()
    {
        var fixture=new Fixture("localized-us-lookup");
        using var provider=fixture.Provider();
        var anchor=Published[0] with{Album=Published[0].Album+" - EP"};

        foreach(var (track,index) in new[]{(anchor,0),(anchor,0),(Published[0],0),(Published[1],1),(Japanese[1],1)})
        {
            var result=await provider.LookupAsync(track,default);
            var selected=Assert.IsType<AutomaticLyricsChoice>(AutomaticLyricsMatcher.Select(track,result));
            Assert.Equal(SourceSongId+index,selected.Candidate.Id);
            var match=Assert.IsType<CatalogRecordingMatch>(selected.Candidate.CatalogMatch);
            Assert.Equal(Published[index],match.PublishedTrack);
        }

        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.Single(fixture.NetEaseRequests,path=>path.Contains("type=10",StringComparison.Ordinal));
    }

    [Fact]
    public async Task LocalizedUsLookupCannotUseAnAnchorFromADifferentDisc()
    {
        var fixture=new Fixture("localized-us-lookup-other-disc");
        using var provider=fixture.Provider();

        Assert.Empty(await provider.LookupAsync(Published[0],default));

        Assert.DoesNotContain(fixture.NetEaseRequests,path=>path.Contains("type=10",StringComparison.Ordinal));
    }

    [Fact]
    public async Task OverLimitAlbumSearchRefinesTheUnsuffixedTitleAndChecksTheRefinedPage()
    {
        var fixture=new Fixture("over-limit-refined");
        using var provider=fixture.Provider();

        var result=await provider.LookupAsync(Published[0],default);

        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],result)?.Candidate.Id);
        var album=Japanese[0].Album;
        Assert.Equal(new[]
        {
            $"/api/search/get?s={album}&type=10&limit=24",
            $"/api/search/get?s={album} {Japanese[0].Artist}&type=10&limit=24"
        },fixture.NetEaseRequests.Where(path=>path.Contains("type=10",StringComparison.Ordinal)).Select(Uri.UnescapeDataString));
        Assert.Equal($"/api/album/{SourceAlbumId}",
            Assert.Single(fixture.NetEaseRequests,path=>path.StartsWith("/api/album/",StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AnExplicitGuestCreditCanBeInEitherTheSongTitleOrTheCredits()
    {
        var fixture=new Fixture("title-credit");
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],result)?.Candidate.Id);
    }

    [Fact]
    public async Task NeighbouringTrackCanCorroborateAnEditionWithoutPassingItsOwnDurationGate()
    {
        var fixture=new Fixture("reference-duration");
        using var provider=fixture.Provider();
        var first=await provider.LookupAsync(Published[0],default);
        var second=await provider.LookupAsync(Published[1],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],first)?.Candidate.Id);
        Assert.Empty(second);
        Assert.Equal(3,fixture.AppleRequests.Count);
    }

    [Theory]
    [InlineData("", "已找到对应曲目，但来源未提供原词")]
    [InlineData("[00:00.00-1]Composer credit", "歌词时间标签无效，需手动确认")]
    public async Task VerifiedReleaseDoesNotOverrideLyricsChecks(string lyrics,string reason)
    {
        using var provider=new Fixture(lyric:lyrics,keywordHit:false).Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Null(AutomaticLyricsMatcher.Select(Published[0],result));
        Assert.Null(AutomaticLyricsMatcher.SelectStatic(Published[0],result));
        Assert.Equal(reason,LyricsLookupDiagnosis.Describe(Published[0],result));
    }

    [Fact]
    public async Task OrdinaryMatchDoesNotQueryAppleCatalogue()
    {
        var fixture=new Fixture("ordinary");
        using var provider=fixture.Provider();
        var result=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],result)?.Candidate.Id);
        Assert.Empty(fixture.AppleRequests);
    }

    [Fact]
    public async Task FailedCatalogueRequestCanBeRetried()
    {
        var fixture=new Fixture(){AppleUnavailable=true};
        using var provider=fixture.Provider();
        var unconfirmed=await provider.LookupAsync(Published[0],default);
        Assert.Empty(unconfirmed);
        Assert.True(LyricsLookupDiagnosis.Unavailable(unconfirmed));
        Assert.Single(fixture.AppleRequests);

        fixture.AppleUnavailable=false;
        var recovered=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],recovered)?.Candidate.Id);
        Assert.Equal(4,fixture.AppleRequests.Count);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("rate limit")]
    [InlineData("invalid JSON")]
    public async Task AppleFailuresDoNotBecomeCachedMisses(string failure)
    {
        var fixture=new Fixture
        {
            AppleOverride=_=>failure switch
            {
                "timeout"=>throw new TaskCanceledException("Simulated Apple catalogue timeout."),
                "rate limit"=>new(HttpStatusCode.TooManyRequests){Headers={RetryAfter=new(TimeSpan.Zero)}},
                _=>new(HttpStatusCode.OK){Content=new StringContent("{")}
            }
        };
        using var provider=fixture.Provider();
        var unavailable=await provider.LookupAsync(Published[0],default);
        Assert.Empty(unavailable);
        Assert.True(LyricsLookupDiagnosis.Unavailable(unavailable));
        Assert.Single(fixture.AppleRequests);

        fixture.AppleOverride=null;
        var recovered=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],recovered)?.Candidate.Id);
        Assert.Equal(4,fixture.AppleRequests.Count);
    }

    [Fact]
    public async Task AppleCleanMissIsRememberedForTheExactDurationAndCanBeCleared()
    {
        var fixture=new Fixture{AppleOverride=_=>Json(new{results=Array.Empty<object>()})};
        using var provider=fixture.Provider();
        var miss=await provider.LookupAsync(Published[0],default);
        Assert.Empty(miss);
        Assert.False(LyricsLookupDiagnosis.Unavailable(miss));
        Assert.Equal(2,fixture.AppleRequests.Count);
        Assert.Empty(await provider.LookupAsync(Published[0],default));
        Assert.Equal(2,fixture.AppleRequests.Count);

        Assert.Empty(await provider.LookupAsync(Published[0] with{DurationMs=180401},default));
        Assert.Equal(4,fixture.AppleRequests.Count);

        fixture.AppleOverride=null;
        provider.ClearSessionCache();
        var recovered=await provider.LookupAsync(Published[0],default);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],recovered)?.Candidate.Id);
        Assert.Equal(7,fixture.AppleRequests.Count);
    }

    [Fact]
    public async Task NetEaseTimeoutLeavesAppleReleaseAvailableForRetryAndForLocalizedAliases()
    {
        var fixture=new Fixture
        {
            NetEaseOverride=uri=>uri.Query.Contains("type=10",StringComparison.Ordinal)
                ?throw new TaskCanceledException("Simulated NetEase release search timeout."):null
        };
        using var provider=fixture.Provider();
        var unavailable=await provider.LookupAsync(Published[0],default);
        Assert.Empty(unavailable);
        Assert.True(LyricsLookupDiagnosis.Unavailable(unavailable));
        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.DoesNotContain(fixture.NetEaseRequests,path=>path.StartsWith("/api/album/",StringComparison.Ordinal));

        fixture.NetEaseOverride=null;
        var recovered=await provider.LookupAsync(Japanese[1],default);
        Assert.Equal(SourceSongId+1,AutomaticLyricsMatcher.Select(Japanese[1],recovered)?.Candidate.Id);
        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],await provider.LookupAsync(Published[0],default))?.Candidate.Id);
        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.Single(fixture.NetEaseRequests,path=>path.Equals($"/api/album/{SourceAlbumId}",StringComparison.Ordinal));

        provider.ClearSessionCache();
        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],await provider.LookupAsync(Published[0],default))?.Candidate.Id);
        Assert.Equal(6,fixture.AppleRequests.Count);
        Assert.Equal(2,fixture.NetEaseRequests.Count(path=>path.Equals($"/api/album/{SourceAlbumId}",StringComparison.Ordinal)));
    }

    [Fact]
    public async Task NetEaseStageHasItsOwnBudgetAfterSlowAppleSearch()
    {
        var fixture=new Fixture();
        using var provider=fixture.Provider(appleSearchDelay:TimeSpan.FromSeconds(7),netEaseReleaseSearchDelay:TimeSpan.FromSeconds(15));
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(40));

        var result=await provider.LookupAsync(Published[0],cancel.Token);

        Assert.Equal(SourceSongId,AutomaticLyricsMatcher.Select(Published[0],result)?.Candidate.Id);
        Assert.Equal(3,fixture.AppleRequests.Count);
        Assert.Single(fixture.NetEaseRequests,path=>path.Equals($"/api/album/{SourceAlbumId}",StringComparison.Ordinal));
    }

    [Fact]
    public async Task TrackMissingFromTheCachedAppleEditionCanStillSearchItsOwnRelease()
    {
        var fixture=new Fixture();
        using var provider=fixture.Provider();
        Assert.Single(await provider.LookupAsync(Published[0],default));
        Assert.Equal(3,fixture.AppleRequests.Count);

        var bonus=Published[0] with{Title="Additional Recording"};
        Assert.Empty(await provider.LookupAsync(bonus,default));
        Assert.Contains(fixture.AppleRequests.Skip(3),path=>Uri.UnescapeDataString(path).Contains(bonus.Title,StringComparison.Ordinal));
        Assert.Single(fixture.NetEaseRequests,path=>path.Equals($"/api/album/{SourceAlbumId}",StringComparison.Ordinal));
    }

    [Fact]
    public async Task CatalogueFailurePreservesManualSuggestions()
    {
        var fixture=new Fixture(){AppleUnavailable=true};
        using var provider=fixture.Provider();
        var results=await provider.SearchManualAsync(Published[0],default);
        Assert.True(LyricsLookupDiagnosis.Unavailable(results));
        var candidate=Assert.Single(results);
        Assert.Equal(SourceSongId,candidate.Id);
        Assert.Null(candidate.CatalogMatch);
    }

    [Fact]
    public async Task CallerCanCancelInFlightCatalogueLookup()
    {
        var began=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture=new Fixture();
        using var provider=fixture.Provider(new Handler(async (_,token)=>
        {
            began.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan,token);
            throw new InvalidOperationException("Request should be cancelled.");
        }));
        using var cancel=new CancellationTokenSource();
        var lookup=provider.LookupAsync(Published[0],cancel.Token);
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await lookup);
    }

    [Fact]
    public void EarlierAlbumCacheRemainsReadableOffline()
    {
        var track=new Track("Fixture offline track","Fixture lead","Fixture offline album",180400);
        var source=track with{Artist="Fixture lead & Fixture guest",DurationMs=180438};
        var payload=new NetEaseOriginal("NetEase",SourceSongId,source,Original,$"https://music.163.com/#/song?id={SourceSongId}",CatalogAlbumId:SourceAlbumId);
        var binding=new LyricsBinding("own-binding","own-track",Original,$"NetEase #{SourceSongId}",false,0,false,
            ProviderJson:JsonSerializer.Serialize(payload));
        Assert.True(LibraryPrefetcher.QualityOf(binding,track));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{Title="Other fixture track"}));
    }

    sealed class Fixture(string change="",string lyric=Original,bool keywordHit=true,int? primaryAlbumCode=null,
        int issueShift=0,bool multiDisc=false,bool sectionDurations=false)
    {
        internal List<string> AppleRequests {get;}=[];
        internal List<string> NetEaseRequests {get;}=[];
        internal bool AppleUnavailable {get;set;}
        internal Func<Uri,HttpResponseMessage?>? AppleOverride {get;set;}
        internal Func<Uri,HttpResponseMessage?>? NetEaseOverride {get;set;}
        internal Track[] CatalogPublished { get; init; } = Published;
        internal Track[] CatalogLocalized { get; init; } = Japanese;
        internal Track[] CatalogSource { get; init; } = Source;
        internal bool RequiresPublishedArtistSearch { get; init; }
        int Count=>sectionDurations?SectionPublished.Length:multiDisc?MultiPublished.Length:change=="single-different-artist"?1:2;

        internal ResilientLyricsProvider Provider(HttpMessageHandler? apple=null,TimeSpan? appleSearchDelay=null,
            TimeSpan? netEaseReleaseSearchDelay=null,ILyricsProvider? primary=null)
            =>new(primary??new EmptyOriginalProvider(),new NetEaseTranslationProvider(
                new Handler(async (uri,token)=>
                {
                    if(netEaseReleaseSearchDelay is {} delay && uri.Query.Contains("type=10",StringComparison.Ordinal))
                        await Task.Delay(delay,token);
                    return NetEase(uri);
                }),TimeSpan.Zero,
                apple??new Handler(async (uri,token)=>
                {
                    if(appleSearchDelay is {} delay && uri.Query.Contains("entity=song&limit=24",StringComparison.Ordinal))
                        await Task.Delay(delay,token);
                    return Apple(uri);
                })));

        HttpResponseMessage Apple(Uri uri)
        {
            AppleRequests.Add(uri.PathAndQuery);
            if(AppleUnavailable)return new(HttpStatusCode.ServiceUnavailable);
            if(AppleOverride?.Invoke(uri) is {} overridden)return overridden;
            bool jp=uri.Query.Contains("country=jp",StringComparison.Ordinal);
            bool lookup=uri.AbsolutePath=="/lookup";
            var tracks=sectionDurations?(jp?SectionJapanese:SectionPublished)
                :multiDisc?(jp?MultiJapanese:MultiPublished):(jp?CatalogLocalized:CatalogPublished);
            if(!jp && lookup && (change is "localized-us-lookup" or "localized-us-lookup-other-disc"))
                tracks=Published.Select((track,i)=>track with{Album=Japanese[i].Album,Title=i==0?Japanese[i].Title:track.Title}).ToArray();
            if(jp && change=="over-limit-refined")
                tracks=Japanese.Select(track=>track with{Album=track.Album+" - Single"}).ToArray();
            object header=new{wrapperType="collection",collectionId=AppleAlbumId,artistId=jp && change=="apple-artist-id"?3322:3321,
                collectionName=tracks[0].Album,artistName=tracks[0].Artist,trackCount=Count,releaseDate="2021-09-04T07:00:00Z"};
            var songs=tracks.Take(Count).Select((track,i)=>(object)new
            {
                kind="song",collectionId=AppleAlbumId+(jp && i==1 && change=="apple-album-id"?1:0),trackId=AppleSongId+i+(jp && change=="apple-id"?50:0),
                collectionName=track.Album,trackName=i==1 && change is "title-credit" or "missing-title-credit"
                    ?track.Title+" (with Nene)":jp && i==1 && change=="apple-version"?track.Title+" (Live)":track.Title,
                artistName=track.Artist,trackTimeMillis=(long)track.DurationMs!+(jp && i==1 && change=="apple-duration"?1001:0),
                discNumber=multiDisc && i==2 || lookup && change=="localized-us-lookup-other-disc" || jp && i==1 && change=="apple-disc"?2:1,
                trackNumber=multiDisc && i==2?1:jp && i==1 && change=="apple-number"?3:i+1
            }).ToArray();
            object[] results=lookup
                ?[header,.. (jp && change=="apple-incomplete"?songs.Take(1):songs)]
                :uri.Query.Contains("entity=album",StringComparison.Ordinal)?[header]:change=="album-search"?[]:songs;
            if(!lookup && !jp && change is "apple-multiple-albums" or "apple-multiple-exact")
                results=[new {kind="song",collectionId=AppleAlbumId+1,trackId=AppleSongId+20,
                    collectionName=Published[0].Album+(change=="apple-multiple-exact"?"":" - Single"),
                    trackName=Published[0].Title,artistName=Published[0].Artist,trackTimeMillis=Published[0].DurationMs,
                    discNumber=1,trackNumber=1},..results];
            return Json(new{results});
        }

        HttpResponseMessage NetEase(Uri uri)
        {
            NetEaseRequests.Add(uri.PathAndQuery);
            if(NetEaseOverride?.Invoke(uri) is {} overridden)return overridden;
            if(uri.AbsolutePath.StartsWith("/api/album/",StringComparison.Ordinal))
            {
                long albumId=long.Parse(uri.Segments[^1]);
                if(primaryAlbumCode is {} code)
                    return code==200?Json(new{code,album=Album(albumId,[]),songs=Array.Empty<object>()}):Json(new{code});
                var songs=Enumerable.Range(0,Count).Select(i=>Song(i,albumId,detail:true)).ToList();
                if(change=="extra-track")songs.Add(Song(1,albumId,detail:true));
                // The service order can differ from the disc and track numbers.
                songs.Reverse();
                return Json(new{code=200,album=Album(albumId,songs)});
            }
            if(primaryAlbumCode is not null && uri.AbsolutePath==$"/api/v1/album/{SourceAlbumId}")
            {
                var tracks=sectionDurations?SectionSource:multiDisc?MultiSource:Source;
                var songs=tracks.Select((track,i)=>new
                {
                    id=SourceSongId+i,name=change=="off-vocal" && i==1?track.Title+" (Off Vocal)":track.Title,
                    ar=track.Artist.Split(" & ").Select(name=>new{name}),al=new{id=SourceAlbumId,name=track.Album},
                    dt=track.DurationMs+(change=="reference-duration" && i==1?1100:0)
                        +(sectionDurations && (i==3 || change=="section-break" && i==1)?3100:0),
                    no=change=="positions" && i==2?2:i+1,cd=change=="disc-missing" && i==2?null:"01",
                    disc=change=="disc-conflict" && i==2?"02":null
                }).Reverse().ToArray();
                return Json(new{code=200,album=Album(SourceAlbumId),songs});
            }
            if(uri.AbsolutePath=="/api/song/lyric")
                return Json(new{code=200,uncollected=lyric.Length==0,lrc=new{lyric},tlyric=new{lyric=Chinese}});
            if(uri.Query.Contains("type=10",StringComparison.Ordinal))
            {
                var input=Uri.UnescapeDataString(uri.Query);
                if (RequiresPublishedArtistSearch)
                {
                    bool bare = input.StartsWith("?s=" + CatalogLocalized[0].Album + "&", StringComparison.Ordinal);
                    bool publishedArtist = input.StartsWith("?s=" + CatalogLocalized[0].Album + " " + CatalogPublished[0].Artist + "&",
                        StringComparison.Ordinal);
                    object[] matches = bare || publishedArtist ? [Album(SourceAlbumId)] : [];
                    return Json(new { code = 200, result = new { albumCount = bare ? 100 : matches.Length, albums = matches } });
                }
                object[] albums=change switch
                {
                    "ambiguous"=>[Album(SourceAlbumId),Album(SourceAlbumId+1)],
                    "over-limit-refined"=>[Album(SourceAlbumId+1,publishTime:1700000000000),Album(SourceAlbumId)],
                    _=>[Album(SourceAlbumId)]
                };
                int albumCount=change=="over-limit-refined"
                    || (change=="common-title" && !input.Contains(Japanese[0].Artist,StringComparison.Ordinal))?100:albums.Length;
                return Json(new{code=200,result=new{albumCount,albums}});
            }
            object[] keywordSongs=keywordHit?[Song(0,SourceAlbumId,detail:false)]:[];
            return Json(new{code=200,result=new{songs=keywordSongs}});
        }

        object Album(long id,IReadOnlyList<object>? songs=null,long publishTime=1630713600000)=>new
        {
            id,name=change=="wrong-source-album"?"Fixture Wrong Release":CatalogLocalized[0].Album,
            artist=new{name=change=="album-artist"?"Miscredited group":RequiresPublishedArtistSearch?CatalogPublished[0].Artist:CatalogLocalized[0].Artist},
            size=Count,publishTime=change=="other-issue-date"?1700000000000:publishTime+issueShift*86400000L,songs
        };

        object Song(int i,long albumId,bool detail)
        {
            var track=change=="ordinary"?Published[i]:CatalogSource[i];
            bool repeatedPosition=detail && change=="repeated-position";
            if(detail)
            {
                if(change=="version")track=track with{Title=track.Title+" (Ballade Version)"};
                if(change=="off-vocal")track=track with{Title=track.Title+" (Off Vocal)"};
                if(change=="duration")track=track with{DurationMs=track.DurationMs+2000};
                if(change=="title-credit" && i==1)track=track with{Artist=Japanese[i].Artist+" & Nene"};
                if(change=="reference-duration" && i==1)track=track with{DurationMs=track.DurationMs+1300};
            }
            return new
            {
                id=SourceSongId+(albumId-SourceAlbumId)*10+i,name=track.Title,
                artists=track.Artist.Split(" & ").Select(name=>new{name}),duration=track.DurationMs,
                album=new{id=detail && change=="album-id"?albumId+100:albumId,name=track.Album},
                disc=repeatedPosition?(object)1:"1",position=repeatedPosition?3:detail && change=="positions"?1:i+1,
                no=repeatedPosition?(int?)(i+1):null
            };
        }
    }

    static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
    sealed class Handler(Func<Uri,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            =>send(request.RequestUri!,token);
    }
    sealed class EmptyOriginalProvider:ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token)
            =>Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
