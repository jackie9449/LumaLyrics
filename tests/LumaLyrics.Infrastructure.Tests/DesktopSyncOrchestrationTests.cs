using System.Net;
using System.Text;
using System.Text.Json;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class DesktopSyncOrchestrationTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("luma-sync-");
    static readonly Track Song = new("Own song", "Own artist", "Own album", 10000);
    const string Original = "[00:01]We sail home\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Local = "[00:01]We sail away\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Chinese = "[00:01]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:08]星光为我们引路";
    readonly LyricsRepository lyrics;
    readonly TranslationRepository translations;
    static LyricsDocument Parse(string raw) => new LrcParser().Parse(raw);
    static ChineseTranslation Text(string original = Original) =>
        TranslationAlignment.Align(Parse(original), Parse(original), Parse(Chinese), "fixture", "https://example.org/own")!;
    static readonly TranslationCandidate Candidate = new(42, Song, Original, Chinese, "https://example.org/own");

    readonly ResilientLyricsProvider provider = new();
    readonly NetEaseTranslationProvider net = new();
    readonly Provider direct = new();
    readonly LibraryQueueItem member = new("fixture","id",Song);
    readonly LibrarySnapshot library = new("fixture",1,[new LibraryTrack("id",Song)],"own");
    string QueuePath => Path.Combine(root.FullName,"pending-individual-overrides.json");
    AlbumOperationCoordinator Ops() => new(root.FullName,applier);
    readonly AlbumSourceApplier applier;
    readonly CommunityTranslationLookup community;
    CommunityTranslationService Service(CommunityTranslationLookup lookup) =>
        new(root.FullName,new(root.FullName,direct),new(net),lookup);

    public DesktopSyncOrchestrationTests()
    {
        lyrics = new(Path.Combine(root.FullName,"lyrics.db"));
        translations = new(root.FullName);
        lyrics.SyncLibrary(library);
        community = new(direct,new Responses(false));
        applier = new(root.FullName,provider,community);
    }

    AlbumSourcePreference Preference() => translations.UpsertPreference(Song,null,
        AlbumLyricSource.NetEase,AlbumLyricSource.NetEase,true,true);

    [Fact]
    public async Task BackupAndIndividualWritesShareBothGates()
    {
        var p = Preference();
        var ops = Ops();
        var other = Song with { Title="Second" };
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var export = ops.RunWithBackupLockAsync(_ => resume.Task);
        Assert.Same(applier.Coordinator,ops.InnerDbGate);
        Assert.Equal(0,ops.InnerDbGate.CurrentCount);
        Assert.Equal(0,ops.OperationGate.CurrentCount);
        var write = ops.RunIndividualAsync(_ => Task.FromResult(2),_ => [new(Song,true,"hash"),new(other,true)]);
        Assert.False(write.IsCompleted);
        resume.SetResult(true);
        Assert.True(await export);
        Assert.Equal(2,await write.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(translations.HasAttempt(p,Song,null));
        Assert.True(translations.HasAttempt(p,Song,"hash"));
        Assert.True(translations.HasAttempt(p,other,null));
        await ops.OperationGate.WaitAsync();
        try
        {
            await ops.RequireOverridesFlushedAsync();
            await applier.ClearPreferenceAsync(p.AlbumKey).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { ops.OperationGate.Release(); }
        Assert.Null(translations.FindForTrack(Song));
    }

    [Fact]
    public async Task CorruptQueueFailsClosedWithoutOverwrite()
    {
        File.WriteAllText(QueuePath,"[broken");
        var ops = Ops();
        Assert.True(ops.HasPendingOverrideProtection);
        Assert.False(await ops.EnsureOverridesFlushedAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => ops.RunWithBackupLockAsync(_ => Task.FromResult(1)));
        Assert.Equal("[broken",File.ReadAllText(QueuePath));
    }

    [Fact]
    public async Task ReplayMatchesBothGenerationsAndIdentity()
    {
        var p = Preference();
        var valid = new PendingIndividualOverride(Song,false,"current",p.PreferenceId,p.LyricsGeneration,
            p.TranslationGeneration,DateTimeOffset.UtcNow);
        File.WriteAllText(QueuePath,JsonSerializer.Serialize(new[] { valid,
            valid with { TranslationOriginalHash="lyrics", ExpectedLyricsGeneration=0 },
            valid with { TranslationOriginalHash="text", ExpectedTranslationGeneration=0 },
            valid with { TranslationOriginalHash="id", ExpectedPreferenceId="old" } }));
        var ops = Ops();
        Assert.Equal(4,ops.PendingIndividualOverrideCount);
        Assert.True(await ops.RunWithBackupLockAsync(_ => Task.FromResult(translations.HasAttempt(p,Song,"current"))));
        foreach (var hash in new[]{"lyrics","text","id"}) Assert.False(translations.HasAttempt(p,Song,hash));
        Assert.False(File.Exists(QueuePath));
        Assert.False(ops.HasPendingOverrideProtection);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRegistrationSurvivesDiskOrMemoryFallback(bool memory)
    {
        var p = Preference();
        var ops = Ops();
        if (memory) Directory.CreateDirectory(QueuePath);
        Sql("translations.db","CREATE TRIGGER fail BEFORE INSERT ON AlbumSourceAttempts BEGIN SELECT RAISE(FAIL,'test'); END;");
        ops.RunIndividualSync(() => true,_ => [new(Song,true,"both")]);
        Assert.True(ops.HasPendingOverrideProtection);
        if (memory) Directory.Delete(QueuePath);
        else ops = Ops();
        Assert.Equal(1,ops.PendingIndividualOverrideCount);
        Sql("translations.db","DROP TRIGGER fail");
        Assert.True(await ops.EnsureOverridesFlushedAsync());
        Assert.True(translations.HasAttempt(p,Song,null));
        Assert.True(translations.HasAttempt(p,Song,"both"));
    }

    [Fact]
    public void ResumeRequiresLiveIdentitySourceAndAge()
    {
        var p = Preference();
        var store = new AlbumApplyJobStore(root.FullName);
        var now = DateTimeOffset.UtcNow;
        var job = new PersistedAlbumApplyJob(Song,p.AlbumKey,p.PreferenceId,p.LyricsGeneration,p.TranslationGeneration,
            AlbumSourceApplyMode.LyricsAndTranslation,true,now,Guid.NewGuid());
        store.Save(job);
        Assert.Equal(job,store.ReadValid(p,now.AddHours(24)));
        Assert.Null(store.ReadValid(p,now.AddHours(25)));
        Assert.Null(store.ReadValid(p with { TranslationSource=AlbumLyricSource.Lrclib }));
        Assert.Null(store.ReadValid(p with { LyricsGeneration=0 }));
        Assert.Null(store.ReadValid(p with { TranslationGeneration=0 }));
        var next = job with { JobInstanceId=Guid.NewGuid() };
        store.Save(next);
        Assert.False(store.DeleteJob(job.JobInstanceId));
        Assert.Equal(next,store.ReadJob());
        Assert.True(store.DeleteJob(next.JobInstanceId));
    }

    [Theory]
    [InlineData(true,false,true)]
    [InlineData(false,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    [InlineData(false,false,false)]
    public async Task CommunityBeforeReplacement(bool qq,bool machine,bool allow)
    {
        var binding = lyrics.Save(Song,Local,"automatic",false);
        if (machine) translations.SaveMissing(Song,Text(Local) with { PlatformMachine=true });
        using var sources = new CommunityTranslationLookup(direct,new Responses(qq));
        using var gate = new SemaphoreSlim(0,1);
        var task = Service(sources).PrepareAsync(lyrics,translations,Song,Parse(Local),Text(Local).SourceHash,
            null,allow,default,member,gate);
        Assert.False(task.IsCompleted);
        Assert.Equal(0,direct.Requests);
        gate.Release();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(10));
        bool replaced = allow && !machine && !qq;
        Assert.Equal(replaced,result.OriginalReplaced);
        Assert.Equal(qq || replaced,result.Saved);
        Assert.Single(result.UpdatedCandidates!);
        Assert.Equal(1,direct.Requests);
        Assert.Equal(!replaced,lyrics.FindReadOnly(Song)!.Id == binding.Id);
        if (qq) Assert.False(translations.Find(Song,Parse(Local))!.PlatformMachine);
        Assert.Equal(1,gate.CurrentCount);
    }

    [Fact]
    public async Task MissingMemberAndEmptyCandidatesPreventReplacement()
    {
        var binding = lyrics.Save(Song,Local,"automatic",false);
        var service = Service(community);
        foreach (var target in new[]{member with { PersistentId="gone" },member})
        {
            var result = await service.PrepareAsync(lyrics,translations,Song,Parse(Local),Text(Local).SourceHash,
                target == member ? [] : [Candidate],true,default,target);
            Assert.False(result.OriginalReplaced);
            Assert.False(result.Saved);
        }
        Assert.Equal(0,direct.Requests);
        Assert.Equal(binding.Id,lyrics.FindReadOnly(Song)!.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckedManualSelectionRejectsStaleMemberAndBinding(bool pair)
    {
        var binding = lyrics.Save(Song,Local,"automatic",false);
        bool Select(LibraryQueueItem target,string id) => pair
            ? translations.SaveManualPair(Song,PairedOriginalSnapshot.Capture(binding),null,Original,"QQ #42",
                CommunityOriginal.Create(CommunityTranslationSource.QqMusic,"42",Song,Original),Text(),null,default,target,id)
            : translations.SaveManualSelectionChecked(Song,Parse(Local),Text(Local),null,target,id);
        Assert.False(Select(member,"wrong"));
        Assert.False(Select(member with { PersistentId="wrong" },binding.Id));
        Assert.True(Select(member,binding.Id));
        Assert.False(Select(member,binding.Id));
        Assert.True(translations.FindActive(Song,Parse(pair ? Original : Local))!.Record.Manual);
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(false,false)]
    public async Task BatchOnlyRequeuesUnlockedMachine(bool manual,bool platform)
    {
        lyrics.Save(Song,Original,"manual",true);
        var machine = platform ? Text() with { PlatformMachine=true }
            : Text() with { SourceUrl="local:argos/en-zh", Draft=true };
        if (manual) translations.SaveManualSelection(Song,Parse(Original),machine,null);
        else translations.SaveMissing(Song,machine);
        await new TranslationPreparation(root.FullName,direct).PrepareAsync(library,lyrics,translations,default,maximum:0);
        translations.MarkPrepared(Song,machine);
        int calls=0;
        var worker = new TranslationPreparation(root.FullName,direct,Service(community),
            (_,_) => { calls++; return Task.FromResult(false); },applier.Coordinator);
        await worker.PrepareAsync(library,lyrics,translations,default);
        Assert.Equal(manual ? 0 : 1,calls);
        Assert.Equal(manual,OfflineTranslationWorkflow.IsMachine(translations.Find(Song,Parse(Original))!));
        Assert.Equal(0,translations.RequeueMachineTranslations());
    }

    sealed class UnexpectedLookup : ILyricsProvider
    {
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track,CancellationToken token) =>
            throw new InvalidOperationException("unexpected lookup");
    }

    [Fact]
    public async Task PreferenceHitSkipsRegularPrefetch()
    {
        int hits=0;
        var worker = new LibraryPrefetcher(Path.Combine(root.FullName,"lyrics.db"),new UnexpectedLookup(),
            pacing:TimeSpan.Zero,albumPreferenceLookup:(track,current,_) =>
            {
                Assert.True(current());
                hits++;
                lyrics.Save(track,Original,"album",true);
                return Task.FromResult(true);
            });
        await worker.RunAsync(library,default);
        Assert.Equal(1,hits);
        Assert.Equal(Original,lyrics.FindReadOnly(Song)!.Raw);
    }

    object? Sql(string file, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(root.FullName, file), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    sealed class Provider(TranslationCandidate? candidate = null) : ITranslationProvider
    {
        public int Requests;
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token)
        {
            Requests++;
            return Task.FromResult<IReadOnlyList<TranslationCandidate>>([candidate ?? Candidate]);
        }
    }

    sealed class EmptyCatalog(Action called) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            called();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"resultCount":0,"results":[]}""") });
        }
    }

    [Fact]
    public async Task DirectThenAnchorThenAlternatesThenPair()
    {
        lyrics.Save(Song,Local,"automatic",false);
        lyrics.Save(Song with { Title="Anchor" },Original,"manual",true,
            providerJson:"""{"Provider":"NetEase","CatalogAlbumId":42}""");
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var anchor = new NetEaseTranslationProvider(new Responses(false),TimeSpan.Zero,
            new EmptyCatalog(() => events.Enqueue("anchor:" + direct.Requests)));
        using var sources = new CommunityTranslationLookup(direct,new Responses(false,events.Enqueue));
        var service = new CommunityTranslationService(root.FullName,new(root.FullName,direct),new(anchor),sources);
        var result = await service.PrepareAsync(lyrics,translations,Song,Parse(Local),Text(Local).SourceHash,
            null,true,default,member,applier.Coordinator);
        Assert.True(result.OriginalReplaced);
        Assert.Equal(new[]{"anchor:1","api.amll.dev","c.y.qq.com","mobiles.kugou.com"},events.Distinct().ToArray());
        Assert.Equal(1,direct.Requests);
    }

    sealed class Responses(bool qq, Action<string>? seen=null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            seen?.Invoke(request.RequestUri!.Host);
            object body = request.RequestUri!.Host switch
            {
                "api.amll.dev" => new { status = 200, data = new { items = Array.Empty<object>() } },
                "c.y.qq.com" => new { code = 0, data = new { song = new { list = qq ? new object[] {
                    new { songid = 42, songmid = "QQ42", songname = Song.Title, albumname = Song.Album,
                        singer = new[] { new { name = Song.Artist } }, interval = 10 } } : [] } } },
                "u.y.qq.com" => new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0, lyric = Local, trans = Chinese } } },
                "mobiles.kugou.com" => new { status = 1, data = new { info = Array.Empty<object>() } },
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
        }
    }

    public void Dispose()
    {
        provider.Dispose();
        net.Dispose();
        community.Dispose();
        lyrics.Dispose();
        translations.Dispose();
        using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=Path.Combine(root.FullName,"lyrics.db"), Mode=SqliteOpenMode.ReadWriteCreate
        }.ToString());
        SqliteConnection.ClearPool(pool);
        root.Delete(true);
    }
}
