using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json.Nodes;
namespace LumaLyrics.Infrastructure.Tests;
public sealed class LyricsPolicyTests:IDisposable
{
    readonly string root=Path.Combine(Path.GetTempPath(),"Luma-policy-"+Guid.NewGuid().ToString("N"));
    string Db=>Path.Combine(root,"lyrics.db");
    static readonly Track Song=new("Own tail fixture","Own author","Own album",479000);
    public LyricsPolicyTests()=>Directory.CreateDirectory(root);
    void Sql(string sql){using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Db,Pooling=false}.ToString());db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    void Seed(){using var repo=new LyricsRepository(Db);repo.SyncLibrary(new("own",2,[new("one",Song),new("two",Song with{Title="Own manual"})],"own"));repo.Save(Song with{Title="Own manual"},"Own text","manual",true,plain:true);}
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(34)]
    [InlineData(35)]
    [InlineData(36)]
    public void UpgradeInvalidatesOldFailuresOnceAndPreservesManualData(int previousPolicy)
    {
        Seed();
        using(var writer=new LyricsRepository(Db))writer.RememberFailure(Song);
        if(previousPolicy==0)Sql("DELETE FROM LyricsPolicyState; DELETE FROM LookupFailurePolicy;");
        else Sql($"UPDATE LyricsPolicyState SET PolicyVersion={previousPolicy}; UPDATE LookupFailurePolicy SET PolicyVersion={previousPolicy};");
        Sql("UPDATE LibraryTracks SET State='Incomplete',Detail='old heuristic',RetryUtc='2099' WHERE PersistentId='one';");
        using(var read=new LyricsRepository(Db,true))Assert.False(read.HasFailure(Song));
        using(var repo=new LyricsRepository(Db)){Assert.Equal(1,repo.RequeuedForPolicy);Assert.False(repo.HasFailure(Song));Assert.True(repo.FindReadOnly(Song with{Title="Own manual"})!.Manual);repo.RememberFailure(Song);Assert.True(repo.HasFailure(Song));}
        using(var reopened=new LyricsRepository(Db)){Assert.Equal(0,reopened.RequeuedForPolicy);Assert.True(reopened.HasFailure(Song));}
    }

    [Fact]
    public void MislocalizedAlbumRepairUpdatesCachedAndPendingMembersAndPreservesManualRows()
    {
        const string source = "android:album:pacific";
        var cached = new Track("Beach Boys", "ウィーザー", "Pacific Daydream", 231000);
        var pending = cached with { Title = "Feels Like Summer", DurationMs = 195000 };
        var locked = cached with { Title = "Manual binding" };
        var manual = cached with { Title = "Manual row" };
        var cachedLatin = cached with { Artist = "Weezer" };
        var pendingLatin = pending with { Artist = "Weezer" };
        using var repo = new LyricsRepository(Db);
        repo.SyncLibrary(new(source, 4, [new("cached", cached), new("pending", pending), new("locked", locked),
            new("manual", manual)], "fixture"));
        repo.Save(cachedLatin, "[00:04]First\n[01:00]Second\n[02:00]Third", "fixture", manual: false);
        var binding = repo.Save(locked, "Preserved original", "fixture", manual: true, plain: true);
        repo.SetOffset(binding.Id, 425);
        repo.SetLibraryState(new(source, "pending", pending), "Error", "retry");
        repo.SetLibraryState(new(source, "locked", locked), "Error", "manual binding still exists");
        repo.SetLibraryState(new(source, "manual", manual), "Manual", "explicit row");
        Sql("""
            INSERT INTO LibraryTracks(Source,PersistentId,Title,Artist,Album,Duration,Fingerprint,Active)
            SELECT Source,'orphan',Title,Artist,Album,Duration,Fingerprint,1 FROM LibraryTracks WHERE PersistentId='cached';
            """);
        foreach (var track in new[] { cached, cachedLatin, pending, pendingLatin }) repo.RememberFailure(track);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM LibrarySyncState"));
        using (var read = new LyricsRepository(Db, readOnly: true))
        {
            Assert.True(read.HasPotentialMislocalizedAlbumTracks());
            Assert.Throws<InvalidOperationException>(() => read.RepairMislocalizedAlbumTracks());
        }

        Assert.Equal(2, repo.RepairMislocalizedAlbumTracks([pendingLatin]));
        Assert.True(repo.IsCurrentLibraryMember(new(source, "cached", cachedLatin)));
        Assert.True(repo.IsCurrentLibraryMember(new(source, "pending", pendingLatin)));
        Assert.True(repo.IsCurrentLibraryMember(new(source, "locked", locked)));
        Assert.True(repo.IsCurrentLibraryMember(new(source, "manual", manual)));
        Assert.Equal(425, repo.FindReadOnly(locked)?.OffsetMs);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM LibraryTracks WHERE PersistentId='cached' AND State='Cached' AND LyricsKind='Synced' AND Detail IS NULL AND RetryUtc IS NULL"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM LibraryTracks WHERE PersistentId='pending' AND State='Pending' AND LyricsKind='' AND Detail='已校正专辑歌手名，等待重新获取' AND RetryUtc IS NULL"));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM LibraryTracks WHERE PersistentId='orphan' AND Artist='ウィーザー'"));
        Assert.Equal(0, Count("SELECT (SELECT COUNT(*) FROM LookupFailures)+(SELECT COUNT(*) FROM LookupFailurePolicy)"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM LibrarySyncState"));
        Assert.Equal(0, repo.RepairMislocalizedAlbumTracks());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MislocalizedAlbumRepairLeavesUncorroboratedOrAmbiguousArtistsUntouched(bool competingArtists)
    {
        const string source = "android:album:fixture";
        var song = new Track("夜の踊り子", "サカナクション", "sakanaction", 304000);
        using var repo = new LyricsRepository(Db);
        repo.SyncLibrary(new(source, 1, [new("one", song)], "fixture"));
        Track[] known = competingArtists
            ? [song with { Artist = "Artist One" }, song with { Artist = "Artist Two" }]
            : [song with { Artist = "Sakanaction", DurationMs = 120000 }, song with { Artist = "Sakanaction", Album = "Unrelated" }];

        Assert.True(repo.HasPotentialMislocalizedAlbumTracks());
        Assert.Equal(0, repo.RepairMislocalizedAlbumTracks(known));
        Assert.True(repo.IsCurrentLibraryMember(new(source, "one", song)));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM LibrarySyncState"));
    }
    [Fact]public void AnOldWriterCannotReuseANewPolicyStampWithADifferentExpiry()
    {
        Seed();using(var repo=new LyricsRepository(Db))repo.RememberFailure(Song);
        Sql("UPDATE LookupFailures SET ExpiresUtc='2099-01-01T00:00:00+00:00'");using var check=new LyricsRepository(Db,true);Assert.False(check.HasFailure(Song));
    }
    [Fact]public void StaleNativeMembershipRejectsLateAutomaticSave()
    {
        Seed();var expected=new LibraryQueueItem("own","one",Song);using var repo=new LyricsRepository(Db);repo.SyncLibrary(new("other",0,[],"own"));
        Assert.Throws<InvalidDataException>(()=>repo.Save(Song,"[00:01]Own line","Own",false,expectedLibrary:expected));Assert.Null(repo.FindReadOnly(Song));
    }
    [Fact]public void SameFingerprintAndNativeIdAreInsufficientAfterDurationChanges()
    {
        Seed();
        using var repo=new LyricsRepository(Db);
        var member=new LibraryQueueItem("own","one",Song);
        var changed=Song with{DurationMs=Song.DurationMs+1000};
        Assert.True(repo.IsCurrentLibraryMember(member));
        repo.SyncLibrary(new("own",1,[new("one",changed)],"own"));
        Assert.False(repo.IsCurrentLibraryMember(member));
        Assert.Throws<InvalidDataException>(()=>repo.Save(Song,"[00:01]Own line","Own",false,expectedLibrary:member));
        repo.RecordLookupFailure(Song,"stale failure",false,true,suppress:true,expectedLibrary:member);
        Assert.False(repo.HasFailure(changed));
    }
    [Fact]public void FailurePersistenceDoesNotDowngradeManualBindingOrOffset()
    {
        Seed();using var repo=new LyricsRepository(Db);var manual=repo.Save(Song,"Own manual body","manual",true,plain:true);repo.SetOffset(manual.Id,480);
        repo.RecordLookupFailure(Song,"时间戳超出歌曲时长",false,false,true);
        Assert.False(repo.HasFailure(Song));var kept=repo.FindReadOnly(Song)!;Assert.Equal(manual.Raw,kept.Raw);Assert.Equal(480,kept.OffsetMs);Assert.True(kept.Manual);
    }
    [Fact]public async Task WorkspaceCachesReasonsByRevisionAndClearsThemAfterSuccess()
    {
        Seed();using(var repo=new LyricsRepository(Db))repo.RecordLookupFailure(Song,"尾段较长且来源缺少全文对照，需手动确认",false,false,true);
        var catalog=new LibraryWorkspaceCatalog(root);var first=await catalog.ReadAsync("own",1,default);Assert.Contains("全文",first.Songs.Single(s=>s.Track==Song).Status.Reason);
        using(var repo=new LyricsRepository(Db))repo.Save(Song,"[00:01]We sail home\n[01:30]We follow the stars\n[04:30]We reach the distant shore","manual",true);
        var second=await catalog.ReadAsync("own",1,default);Assert.Null(second.Songs.Single(s=>s.Track==Song).Status.Reason);
    }
    [Fact]public void ReassessmentPreservesAnyExistingOriginalAndOffset()
    {
        Seed();using var repo=new LyricsRepository(Db);var existing=repo.Save(Song,"[00:01]Own earlier text","Own",false);repo.SetOffset(existing.Id,-250);
        var kept=repo.Save(Song,"[00:02]New proposed text","Own",false,expectedLibrary:new("own","one",Song),onlyIfMissing:true);
        Assert.Equal(existing.Id,kept.Id);Assert.Equal(existing.Raw,kept.Raw);Assert.Equal(-250,kept.OffsetMs);
    }
    [Fact]public void LibraryManualSaveRequiresExpectedBindingAndCurrentMember()
    {
        Seed();
        using var repo=new LyricsRepository(Db);
        var member=new LibraryQueueItem("own","one",Song);
        var first=repo.Save(Song,"[00:01]Own first manual line","Own",true,expectedLibrary:member);
        repo.SetOffset(first.Id,350);
        Assert.Throws<InvalidDataException>(()=>repo.Save(Song,"[00:02]Outdated choice","Own",true,expectedLibrary:member));
        Assert.Equal(350,repo.FindReadOnly(Song)!.OffsetMs);
        var replacement=repo.Save(Song,"[00:02]Own approved replacement","Own",true,expectedLibrary:member,expectedBindingId:first.Id);
        Assert.True(replacement.Manual);
        Assert.Equal(replacement.Id,repo.Save(Song,"[00:03]Automatic choice","Own",false).Id);
        repo.SyncLibrary(new("another library",0,[],"own"));
        Assert.Throws<InvalidDataException>(()=>repo.Save(Song,"[00:03]Stale choice","Own",true,expectedLibrary:member,expectedBindingId:replacement.Id));
        Assert.Equal(replacement.Id,repo.FindReadOnly(Song)!.Id);
    }
    [Fact]
    public void ManualInstrumentalBatchMarksEveryRecordingAndClearsFailures()
    {
        Seed();
        using var repo=new LyricsRepository(Db);
        var first=new LibraryQueueItem("own","one",Song);
        var second=new LibraryQueueItem("own","two",Song with{Title="Own manual"});
        var previous=repo.FindReadOnly(second.Track)!;
        repo.SetOffset(previous.Id,420);
        repo.SetLibraryState(first,"Incomplete","Own failure","Synced");
        repo.SetLibraryState(second,"Incomplete","Own failure","Synced");
        repo.RememberFailure(first.Track);
        repo.RememberFailure(second.Track);

        Assert.Empty(repo.SaveManualInstrumentalBatch([]));
        var saved=repo.SaveManualInstrumentalBatch([(second,previous.Id),(first,null)]);

        Assert.Equal(new[]{second,first},saved.Select(item=>item.Member));
        Assert.NotEqual(saved[0].Binding.Id,saved[1].Binding.Id);
        foreach(var (member,binding) in saved)
        {
            Assert.True(binding is {Manual:true,Instrumental:true,Plain:false,Raw:"",Source:"手动标记纯音乐",ProviderJson:null,OffsetMs:0});
            Assert.Equal(binding,repo.FindReadOnly(member.Track));
            Assert.False(repo.HasFailure(member.Track));
        }
        Assert.Equal(2,Count("SELECT COUNT(*) FROM LibraryTracks WHERE State='Manual' AND LyricsKind='Instrumental' AND RetryUtc IS NULL AND Detail IS NULL"));
        Assert.Equal(0,Count("SELECT (SELECT COUNT(*) FROM LookupFailures)+(SELECT COUNT(*) FROM LookupFailurePolicy)"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualInstrumentalBatchSharesOneBindingAcrossDuplicateRows(bool alreadyMapped)
    {
        using var repo=new LyricsRepository(Db);
        var first=new LibraryQueueItem("own","one",Song with{DurationMs=Song.DurationMs-2000});
        var second=new LibraryQueueItem("own","two",Song with{DurationMs=Song.DurationMs+2800});
        var different=new LibraryQueueItem("own","three",Song with{DurationMs=Song.DurationMs+9000});
        repo.SyncLibrary(new("own",3,[new("one",first.Track),new("two",second.Track),new("three",different.Track)],"own"));
        var previous=alreadyMapped?repo.Save(Song,"[00:01]Own original","Own",true):null;

        var saved=repo.SaveManualInstrumentalBatch([(first,previous?.Id),(second,previous?.Id),(first,previous?.Id),(different,null)]);

        Assert.Equal(new[]{first,second,first,different},saved.Select(item=>item.Member));
        Assert.Equal(saved[0].Binding,saved[1].Binding);
        Assert.Equal(saved[0].Binding,saved[2].Binding);
        Assert.NotEqual(saved[0].Binding.TrackId,saved[3].Binding.TrackId);
        if(alreadyMapped)Assert.Equal(previous!.TrackId,saved[0].Binding.TrackId);
        Assert.All(saved,item=>Assert.Equal(item.Binding,repo.FindReadOnly(item.Member.Track)));
        Assert.Equal(2,Count("SELECT COUNT(*) FROM Tracks"));
        Assert.Equal(2,Count("SELECT COUNT(*) FROM TrackLyricsBindings"));
        Assert.Equal(2,Count("SELECT COUNT(*) FROM LyricsDocuments WHERE Instrumental=1"));
        Assert.Equal(3,Count("SELECT COUNT(*) FROM LibraryTracks WHERE State='Manual' AND LyricsKind='Instrumental'"));
    }

    [Theory]
    [InlineData(false,"所选歌曲的原词已变化，请从歌曲列表重新打开手动查词。")]
    [InlineData(true,"写入前资料库成员已变化，未保存自动歌词。")]
    public void ManualInstrumentalBatchLeavesAllRowsUntouchedWhenLaterTargetIsStale(bool staleMembership,string message)
    {
        Seed();
        using var repo=new LyricsRepository(Db);
        var first=new LibraryQueueItem("own","one",Song);
        var second=new LibraryQueueItem("own","two",Song with{Title="Own manual"});
        var previous=repo.FindReadOnly(second.Track);
        repo.SetLibraryState(first,"Incomplete","Own failure");
        repo.RememberFailure(first.Track);
        var stale=staleMembership?second with{Track=second.Track with{DurationMs=second.Track.DurationMs+1000}}:second;

        var error=Assert.Throws<InvalidDataException>(()=>repo.SaveManualInstrumentalBatch([(first,null),(stale,staleMembership?previous?.Id:null)]));

        Assert.Equal(message,error.Message);
        Assert.Null(repo.FindReadOnly(first.Track));
        Assert.Equal(previous,repo.FindReadOnly(second.Track));
        Assert.True(repo.HasFailure(first.Track));
        Assert.Equal(0,Count("SELECT COUNT(*) FROM LyricsDocuments WHERE Instrumental=1"));
        Assert.Equal(1,Count("SELECT COUNT(*) FROM LibraryTracks WHERE PersistentId='one' AND State='Incomplete' AND RetryUtc IS NOT NULL AND Detail='Own failure'"));
    }

    int Count(string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Db,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        using var command=db.CreateCommand();
        command.CommandText=sql;
        return Convert.ToInt32(command.ExecuteScalar());
    }

    [Fact]public async Task ProviderOutageIsVisibleWithoutNegativeSuppression()
    {
        Seed();using(var repo=new LyricsRepository(Db))
        {
            repo.RememberFailure(Song);repo.RecordLookupFailure(Song,"来源暂不可用，尚未完成查询",true,true,true,expectedLibrary:new("own","one",Song));Assert.False(repo.HasFailure(Song));
        }
        var rows=await new LibraryWorkspaceCatalog(root).ReadAsync("own",1,default);
        Assert.Equal("来源暂不可用，尚未完成查询",rows.Songs.Single(s=>s.Track==Song).Status.Reason);
    }
    [Fact]
    public void MetadataInstrumentalCacheRequiresIntactEvidenceForTheSameRecording()
    {
        var track=Song with{Title="Own recording (Off-Vocal)"};
        var session=track with{Artist=track.Artist+" — "+track.Album,Album=""};
        var candidate=ExplicitInstrumentalMetadata.TryConfirm(session,[])!.Candidate;
        var binding=new LyricsBinding("b","t","",candidate.SourceLabel,false,0,true,ProviderJson:candidate.RawJson);
        Assert.True(LibraryPrefetcher.QualityOf(binding,session with{DurationMs=track.DurationMs+1000}));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{DurationMs=track.DurationMs+1001}));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{DurationMs=null}));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{Title="Own recording (off-vocal)"}));
        Assert.False(LibraryPrefetcher.QualityOf(binding,track with{Album="Unrelated album"}));
        Assert.False(LibraryPrefetcher.QualityOf(binding with{Raw="unexpected vocal text"},track));
        Assert.False(LibraryPrefetcher.QualityOf(binding with{Plain=true},track));
        Assert.False(LibraryPrefetcher.QualityOf(binding with{Instrumental=false},track));
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson="{\"provider\":\"Metadata\""},track));

        var provenance=JsonNode.Parse(candidate.RawJson)!.AsObject();
        var recording=provenance["track"]!.AsObject();
        recording["Title"]="Tampered title (Off-Vocal)";
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=provenance.ToJsonString()},track));
        recording["Title"]=track.Title;
        recording.Remove("DurationMs");
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=provenance.ToJsonString()},track));
        recording["DurationMs"]=track.DurationMs;
        provenance["kind"]="Other";
        Assert.False(LibraryPrefetcher.QualityOf(binding with{ProviderJson=provenance.ToJsonString()},track));

        var undated=track with{DurationMs=null};
        var unknownDuration=ExplicitInstrumentalMetadata.TryConfirm(undated,[])!.Candidate;
        Assert.True(LibraryPrefetcher.QualityOf(binding with{ProviderJson=unknownDuration.RawJson},track));
    }

    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
