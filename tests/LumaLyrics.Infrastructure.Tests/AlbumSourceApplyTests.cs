using LumaLyrics.Android;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Text.Json;
using static LumaLyrics.Infrastructure.AlbumLyricSource;
using static LumaLyrics.Infrastructure.AlbumSourceApplyMode;
using static LumaLyrics.Infrastructure.AlbumSourceLookupStatus;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AlbumSourceApplyTests : IDisposable
{
    static readonly Track Song = new("Own song","Own artist","Own album",10000);
    const string Raw = "[00:01]We sail home\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Other = "[00:01]We sail away\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Chinese = "[00:01]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:08]星光为我们引路";
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("album-source-");
    string Root => Path.Combine(folder.FullName,"data");
    string Db => Path.Combine(Root,"lyrics.db");
    readonly LyricsRepository lyrics;
    TranslationRepository repo;
    readonly Stub stub = new();
    readonly CommunityTranslationLookup lookup;
    readonly ResilientLyricsProvider provider;
    readonly AlbumSourceApplier engine;
    static LyricsDocument Parse(string raw) => new LrcParser().Parse(raw);
    static TranslationCandidate Net(Track t,string raw = Raw) => new(42,t,raw,Chinese,"https://example.org/own") { CatalogAlbumId=55 };
    static ChineseTranslation Text(string raw = Raw) =>
        TranslationAlignment.Align(Parse(raw),Parse(raw),Parse(Chinese),"test","https://example.org/own")!;
    static LyricsCandidate Qq(string raw = Raw) => new(42,Song,raw,null,false,
        CommunityOriginal.Create(CommunityTranslationSource.QqMusic,"42",Song,raw,Song.DurationMs)) { ProviderName="QqMusic" };
    sealed class Http(Func<Uri,object> respond) : HttpMessageHandler
    {
        public int Reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Reads++;
            var body = respond(request.RequestUri!);
            return Task.FromResult(body is HttpStatusCode code ? new HttpResponseMessage(code) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }

    [Theory]
    [InlineData(1,Found)]
    [InlineData(2,Ambiguous)]
    [InlineData(0,NotFound)]
    [InlineData(-1,TransientError)]
    public async Task QqRequiresUniqueRecordingBeforeDownload(int count,AlbumSourceLookupStatus expected)
    {
        var http = new Http(uri => count < 0 ? HttpStatusCode.TooManyRequests : uri.Host == "c.y.qq.com"
            ? new { code=0,data=new { song=new { list=Enumerable.Range(42,count).Select(i=>new {
                songid=i,songmid="test"+i,songname=Song.Title,albumname=Song.Album,
                singer=new[]{new {name=Song.Artist}}, interval=10 }) } } }
            : new {code=0,lyric=new {code=0,data=new {songID=42,crypt=0,lyric=Raw,trans=Chinese}}});
        using var service = new CommunityTranslationLookup(stub,http);
        var result = await service.FindAlbumPairForSourceAsync(Song,CommunityTranslationSource.QqMusic,true,null,default);
        Assert.Equal(expected,result.Status);
        Assert.Equal(count==1 ? 2 : 1,http.Reads);
        if (count == 1)
        {
            Assert.NotNull(result.Translation);
            Assert.Equal("test42",JsonSerializer.Deserialize<CommunityOriginal>(result.Original!.RawJson)!.RecordingKey);
        }
    }

    [Theory]
    [InlineData("offline",TransientError)]
    [InlineData("self",QualityRejected)]
    [InlineData("timing",QualityRejected)]
    [InlineData("verified",Found)]
    [InlineData("missing",TransientError)]
    public async Task AmllNeedsIndependentTimedEvidence(string scenario,AlbumSourceLookupStatus status)
    {
        const string ttml = """
            <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
            <p begin="1000ms">We sail home</p>
            <p begin="4000ms">Across the quiet bay</p>
            <p begin="8000ms">The stars will guide us</p>
            </div></body></tt>
            """;
        var row = new { id=1,musicNames=new[]{Song.Title},albumNames=new[]{Song.Album},artistNames=new[]{Song.Artist},lyrics=ttml };
        var http = new Http(uri => uri.AbsolutePath.EndsWith("/search") ? new {status=200,data=new {items=new[]{row}}}
            : scenario=="missing" ? HttpStatusCode.NotFound : new {status=200,data=row});
        using var service = new CommunityTranslationLookup(stub,http);
        var applier = new AlbumSourceApplier(Root,provider,service);
        if (scenario=="self")
        {
            var evidence = CommunityOriginal.Create(CommunityTranslationSource.Amll,"42",Song with {DurationMs=null},Other,10000);
            var seed = await applier.ApplySeedLyricsAsync(Song,new(42,Song,Other,null,false,evidence) {ProviderName="Amll"},LyricsOnly,default);
            Assert.True(seed.Updated);
            stub.Empty=true;
        }
        if (scenario=="timing") lyrics.Save(Song,Other.Replace("00:04","00:01.5").Replace("00:08","00:04"),"local",false);
        stub.Offline = scenario=="offline";
        var p = Set(Amll);
        var result = await applier.TryApplyOriginalPreferenceOnPlaybackAsync(Song,default);
        Assert.Equal(status,result.Status);
        Assert.Equal(status!=TransientError,repo.HasAttempt(p,Song,null));
        if (scenario=="self") Assert.True(stub.Calls>0);
    }

    [Fact]
    public async Task MissingKrcNeverWritesMonolingualKugou()
    {
        using var service = new CommunityTranslationLookup(stub,new Http(uri=>uri.Host switch
        {
            "mobiles.kugou.com" => new {status=1,data=new {info=new[]{new {hash=new string('a',32),songname=Song.Title,
                singername=Song.Artist,album_name=Song.Album,duration=10}}}},
            "krcs.kugou.com" => new {status=200,candidates=new[]{new {id="42",accesskey="fixture",duration=10000}}},
            _ => new {status=200,id="42",fmt="krc",content="AAAA"}
        }));
        var result = await service.FindAlbumPairForSourceAsync(Song,CommunityTranslationSource.Kugou,true,null,default);
        Assert.Null(result.Original);
        Assert.NotEqual(Found,result.Status);
    }

    [Fact]
    public async Task ElevenTrackBatchCanUseTranslatedReissueAfterCreditsOnlyDirectory()
    {
        var tracks = Enumerable.Range(1,11).Select(i => Song with { Title=$"Fixture song {i}" }).ToArray();
        int directoryReads=0, placeholders=0;
        object Row(int i,bool reissue=false) => new {
            id=(reissue ? 200 : 100)+i, name=tracks[i].Title, artists=new[]{new{name=Song.Artist}},
            album=new{id=reissue ? 22 : 11,name=reissue ? "Earlier collection" : Song.Album},
            duration=Song.DurationMs, disc=1, position=i+1 };
        var handler = new Http(uri =>
        {
            if (uri.AbsolutePath=="/api/search/get")
            {
                var query=Uri.UnescapeDataString(uri.Query);
                int i=Array.FindIndex(tracks,t=>query.StartsWith("?s="+t.Title+" ",StringComparison.Ordinal));
                Assert.InRange(i,0,10);
                return new { code=200,result=new {songs=i==0 ? new[]{Row(i)} : new[]{Row(i),Row(i,true)}} };
            }
            if (uri.AbsolutePath=="/api/album/11")
            {
                directoryReads++;
                return new { code=200,album=new{id=11,name=Song.Album,artist=new{name=Song.Artist},size=11},
                    songs=Enumerable.Range(0,11).Select(i=>Row(i)).ToArray() };
            }
            Assert.Equal("/api/song/lyric",uri.AbsolutePath);
            long id=long.Parse(uri.Query.Split('&')[0][4..]);
            if (id is >100 and <200)
            {
                placeholders++;
                return new {code=200,lrc=new {lyric="[00:00.00-1] 作词 : Composer A"}};
            }
            return new {code=200,lrc=new {lyric=Raw},tlyric=new {lyric=Chinese}};
        });
        using var net = new NetEaseTranslationProvider(handler,TimeSpan.Zero);
        using var service = new ResilientLyricsProvider(stub,net,preferNetEase:true);
        var batch = new AlbumSourceApplier(Root,service,lookup);
        Assert.Single(await net.LookupAsync(tracks[0],default));
        using var catalog = new AppleAlbumCatalog(new Http(_=>new {resultCount=0,results=Array.Empty<object>()}));
        var p=repo.UpsertPreference(tracks[0],null,NetEase,NetEase,true,true);
        var result=await batch.ApplyAlbumBatchAsync(tracks[0],new(p,TranslationOnly),catalog,tracks,default);
        Assert.Equal((11,1,10,0),(result.Total,result.SeedSkipped,result.Updated,result.Failed));
        Assert.Equal(1,directoryReads);
        Assert.Equal(10,placeholders);
        foreach (var track in tracks.Skip(1))
        {
            Assert.Equal(Raw,lyrics.FindReadOnly(track)!.Raw);
            Assert.NotNull(repo.FindActive(track,Parse(Raw)));
        }
    }

    [Fact]
    public async Task BatchLeavesMembershipAndOtherAlbumsIntact()
    {
        var sibling = Song with {Title="Track two"};
        var unrelated = Song with {Title="Track three",Artist="Someone else"};
        lyrics.SyncLibrary(new("original-library",2,[new("one",sibling),new("two",unrelated)],""));
        var seed = await engine.ApplySeedLyricsAsync(Song,Net(Song).OriginalCandidate,LyricsOnly,default);
        using var catalog = new AppleAlbumCatalog(new Http(_=>new {resultCount=0,results=Array.Empty<object>()}));
        var result = await engine.ApplyAlbumBatchAsync(Song,new(seed.Preference!,LyricsOnly),catalog,[sibling,unrelated],default);
        Assert.Equal(1,result.Updated);
        Assert.Equal(2,result.Total);
        Assert.Equal(seed.BindingId,lyrics.FindReadOnly(Song)!.Id);
        Assert.True(lyrics.FindReadOnly(sibling)!.Manual);
        Assert.Null(lyrics.FindReadOnly(unrelated));
        var members = lyrics.GetLibraryQueue(true);
        Assert.Equal(2,members.Count);
        Assert.All(members,m=>Assert.Equal("original-library",m.Source));
    }

    [Fact]
    public void SameFingerprintWithoutDurationRejectsAmbiguousBindings()
    {
        lyrics.Save(Song,Raw,"first",false);
        lyrics.Save(Song with { DurationMs=30000 },Other,"second",false);
        Assert.True(repo.CaptureAlbumExpectation(lyrics,Song with { DurationMs=null }).Ambiguous);
        Assert.Equal(Raw,Expect().Binding!.Raw);
    }

    [Fact]
    public async Task TranslationDoesNotAdoptManualOriginalOrResetOffset()
    {
        var b = lyrics.Save(Song,Raw,"user",true);
        lyrics.SetOffset(b.Id,400);
        var result = await Run(Set(),TranslationOnly);
        Assert.True(result.Updated);
        Assert.Equal(400,lyrics.FindReadOnly(Song)!.OffsetMs);
        Assert.False(lyrics.IsAlbumAppliedBinding(b.Id));
        Assert.True(repo.IsAlbumAppliedTranslation(Song,Parse(Raw),result.Revision));
    }

    sealed class LrcStub : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track t,CancellationToken token)
        {
            string json = JsonSerializer.Serialize(new { id=10,trackName=t.Title,artistName=t.Artist,albumName=t.Album,
                duration=10,syncedLyrics=Raw });
            return Task.FromResult<IReadOnlyList<LyricsCandidate>>([new(10,t,Raw,null,false,json)]);
        }
    }

    [Fact]
    public async Task LrclibUsesOnlyPrimaryAndPreservesOtherSlot()
    {
        var initial = Set();
        using var single = new ResilientLyricsProvider(new LrcStub(),stub);
        var applier = new AlbumSourceApplier(Root,single,lookup);
        var p = repo.UpsertPreference(Song,null,Lrclib,null,true,false);
        var result = await applier.TryApplyOriginalPreferenceOnPlaybackAsync(Song,default);
        Assert.True(result.Updated);
        Assert.Equal(0,stub.Calls);
        Assert.Equal(initial.TranslationGeneration,p.TranslationGeneration);
        Assert.Equal(NetEase,p.TranslationSource);
        Assert.True((await applier.TryApplyTranslationPreferenceOnPlaybackAsync(Song,true,default)).Updated);
        Assert.Equal(result.BindingId,lyrics.FindReadOnly(Song)!.Id);
    }

    [Fact]
    public async Task PairedManualSwitchRevokesBothOwnershipRecords()
    {
        var a = await Run(Set());
        var b = await engine.ApplySeedLyricsAsync(Song,Qq(Other),LyricsOnly,default);
        Assert.True(a.Updated && b.Updated);
        var previous = lyrics.FindReadOnly(Song)!;
        var revision = repo.FindActive(Song,Parse(Raw))!.Revision;
        Assert.False(repo.SaveManualPair(Song,PairedOriginalSnapshot.Capture(previous),null,Raw,"own",
            Qq().RawJson,Text(),revision,default));
        Assert.True(repo.SaveManualPair(Song,PairedOriginalSnapshot.Capture(previous),null,
            Raw+"\n", "own", Qq(Raw+"\n").RawJson, Text(Raw+"\n"),null,default));
        Assert.False(lyrics.IsAlbumAppliedBinding(b.BindingId!));
        var active = repo.FindActive(Song,Parse(Raw+"\n"))!;
        Assert.False(repo.IsAlbumAppliedTranslation(Song,Parse(Raw+"\n"),active.Revision));
        Assert.True(active.Record.Manual);
    }

    [Fact]
    public async Task StopAfterLookupPreventsAttemptOrWrite()
    {
        using var cancel = new CancellationTokenSource();
        stub.During = cancel.Cancel;
        var p = Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ApplyTrackForBatchAsync(Song,new(p,LyricsOnly),cancel.Token));
        Assert.Null(lyrics.FindReadOnly(Song));
        Assert.False(repo.HasAttempt(p,Song,null));
    }

    [Fact]
    public async Task ClearingAndRecreatingDoesNotConvertPriorBatchToIndividual()
    {
        var p = Set();
        var a = await Run(p);
        await engine.ClearPreferenceAsync(p.AlbumKey);
        Assert.Null(repo.FindForTrack(Song));
        Assert.True(lyrics.IsAlbumAppliedBinding(a.BindingId!));
        var q = Set();
        Assert.NotEqual(p.PreferenceId,q.PreferenceId);
        Assert.True((await Run(q)).Updated);
        Assert.False((await Run(p)).Updated);
    }

    [Fact]
    public async Task ManualTargetCannotBeOverwrittenOnReturn()
    {
        var a = await Run(Set());
        Assert.True(repo.SaveManualSelection(Song,Parse(Raw),Text(),a.Revision));
        var b = await engine.ApplySeedLyricsAsync(Song,Qq(Other),LyricsOnly,default);
        Assert.True(b.Updated);
        var back = Pair(Set(),Net(Song).OriginalCandidate,Text());
        Assert.True(repo.CommitAlbumDifferentOriginalPair(back,default).Protected);
        Assert.Equal(b.BindingId,lyrics.FindReadOnly(Song)!.Id);
    }

    [Fact]
    public async Task IncompatibleTranslationRowBlocksSameRawWrite()
    {
        lyrics.Save(Song,Raw,"own",false);
        repo.Save(Song with { DurationMs=60000 },Text(),true);
        Assert.False((await Run(Set())).Updated);
        Assert.NotNull(repo.FindActive(Song with { DurationMs=60000 },Parse(Raw)));
        Assert.False(lyrics.FindReadOnly(Song)!.Manual);
    }

    [Fact]
    public async Task SameRawSeedCannotLockCalibratedLyrics()
    {
        var before = lyrics.Save(Song,Raw,"own",false);
        lyrics.SetOffset(before.Id,300);
        var candidate = Assert.Single((await lookup.SearchAsync(Song,Parse(Raw),Song,CommunityTranslationSource.NetEase,default)).Candidates);
        Assert.True((await engine.ApplySeedTranslationAsync(Song,candidate,Expect(),true,default)).Protected);
        Assert.Null(repo.FindForTrack(Song));
        Assert.Equal(300,lyrics.FindReadOnly(Song)!.OffsetMs);
    }

    [Fact]
    public async Task DuplicateCommitOfSameSnapshotCannotWinTwice()
    {
        var p = Set();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.During = () =>
        {
            if (stub.Calls != 1) return;
            entered.SetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        };
        var pending = Task.Run(()=>Run(p));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        AlbumSourceTrackResult winner;
        try { winner = await Run(p); }
        finally { release.SetResult(); }
        Assert.True(winner.Updated);
        Assert.False((await pending).Updated);
        Assert.Equal(winner.BindingId,lyrics.FindReadOnly(Song)!.Id);
    }

    [Fact]
    public async Task MissingReferenceCannotRaceManualSelection()
    {
        var p = Set();
        stub.During = () => lyrics.Save(Song,Other,"user",true);
        var result = await Run(p,TranslationOnly);
        Assert.False(result.Updated);
        Assert.Equal(Other,lyrics.FindReadOnly(Song)!.Raw);
        Assert.Null(repo.FindActive(Song,Parse(Raw)));
    }

    [Fact]
    public async Task AutomaticReferencePreservesCalibratedFallback()
    {
        var b = lyrics.Save(Song,"static","fixture"+LyricsBinding.StaticFallbackSourceSuffix,false,plain:true);
        lyrics.SetOffset(b.Id,200);
        Assert.False((await Run(Set(),TranslationOnly)).Updated);
        Assert.Equal(200,lyrics.FindReadOnly(Song)!.OffsetMs);
        Assert.True(lyrics.FindReadOnly(Song)!.StaticFallback);
    }

    [Fact]
    public async Task TranslationOnlySeedKeepsLyricsGenerationAndExistingBinding()
    {
        var a = await engine.ApplySeedLyricsAsync(Song,Qq(),LyricsOnly,default);
        var candidate = Assert.Single((await lookup.SearchAsync(Song,Parse(Raw),Song,CommunityTranslationSource.NetEase,default)).Candidates);
        var b = await engine.ApplySeedTranslationAsync(Song,candidate,Expect(),false,default);
        Assert.True(b.Updated);
        Assert.Equal(a.BindingId,b.BindingId);
        Assert.Equal(a.Preference!.LyricsGeneration,b.Preference!.LyricsGeneration);
        Assert.Equal(QqMusic,b.Preference.LyricsSource);
        Assert.Equal(NetEase,b.Preference.TranslationSource);
        Assert.Equal("QqMusic",JsonSerializer.Deserialize<CommunityOriginal>(lyrics.FindReadOnly(Song)!.ProviderJson!)!.Provider);
    }

    [Fact]
    public async Task SwitchedTargetOnlyUnlocksForAlbumCommand()
    {
        var a = await Run(Set());
        Assert.True(a.Updated);
        var b = await engine.ApplySeedLyricsAsync(Song,Qq(Other),LyricsOnly,default);
        Assert.True(b.Updated);
        using var net = new NetEaseTranslationProvider();
        var android = new AndroidTranslationLookup(Root,new TranslationWorkflow(Root,stub),
            new AndroidAnchoredAlbumLookup(net),lookup,new AppLog(Root));
        var search = await android.SearchManualAsync(Song,Song,CommunityTranslationSource.NetEase,default);
        var pair = Assert.Single(search.Results.PairedCandidates);
        Assert.NotNull(search.BlockReason(pair));
        Assert.Null(search.BlockReason(pair,allowAlbumAppliedTarget:true));
        Assert.True((await engine.ApplySeedPairedTranslationAsync(Song,pair,search.AlbumExpectation,
            search.Targets[pair].ExpectedRevision,default)).Updated);
    }

    [Fact]
    public async Task ExplicitStaticSeedDoesNotAllowStaticBatchResult()
    {
        var candidate = new LyricsCandidate(17,Song,null,"text only",false,
            JsonSerializer.Serialize(new {id=17,trackName=Song.Title,artistName=Song.Artist,albumName=Song.Album,duration=10,plainLyrics="text only"}));
        Assert.True((await engine.ApplySeedLyricsAsync(Song,candidate,LyricsOnly,default)).Updated);
        Assert.True(lyrics.FindReadOnly(Song)!.Plain);
        var p = repo.UpsertPreference(Song,null,Lrclib,null,true,false);
        var write = new AlbumWrite(Song,Expect(),Lrclib,LyricsOnly,AlbumApplyOrigin.Batch,candidate,null,null,new(p,LyricsOnly));
        Assert.Equal(QualityRejected,repo.CommitAlbumOriginalOnly(write,default).Status);
    }

    [Fact]
    public async Task PairedSeedCanSwitchJustTheTranslationPreference()
    {
        var seed = await engine.ApplySeedLyricsAsync(Song,Qq(Other),LyricsOnly,default);
        var initial = seed.Preference!;
        var search = await lookup.SearchAsync(Song,Parse(Other),Song,CommunityTranslationSource.NetEase,default);
        var pair = Assert.Single(search.PairedCandidates);
        var result = await engine.ApplySeedPairedTranslationAsync(Song,pair,Expect(),null,default,mode:TranslationOnly);
        Assert.True(result.Updated && result.OriginalChanged);
        Assert.Equal(Raw,lyrics.FindReadOnly(Song)!.Raw);
        Assert.True(repo.IsAlbumAppliedTranslation(Song,Parse(Raw),result.Revision));
        var current = repo.FindForTrack(Song)!;
        Assert.Equal(QqMusic,current.LyricsSource);
        Assert.Equal(initial.LyricsGeneration,current.LyricsGeneration);
        Assert.Equal(NetEase,current.TranslationSource);
        Assert.Equal(initial.TranslationGeneration+1,current.TranslationGeneration);
        Assert.False((await engine.TryApplyOriginalPreferenceOnPlaybackAsync(Song,default)).Updated);
    }

    [Fact]
    public async Task SerializedOverridesMarkOnlyRequestedSlotAndOriginal()
    {
        var p = Set();
        var hash = Text().SourceHash;
        await engine.Coordinator.WaitAsync();
        Task mark;
        try
        {
            mark = engine.RecordIndividualOverrideAsync(Song,false,hash);
            Assert.False(mark.IsCompleted);
        }
        finally { engine.Coordinator.Release(); }
        await mark;
        Assert.True(repo.HasAttempt(p,Song,hash));
        Assert.False(repo.HasAttempt(p,Song,Text(Other).SourceHash));
        Assert.False(repo.HasAttempt(p,Song,null));
        await engine.RecordIndividualOverrideAsync(Song,true,null);
        Assert.True(repo.HasAttempt(p,Song,null));
        Assert.True(repo.HasAttempt(p,Song,hash));
    }

    sealed class Stub : ITranslationProvider, ILyricsProvider
    {
        public int Calls;
        public Action? During;
        public bool Offline, Empty, NoTranslation, ConfirmedInstrumental;
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track t,CancellationToken token)
        {
            Calls++;
            During?.Invoke();
            if (Offline) throw new HttpRequestException();
            return Task.FromResult<IReadOnlyList<TranslationCandidate>>(Empty ? [] :
                [ConfirmedInstrumental ? Net(t) with { Original="", Translated="", Instrumental=true, InstrumentalEvidence=NetEaseRecording.NoLyricEvidence } : Net(t) with { Translated = NoTranslation ? "" : Chinese }]);
        }
        Task<IReadOnlyList<LyricsCandidate>> ILyricsProvider.LookupAsync(Track t,CancellationToken token)
        {
            if (Offline) throw new HttpRequestException();
            return Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
        }
    }

    [Fact]
    public async Task ConfirmedInstrumentalIsNotUnmatchedInTranslationOnlyOrOriginalBatch()
    {
        lyrics.Save(Song,"","test",false,true);
        var preference=Set();
        var translation=await Run(preference,TranslationOnly);
        Assert.Equal(Instrumental,translation.Status);
        Assert.Equal(0,stub.Calls);
        stub.ConfirmedInstrumental=true;
        var original=await Run(preference,LyricsAndTranslation);
        Assert.Equal(Instrumental,original.Status);
        Assert.True(lyrics.FindReadOnly(Song)!.Instrumental);
        Assert.False(original.Updated);
    }
    public AlbumSourceApplyTests()
    {
        Directory.CreateDirectory(Root);
        lyrics = new(Db);
        repo = new(Root);
        lookup = new(stub);
        provider = new(stub,stub,preferNetEase:true);
        engine = new(Root,provider,lookup);
    }
    public void Dispose()
    {
        repo.Dispose();
        lyrics.Dispose();
        provider.Dispose();
        lookup.Dispose();
        SqliteConnection.ClearAllPools();
        folder.Delete(true);
    }
    void Sql(string file,string sql)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(Root,file)};Pooling=False");
        db.Open();
        using var q = db.CreateCommand();
        q.CommandText = sql;
        q.ExecuteNonQuery();
    }
    AlbumSourcePreference Set(AlbumLyricSource source = NetEase) =>
        repo.UpsertPreference(Song,null,source,source,true,true);
    AlbumOriginalExpectation Expect() => repo.CaptureAlbumExpectation(lyrics,Song);
    Task<AlbumSourceTrackResult> Run(AlbumSourcePreference p, AlbumSourceApplyMode mode = LyricsAndTranslation) =>
        engine.ApplyTrackForBatchAsync(Song,new(p,mode),default);
    AlbumWrite Pair(AlbumSourcePreference p,LyricsCandidate candidate,ChineseTranslation translation) =>
        new(Song,Expect(),p.LyricsSource!.Value,LyricsAndTranslation,AlbumApplyOrigin.Batch,candidate,translation,
            repo.FindActive(Song,Parse(candidate.Content))?.Revision,new(p,LyricsAndTranslation));

    [Fact]
    public void DetailedReasonsPartitionExistingTotals()
    {
        var progress = new AlbumSourceProgress(true,"album",NetEase,TranslationOnly,0,5,0,0,0,0,"")
            .Count(new(NotFound,Reason:"missing-original")).Count(new(NotFound))
            .Count(new(Mismatch,Reason:"missing-translation")).Count(new(Mismatch,Reason:"translation-incompatible"))
            .Count(new(QualityRejected));
        Assert.Equal(5,progress.Processed);
        Assert.Equal(2,progress.NotFound);
        Assert.Equal(3,progress.Mismatch);
        Assert.Equal((1,1,1,1,1),(progress.OtherNotFound,progress.OtherMismatch,progress.MissingOriginal,
            progress.MissingTranslation,progress.IncompatibleTranslation));
    }

    [Fact]
    public async Task TranslationOnlyReusesVerifiedReferenceWithoutSecondLookup()
    {
        var result = await Run(Set(),TranslationOnly);
        Assert.True(result.Updated);
        Assert.Equal(1,stub.Calls);
        Assert.Equal(Raw,lyrics.FindReadOnly(Song)!.Raw);
        Assert.NotNull(repo.FindActive(Song,Parse(Raw)));
    }

    [Fact]
    public void DirectoryIdentityConflictsAndIndependentAttempts()
    {
        var guest = Song with { Artist="Guest",Title="Guest solo" };
        var longer = Song with { DurationMs=20000 };
        var album = new AlbumCatalogResult(12,Song.Album,"Various",[Song,guest,longer]);
        var p = repo.UpsertPreference(Song,album,NetEase,null,true,false);
        Assert.Equal(p,repo.FindForTrack(guest));
        Assert.Null(repo.FindForTrack(Song with { DurationMs=null }));
        Assert.Null(repo.FindForTrack(Song with { DurationMs=40000 }));
        repo.MarkAttempt(p,Song,null);
        Assert.False(repo.HasAttempt(p,longer,null));
        var q = repo.UpsertPreference(guest,album,null,Amll,false,true);
        Assert.Equal(p.PreferenceId,q.PreferenceId);
        Assert.True(repo.HasAttempt(q,Song,null));
        repo.RecordIndividualOverride(guest,false,Text().SourceHash);
        Assert.True(repo.HasAttempt(q,guest,Text().SourceHash));
        Assert.False(repo.HasAttempt(q,guest,Text(Other).SourceHash));
        Assert.False(repo.HasAttempt(q,guest,null));
        var distinct = repo.UpsertPreference(Song,album with { AlbumId=13 },QqMusic,null,true,false);
        Assert.NotEqual(q.AlbumKey,distinct.AlbumKey);
        Assert.Null(repo.FindForTrack(Song));
        Assert.Equal(2,repo.GetAllPreferences().Count);
    }

    [Fact]
    public void LocalNamesDoNotCrossArtistsOrDurationConflicts()
    {
        var p = Set();
        Assert.Null(repo.FindForTrack(Song with { Artist="Other artist" }));
        Assert.Null(repo.FindForTrack(Song with { DurationMs=18000 }));
        Assert.Null(repo.FindForTrack(Song with { Album="" }));
        Assert.Equal(p,repo.FindForTrack(Song with { Title="Track two",Artist="Own artist feat. Guest" }));
        Assert.Equal(-1L,AlbumSourceInfo.DurationBucket(double.NaN));
        Assert.Equal(10L,AlbumSourceInfo.DurationBucket(10000));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("static")]
    [InlineData("fallback")]
    [InlineData("instrumental")]
    [InlineData("unreliable")]
    [InlineData("same")]
    [InlineData("different")]
    public async Task BatchCommitsCompletePair(string scenario)
    {
        if (scenario is "static" or "fallback") lyrics.Save(Song,"local","local" +
            (scenario=="fallback" ? LyricsBinding.StaticFallbackSourceSuffix : ""),false,plain:true);
        if (scenario=="empty") { lyrics.Save(Song,Raw,"old",false); lyrics.RestoreAutomatic(Song); }
        if (scenario=="instrumental") lyrics.Save(Song,"","test",false,true);
        if (scenario=="unreliable") lyrics.Save(Song,"[00:01]a","test",false);
        if (scenario=="same") lyrics.Save(Song,Raw,"prior",false);
        if (scenario=="different") lyrics.Save(Song,Other,"prior",false);
        var before = lyrics.FindReadOnly(Song);
        var p = Set();
        var result = await Run(p);
        Assert.True(result.Updated,result.ToString());
        var b = lyrics.FindReadOnly(Song)!;
        Assert.Equal(Raw,b.Raw);
        Assert.True(b.Manual && lyrics.IsAlbumAppliedBinding(b.Id));
        Assert.Null(lyrics.FindEligibleAlbumAnchor(Song));
        Assert.False(lyrics.HasManualNetEaseAlbumAnchor(Song));
        Assert.True(repo.IsAlbumAppliedTranslation(Song,Parse(Raw),result.Revision));
        Assert.True(repo.HasAttempt(p,Song,null));
        Assert.True(repo.HasAttempt(p,Song,result.RawHash));
        if (scenario=="same") Assert.Equal(before!.Id,b.Id);
        Assert.False((await Run(p)).Updated);
    }

    [Fact]
    public void IdenticalReturnAfterReopenRetainsRevisionAndForeignKeys()
    {
        var a = Pair(Set(QqMusic),Qq(),Text());
        var first = repo.CommitAlbumNewPair(a,default);
        Assert.True(first.Updated);
        var second = repo.CommitAlbumDifferentOriginalPair(Pair(Set(),Net(Song,Other).OriginalCandidate,Text(Other)),default);
        Assert.True(second.Updated);
        Assert.False(lyrics.IsAlbumAppliedBinding(first.BindingId!));
        repo.Dispose();
        repo = new(Root);
        var third = repo.CommitAlbumDifferentOriginalPair(Pair(Set(QqMusic),Qq(),a.Translation!),default);
        Assert.True(third.Updated);
        Assert.Equal(first.Revision,third.Revision);
        Assert.True(repo.SaveManualSelection(Song,Parse(Raw),a.Translation!,first.Revision));
        Assert.False(repo.IsAlbumAppliedTranslation(Song,Parse(Raw),first.Revision));
        Assert.True(repo.CommitAlbumDifferentOriginalPair(Pair(Set(),Net(Song,Other).OriginalCandidate,Text(Other)),default).Protected);
        lyrics.RestoreAutomatic(Song);
        Assert.False(lyrics.IsAlbumAppliedBinding(third.BindingId!));
    }

    [Fact]
    public async Task SameRawDifferentProviderUpdatesEvidenceAndKeepsBinding()
    {
        var seed = await engine.ApplySeedLyricsAsync(Song,Net(Song).OriginalCandidate,LyricsOnly,default);
        Assert.True(lyrics.HasManualNetEaseAlbumAnchor(Song));
        Assert.Equal(seed.BindingId,lyrics.FindEligibleAlbumAnchor(Song)!.Id);
        var result = repo.CommitAlbumSameOriginal(Pair(Set(QqMusic),Qq(),Text()),true,null,default);
        Assert.True(result.Updated);
        Assert.Equal(seed.BindingId,result.BindingId);
        Assert.Equal("QqMusic",JsonSerializer.Deserialize<CommunityOriginal>(lyrics.FindReadOnly(Song)!.ProviderJson!)!.Provider);
        Assert.False(lyrics.HasManualNetEaseAlbumAnchor(Song));
    }

    [Fact]
    public void TriggerFailureRollsBackBothDatabases()
    {
        var before = lyrics.Save(Song,Raw,"previous",false);
        var p = Set(QqMusic);
        Sql("translations.db","CREATE TRIGGER reject_pair BEFORE INSERT ON Translations BEGIN SELECT RAISE(ABORT,'fixture'); END");
        Assert.Throws<SqliteException>(() => repo.CommitAlbumSameOriginal(Pair(p,Qq(),Text()),true,null,default));
        Assert.Equal(before,lyrics.FindReadOnly(Song));
        Assert.False(lyrics.IsAlbumAppliedBinding(before.Id));
        Assert.False(repo.HasAttempt(p,Song,null));
    }

    [Theory]
    [InlineData("offset")]
    [InlineData("translation")]
    [InlineData("sameManual")]
    [InlineData("restored")]
    [InlineData("cleared")]
    [InlineData("attempt")]
    [InlineData("late")]
    public async Task ChangesDuringRequestWin(string change)
    {
        var before = lyrics.Save(Song,Other,"local",false);
        var p = Set();
        bool live = true;
        stub.During = () =>
        {
            switch (change)
            {
                case "offset": lyrics.SetOffset(before.Id,500); break;
                case "translation": repo.Save(Song,Text(Other),true); break;
                case "sameManual": lyrics.Save(Song,Other,"manual",true); break;
                case "restored": lyrics.RestoreAutomatic(Song); repo.RecordIndividualOverride(Song,true,null); break;
                case "cleared": repo.ClearPreference(p.AlbumKey); Assert.NotEqual(p.PreferenceId,Set().PreferenceId); break;
                case "attempt": repo.RecordIndividualOverride(Song,true,null); break;
                case "late": live = false; break;
            }
        };
        var result = await engine.ApplyTrackForBatchAsync(Song,new(p,LyricsAndTranslation,()=>live),default);
        Assert.False(result.Updated);
        var after = lyrics.FindReadOnly(Song);
        if (change=="restored")
        {
            Assert.Null(after);
            Assert.False((await engine.TryApplyOriginalPreferenceOnPlaybackAsync(Song,default)).Updated);
        }
        else Assert.Equal(Other,after!.Raw);
        if (change=="offset") Assert.Equal(500,after!.OffsetMs);
        Assert.Null(repo.FindActive(Song,Parse(Raw)));
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("ttml")]
    [InlineData("offset")]
    [InlineData("instrumental")]
    [InlineData("translation")]
    public async Task BatchCannotAdoptPersonalData(string kind)
    {
        var b = lyrics.Save(Song,Raw,kind=="ttml" ? "Apple Music · 本机 TTML" : "own",kind is "manual" or "instrumental",
            instrumental:kind=="instrumental");
        if (kind=="offset") lyrics.SetOffset(b.Id,200);
        if (kind=="translation") repo.Save(Song,Text(),true);
        var p = Set();
        Assert.True((await Run(p)).Protected);
        Assert.False(lyrics.IsAlbumAppliedBinding(b.Id));
        Assert.Equal(b.Id,lyrics.FindReadOnly(Song)!.Id);
    }

    [Fact]
    public async Task TranslationOnlyAutomaticallyObtainsOriginalAndHonorsVisibility()
    {
        var p = Set();
        Assert.False((await engine.TryApplyTranslationPreferenceOnPlaybackAsync(Song,false,default)).Updated);
        Assert.Equal(0,stub.Calls);
        var result = await engine.TryApplyTranslationPreferenceOnPlaybackAsync(Song,true,default);
        Assert.True(result.Updated,result.ToString());
        var b = lyrics.FindReadOnly(Song)!;
        Assert.False(b.Manual || lyrics.IsAlbumAppliedBinding(b.Id));
        Assert.False(repo.HasAttempt(p,Song,null));
        Assert.True(repo.HasAttempt(p,Song,result.RawHash));
        lyrics.Save(Song,Other,"local",true);
        Assert.False(repo.HasAttempt(p,Song,Text(Other).SourceHash));
    }

    [Fact]
    public async Task NoTranslationStillLocksReliableOriginal()
    {
        stub.NoTranslation = true;
        var p = Set();
        Assert.True((await Run(p)).Updated);
        Assert.True(lyrics.FindReadOnly(Song)!.Manual);
        Assert.Null(repo.FindActive(Song,Parse(Raw)));
    }

    [Fact]
    public async Task FailedNetworkCanRetryButConfirmedMissIsRemembered()
    {
        var p = Set();
        stub.Offline = true;
        Assert.Equal(TransientError,(await Run(p)).Status);
        Assert.False(repo.HasAttempt(p,Song,null));
        stub.Offline = false;
        stub.Empty = true;
        Assert.Equal(NotFound,(await Run(p)).Status);
        Assert.True(repo.HasAttempt(p,Song,null));
        Assert.Equal(NotRequired,(await Run(p)).Status);
        Assert.Equal(2,stub.Calls);
    }

    [Fact]
    public void TruncatedSwitchIsRefused()
    {
        var raw = Raw + "\n[00:08.5]Another verse\n[00:09]Last verse";
        lyrics.Save(Song,raw,"existing",false);
        Assert.True(TranslationRepository.Reliable(Song,lyrics.FindReadOnly(Song)));
        Assert.False(repo.CommitAlbumDifferentOriginalPair(Pair(Set(QqMusic),Qq(Other),Text(Other)),default).Updated);
        Assert.Equal(raw,lyrics.FindReadOnly(Song)!.Raw);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryManualCandidateCapturesSourceAndTargetRevision(bool same)
    {
        var local = same ? Raw : Raw.Replace("[00:01]","[00:01.000]");
        lyrics.Save(Song,local,"own",false);
        repo.Save(Song,Text());
        using var net = new NetEaseTranslationProvider();
        var android = new AndroidTranslationLookup(Root,new TranslationWorkflow(Root,stub),
            new AndroidAnchoredAlbumLookup(net),lookup,new AppLog(Root));
        var search = await android.SearchManualAsync(Song,Song,CommunityTranslationSource.NetEase,default);
        var candidate = Assert.Single(search.Results.Candidates);
        var revision = repo.FindActive(Song,Parse(Raw))!.Revision;
        if (same)
        {
            Assert.NotNull(candidate.SameOriginalSource);
            Assert.Null(search.BlockReasonForSameOriginal(candidate));
            Assert.Equal(revision,search.ExpectedRevision);
            Assert.True((await engine.ApplySeedTranslationAsync(Song,candidate,search.AlbumExpectation,true,default)).Updated);
        }
        else
        {
            Assert.NotNull(candidate.Paired);
            Assert.Equal(revision,search.Targets[candidate.Paired].ExpectedRevision);
            Assert.True((await engine.ApplySeedPairedTranslationAsync(Song,candidate.Paired,search.AlbumExpectation,revision,default)).Updated);
        }
    }

    [Fact]
    public async Task FullSnapshotKeepsPreferencesWhileMergeDoesNotTransferOwnership()
    {
        var p = Set();
        var result = await Run(p);
        Assert.True(result.Updated);
        var archive = Path.Combine(folder.FullName,"archive");
        var restore = Path.Combine(folder.FullName,"restored");
        var merge = Path.Combine(folder.FullName,"merged");
        PersonalLibraryArchive.Export(Root,archive);
        PersonalLibraryArchive.Restore(archive,restore);
        using var restored = new TranslationRepository(restore,true);
        Assert.Equal(p,restored.FindForTrack(Song));
        Assert.True(restored.IsAlbumAppliedTranslation(Song,Parse(Raw),result.Revision));
        DesktopLyricsImport.Import(archive,merge);
        using var merged = new TranslationRepository(merge,true);
        using var originals = new LyricsRepository(Path.Combine(merge,"lyrics.db"),true);
        var mergedPref = merged.FindForTrack(Song);
        Assert.NotNull(mergedPref);
        Assert.Equal(p.LyricsSource,mergedPref!.LyricsSource);
        Assert.Equal(p.TranslationSource,mergedPref.TranslationSource);
        Assert.True(merged.HasAttempt(mergedPref,Song,null));
        Assert.True(merged.HasAttempt(mergedPref,Song,result.RawHash));
        Assert.False(originals.IsAlbumAppliedBinding(originals.FindReadOnly(Song)!.Id));
        Assert.False(merged.IsAlbumAppliedTranslation(Song,Parse(Raw),merged.FindActive(Song,Parse(Raw))!.Revision));
    }

    [Fact]
    public void LegacyReadOnlyDatabasesHaveNoOwnership()
    {
        lyrics.Save(Song,Raw,"own",true);
        Sql("lyrics.db","DROP TABLE AlbumAppliedBindings");
        Sql("translations.db","DROP TABLE AlbumSourcePreferences;DROP TABLE AlbumAppliedTranslations;DROP TABLE AlbumSourceAttempts;DROP TABLE AlbumSourceKnownTracks");
        using var old = new LyricsRepository(Db,true);
        using var translations = new TranslationRepository(Root,true);
        Assert.NotNull(old.FindEligibleAlbumAnchor(Song));
        Assert.False(old.IsAlbumAppliedBinding("none"));
        Assert.Null(translations.FindForTrack(Song));
        Assert.False(translations.IsAlbumAppliedTranslation(Song,Parse(Raw),"none"));
    }

    [Fact]
    public async Task TransientFailureDoesNotAdvanceCompletedAndRetrySkipsSucceededTracks()
    {
        var second = Song with { Title="Track two" };
        var third = Song with { Title="Track three" };
        var p = Set();
        stub.Empty = false;
        using var catalog = new AppleAlbumCatalog(new Http(_=>new {resultCount=0,results=Array.Empty<object>()}));
        var seed = await engine.ApplySeedLyricsAsync(Song,Net(Song).OriginalCandidate,LyricsOnly,default);
        Assert.True(seed.Updated);
        stub.During = () => { if (stub.Calls == 2) throw new HttpRequestException("temporary"); };
        // Track two succeeds; track three throws transient error on first pass.
        var first = await engine.ApplyAlbumBatchAsync(Song,new(seed.Preference!,LyricsOnly),catalog,[second,third],default);
        Assert.Equal(3,first.Total);
        Assert.Equal(2,first.Completed);
        Assert.Equal(1,first.Updated);
        Assert.Equal(1,first.Failed);
        Assert.Equal(0,first.NotFound);
        Assert.True(repo.HasAttempt(seed.Preference!,second,null));
        Assert.False(repo.HasAttempt(seed.Preference!,third,null));

        stub.During = null;
        stub.Calls = 0;
        var retry = await engine.ApplyAlbumBatchAsync(Song,new(seed.Preference!,LyricsOnly),catalog,[second,third],default);
        Assert.Equal(3,retry.Total);
        Assert.Equal(3,retry.Completed);
        Assert.Equal(1,retry.Updated);
        Assert.Equal(0,retry.Failed);
        Assert.Equal(0,retry.NotFound);
        Assert.Equal(1,stub.Calls);
        Assert.True(repo.HasAttempt(seed.Preference!,third,null));
    }

    [Fact]
    public void JobStoreInspectDistinguishesNoneValidExpiredAndInvalid()
    {
        var p = Set();
        var store = new AlbumApplyJobStore(Root);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(AlbumApplyJobInspectionStatus.None,store.Inspect(p,now).Status);

        var job = new PersistedAlbumApplyJob(Song,p.AlbumKey,p.PreferenceId,p.LyricsGeneration,p.TranslationGeneration,
            LyricsAndTranslation,true,now,Guid.NewGuid());
        store.Save(job);
        Assert.Equal(AlbumApplyJobInspectionStatus.Valid,store.Inspect(p,now.AddHours(24)).Status);
        Assert.Equal(AlbumApplyJobInspectionStatus.Expired,store.Inspect(p,now.AddHours(25)).Status);
        Assert.Equal(AlbumApplyJobInspectionStatus.Invalid,store.Inspect(p with { LyricsGeneration=p.LyricsGeneration+1 },now).Status);
        Assert.Equal(AlbumApplyJobInspectionStatus.Invalid,store.Inspect(null,now).Status);
        Assert.Equal(AlbumApplyJobInspectionStatus.Invalid,store.Inspect(p,now.AddMinutes(-5)).Status);
        Assert.Null(store.ReadValid(p,now.AddHours(25)));
    }

    [Fact]
    public async Task ApplySeedLyricsRejectsStaleExpectationWithoutOverwritingBinding()
    {
        var initial = lyrics.Save(Song,Raw,"initial",false);
        var stale = repo.CaptureAlbumExpectation(lyrics,Song);
        Assert.Equal(initial.Id,stale.Binding?.Id);
        var concurrent = lyrics.Save(Song,Other,"concurrent",true);
        var result = await engine.ApplySeedLyricsAsync(Song,Net(Song).OriginalCandidate,LyricsOnly,default,expected:stale);
        Assert.False(result.Updated);
        Assert.Equal(Mismatch,result.Status);
        Assert.Equal(concurrent.Id,lyrics.FindReadOnly(Song)?.Id);
        Assert.Equal(Other,lyrics.FindReadOnly(Song)?.Raw);
    }
}
