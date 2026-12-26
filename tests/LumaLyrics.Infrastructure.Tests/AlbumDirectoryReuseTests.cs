using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AlbumDirectoryReuseTests
{
    const long AlbumId=301,FirstSongId=501;
    const string Original="[00:03]The daylight reaches the water\n[00:33]We watch the colors drift past\n[01:05]The quiet harbor leads us home";
    static readonly Track[] Recordings=
    [
        new("First Light","Harbor Ensemble","Northern Skies",83000),
        new("After the Rain","Harbor Ensemble","Northern Skies",94000),
        new("Evening Bells","Harbor Ensemble","Northern Skies",105000),
        new("Bonus Track","Harbor Ensemble","Northern Skies",99000)
    ];

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public async Task FirstTrackRemembersAnAlbumAndLaterTracksUseItsDirectory(bool nested,bool emptyNested)
    {
        var fixture=new Fixture(_=>Task.FromResult(Detail(nested:nested,emptyNested:emptyNested)));
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);

        Assert.Equal(FirstSongId,Assert.Single(await source.LookupAsync(Recordings[0],default)).Id);
        Assert.Equal(1,fixture.Searches);
        Assert.Equal(0,fixture.AlbumRequests);
        Assert.Equal(FirstSongId+1,Assert.Single(await source.LookupAsync(Recordings[1],default)).Id);
        Assert.Equal(1,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        var normalized=Recordings[2] with{Artist="Harbor-Ensemble",Album="NORTHERN SKIES"};
        Assert.Equal(FirstSongId+2,Assert.Single(await source.LookupAsync(normalized,default)).Id);
        Assert.Equal(1,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        Assert.Equal(FirstSongId+3,Assert.Single(await source.LookupAsync(Recordings[3],default)).Id);
        Assert.Equal(2,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        Assert.Equal(Enumerable.Range(0,4).Select(i=>FirstSongId+i),fixture.LyricIds);
    }

    [Theory]
    [InlineData(-462)]
    [InlineData(200)]
    public async Task V1AlbumDetailIsReusedForLaterTracks(int primaryCode)
    {
        var songs=Recordings.Take(3).Select((track,i)=>(object)new
        {
            id=FirstSongId+i,name=track.Title,ar=new[]{new{name=track.Artist}},
            al=new{id=AlbumId,name=track.Album},dt=track.DurationMs,no=i+1,disc="01"
        }).ToArray();
        var fixture=new Fixture(
            _=>Task.FromResult(primaryCode==200?Detail(songs:[],emptyNested:true):Json(new{code=primaryCode})),
            readV1Album:_=>Task.FromResult(Detail(songs:songs)));
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);

        Assert.Equal(FirstSongId,Assert.Single(await source.LookupAsync(Recordings[0],default)).Id);
        Assert.Empty(fixture.AlbumPaths);
        for(int i=1;i<3;i++)
        {
            var candidate=Assert.Single(await source.LookupAsync(Recordings[i],default));
            Assert.Equal(FirstSongId+i,candidate.Id);
            Assert.Equal(Recordings[i],candidate.Track);
            Assert.Equal(AlbumId,candidate.CatalogAlbumId);
        }

        Assert.Equal(1,fixture.Searches);
        Assert.Equal(new[]{$"/api/album/{AlbumId}",$"/api/v1/album/{AlbumId}"},fixture.AlbumPaths);
    }

    [Fact]
    public async Task ConcurrentTracksShareOneInFlightAlbumRequest()
    {
        var started=Signal();
        var release=Signal();
        var fixture=new Fixture(async token=>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
            return Detail();
        });
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await source.LookupAsync(Recordings[0],cancel.Token);

        var second=source.LookupAsync(Recordings[1],cancel.Token);
        await started.Task.WaitAsync(cancel.Token);
        var third=source.LookupAsync(Recordings[2],cancel.Token);
        release.TrySetResult();
        var tracks=await Task.WhenAll(second,third);

        Assert.Equal(new[]{FirstSongId+1,FirstSongId+2},tracks.Select(results=>Assert.Single(results).Id));
        Assert.Equal(1,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
    }

    [Theory]
    [InlineData("wrong name")]
    [InlineData("wrong album id")]
    [InlineData("wrong recording duration")]
    [InlineData("wrong recording version")]
    [InlineData("wrong song album id")]
    [InlineData("single-track release")]
    [InlineData("too few parsed tracks")]
    [InlineData("empty album")]
    [InlineData("not found")]
    [InlineData("service unavailable")]
    [InlineData("timeout")]
    [InlineData("truncated response")]
    [InlineData("malformed")]
    public async Task UnusableAlbumDetailFallsBackToRecordingSearch(string issue)
    {
        var fixture=new Fixture(_=>Task.FromResult(issue switch
        {
            "wrong name"=>Detail(albumName:"Different Edition"),
            "wrong album id"=>Detail(albumId:AlbumId+1),
            "wrong recording duration"=>Detail(second:Song(1,Recordings[1] with{DurationMs=119000},id:999)),
            "wrong recording version"=>Detail(second:Song(1,Recordings[1] with{Title=Recordings[1].Title+" (Live)"},id:999)),
            "wrong song album id"=>Detail(second:Song(1,albumId:AlbumId+2,id:999)),
            "single-track release"=>Detail(count:1),
            "too few parsed tracks"=>Detail(songs:[Song(1)]),
            "empty album"=>Detail(count:0,songs:[]),
            "not found"=>new(HttpStatusCode.NotFound),
            "service unavailable"=>new(HttpStatusCode.ServiceUnavailable),
            "timeout"=>throw new OperationCanceledException("Simulated non-caller album timeout."),
            "truncated response"=>throw new IOException("Simulated interrupted album response."),
            _=>new(HttpStatusCode.OK){Content=new StringContent("{")}
        }));
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);

        await source.LookupAsync(Recordings[0],default);
        var result=Assert.Single(await source.LookupAsync(Recordings[1],default));

        Assert.Equal(FirstSongId+1,result.Id);
        Assert.Equal(2,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        Assert.Equal(new[]{FirstSongId,FirstSongId+1},fixture.LyricIds);
    }

    [Theory]
    [InlineData(405)]
    [InlineData(429)]
    public async Task AlbumRateLimitPropagatesWithoutARecordingSearch(int code)
    {
        var fixture=new Fixture(_=>Task.FromResult(Json(new{code})));
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);
        await source.LookupAsync(Recordings[0],default);

        var error=await Assert.ThrowsAsync<LyricsProviderException>(()=>source.LookupAsync(Recordings[1],default));

        Assert.Equal(code,error.StatusCode);
        Assert.Equal(1,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        Assert.Equal(FirstSongId,Assert.Single(fixture.LyricIds));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectoryLyricsStillRequireAutomaticAndOfflineChecks(bool acceptable)
    {
        var fixture=new Fixture(_=>Task.FromResult(Detail()),acceptable?Original:"[00:00.00-1]Credit");
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);
        await source.LookupAsync(Recordings[0],default);
        var result=Assert.Single(await source.LookupAsync(Recordings[1],default));
        var candidate=result.OriginalCandidateFor(Recordings[1]);

        Assert.Equal(acceptable ? 1 : 2,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
        Assert.Single(fixture.LyricIds,id=>id==FirstSongId+1);
        Assert.Null(candidate.CatalogMatch);
        Assert.True(NetEaseTranslationProvider.RecordingMatches(Recordings[1],candidate.Track));
        Assert.Equal(acceptable,AutomaticLyricsMatcher.Select(Recordings[1],[candidate]) is not null);
        Assert.Equal(acceptable,AutomaticLyricsMatcher.Assess(candidate).Accepted);

        var payload=Assert.IsType<NetEaseOriginal>(JsonSerializer.Deserialize<NetEaseOriginal>(candidate.RawJson));
        Assert.Equal(AlbumId,payload.CatalogAlbumId);
        Assert.Equal(Recordings[1],payload.Track);
        Assert.Null(payload.ReleaseEvidence);
        var binding=new LyricsBinding("binding","recording",candidate.Content,candidate.SourceLabel,false,0,false,
            ProviderJson:candidate.RawJson);
        Assert.Equal(acceptable,LibraryPrefetcher.QualityOf(binding,Recordings[1]));
        Assert.False(LibraryPrefetcher.QualityOf(binding,Recordings[1] with{DurationMs=120000}));
        Assert.False(LibraryPrefetcher.QualityOf(binding,Recordings[1] with{Title="After the Rain (Live)"}));
    }

    [Fact]
    public async Task ClearDuringAlbumRequestDiscardsTheOldDirectory()
    {
        var started=Signal();
        var release=Signal();
        var fixture=new Fixture(async token=>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
            return Detail();
        });
        using var source=new ResilientLyricsProvider(new EmptyPrimary(),new NetEaseTranslationProvider(fixture,TimeSpan.Zero));
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await source.LookupAsync(Recordings[0],cancel.Token);
        var second=source.LookupAsync(Recordings[1],cancel.Token);
        await started.Task.WaitAsync(cancel.Token);

        source.ClearSessionCache();
        release.TrySetResult();
        Assert.Single(await second);
        Assert.Single(await source.LookupAsync(Recordings[2],cancel.Token));

        Assert.Equal(2,fixture.Searches);
        Assert.Equal(1,fixture.AlbumRequests);
    }

    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static HttpResponseMessage Detail(bool nested=false,int count=3,string? albumName=null,long albumId=AlbumId,
        object? second=null,object[]? songs=null,bool emptyNested=false)
    {
        var rows=songs??[Song(0),second??Song(1),Song(2)];
        string name=albumName??Recordings[0].Album;
        var artist=new{name=Recordings[0].Artist};
        if(nested)return Json(new{code=200,album=new{id=albumId,name,artist,size=count,songs=rows}});
        if(emptyNested)return Json(new{code=200,album=new{id=albumId,name,artist,size=count,songs=Array.Empty<object>()},songs=rows});
        return Json(new{code=200,album=new{id=albumId,name,artist,size=count},songs=rows});
    }
    static object Song(int index,Track? recording=null,long albumId=AlbumId,long? id=null)
    {
        var track=recording??Recordings[index];
        return new{id=id??(FirstSongId+index),name=track.Title,artists=new[]{new{name=track.Artist}},
            album=new{id=albumId,name=track.Album},duration=track.DurationMs,disc=1,position=index+1};
    }
    static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task AlternateEditionSurvivesEmptyDirectory(bool warm,bool live)
    {
        var fixture=new Fixture(_=>Task.FromResult(Detail()),alternate:true,live:live);
        using var source=new NetEaseTranslationProvider(fixture,TimeSpan.Zero);
        if(warm) Assert.Single(await source.LookupAsync(Recordings[0],default));
        var result=await source.LookupAsync(Recordings[1],default);
        Assert.Equal(warm ? 2 : 1,fixture.Searches);
        if(live)
        {
            Assert.Empty(result);
            Assert.DoesNotContain(701L,fixture.LyricIds);
            return;
        }
        var found=Assert.Single(result);
        Assert.Equal(701L,found.Id);
        Assert.Equal(401L,found.CatalogAlbumId);
        Assert.NotEmpty(found.Translated);
        Assert.NotNull(AutomaticLyricsMatcher.Select(Recordings[1],[found.OriginalCandidateFor(Recordings[1])]));
    }

    sealed class Fixture(Func<CancellationToken,Task<HttpResponseMessage>> readAlbum,string lyric=Original,
        Func<CancellationToken,Task<HttpResponseMessage>>? readV1Album=null,bool alternate=false,bool live=false):HttpMessageHandler
    {
        static readonly string PrimaryAlbumPath=$"/api/album/{AlbumId}",V1AlbumPath=$"/api/v1/album/{AlbumId}";
        readonly ConcurrentQueue<Uri> requests=new();
        public int Searches=>requests.Count(uri=>uri.AbsolutePath=="/api/search/get");
        public IEnumerable<string> AlbumPaths=>requests.Select(uri=>uri.AbsolutePath).Where(path=>path==PrimaryAlbumPath || path==V1AlbumPath);
        public int AlbumRequests=>AlbumPaths.Count();
        public IEnumerable<long> LyricIds=>requests.Where(uri=>uri.AbsolutePath=="/api/song/lyric")
            .Select(uri=>long.Parse(uri.Query.Split('&',2)[0][4..]));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            requests.Enqueue(uri);
            if(uri.AbsolutePath==PrimaryAlbumPath)return readAlbum(token);
            if(uri.AbsolutePath==V1AlbumPath && readV1Album is not null)return readV1Album(token);
            if(alternate && uri.AbsolutePath=="/api/song/lyric" && uri.Query.StartsWith("?id=502&"))
                return Task.FromResult(Json(new{code=200,lrc=new{lyric="[00:00.00-1] 作词 : Composer A"}}));
            if(uri.AbsolutePath=="/api/song/lyric")
                return Task.FromResult(Json(new{code=200,lrc=new{lyric},tlyric=new{lyric="[00:03]晨光照到水面"}}));
            Assert.Equal("/api/search/get",uri.AbsolutePath);
            var query=Uri.UnescapeDataString(uri.Query);
            int index=Array.FindIndex(Recordings,track=>query.StartsWith("?s="+track.Title+" ",StringComparison.Ordinal));
            if(alternate && index==1)
            {
                var other=Recordings[1] with { Album="Another collection",Title=Recordings[1].Title+(live?" (Live)":"") };
                return Task.FromResult(Json(new{code=200,result=new{songs=new[]{Song(1),Song(1,other,401,701)}}}));
            }
            return Task.FromResult(Json(new{code=200,result=new{songs=index>=0?new[]{Song(index)}:[]}}));
        }
    }

    sealed class EmptyPrimary:ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token)
            =>Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }
}
