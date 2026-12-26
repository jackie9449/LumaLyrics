using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class RepositoryIoTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("luma-repository-io-");
    string LyricsPath => Path.Combine(root.FullName, "lyrics.db");
    string TranslationPath => Path.Combine(root.FullName, "translations.db");
    static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path, Pooling=false }.ToString());
        db.Open();
        return db;
    }
    static object? Sql(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();
        command.CommandText=sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public void SequentialAndConcurrentOpensAvoidMigrationWrites()
    {
        using (var repo = new LyricsRepository(LyricsPath)) { }
        using (var repo = new TranslationRepository(root.FullName)) { }
        foreach(var path in new[]{LyricsPath,TranslationPath})
        {
            using var db=Open(path);
            Sql(db,"CREATE TABLE StampWrites(Count INTEGER); INSERT INTO StampWrites VALUES(0); CREATE TRIGGER StampWrite AFTER UPDATE ON RepositorySchemaStamp BEGIN UPDATE StampWrites SET Count=Count+1; END;");
        }
        // DDL changed the schema cookie, so exactly one migration is needed for
        // each file. Subsequent opens must not re-publish their certificate.
        Parallel.For(0,12,i=>
        {
            using var lyrics=new LyricsRepository(LyricsPath);
            using var translations=new TranslationRepository(root.FullName);
        });
        foreach(var path in new[]{LyricsPath,TranslationPath})
        {
            using var db=Open(path);
            Assert.Equal(1L,Sql(db,"SELECT Count FROM StampWrites"));
        }
    }

    [Fact]
    public void PolicyChangeAndMissingTableInvalidateCertificate()
    {
        var track=new Track("Own song","Own artist","Own album",10000);
        using(var repo=new LyricsRepository(LyricsPath))
            repo.Save(track,"[00:01]Synthetic test line","test",manual:true);
        using(var db=Open(LyricsPath))
            Sql(db,"DROP TABLE LookupFailurePolicy; UPDATE LyricsPolicyState SET PolicyVersion=0");
        using(var repo=new LyricsRepository(LyricsPath))
        {
            Assert.True(repo.Find(track)!.Manual);
        }
        using var checkedDb=Open(LyricsPath);
        Assert.Equal(1L,Sql(checkedDb,"SELECT count(*) FROM sqlite_master WHERE name='LookupFailurePolicy'"));
        Assert.Equal((long)AutomaticLyricsMatcher.PolicyVersion,Sql(checkedDb,"SELECT PolicyVersion FROM LyricsPolicyState"));
    }

    [Fact]
    public void ReplacedDatabaseDoesNotReuseOldPathCertificate()
    {
        string other=Path.Combine(root.FullName,"other.db");
        using(var repo=new LyricsRepository(LyricsPath)) { }
        using(var repo=new LyricsRepository(other)) { }
        using(var db=Open(other)) Sql(db,"DROP TABLE RepositorySchemaStamp; DROP TABLE AlbumAppliedBindings");
        File.Move(other,LyricsPath,true);
        using(var repo=new LyricsRepository(LyricsPath)) { }
        using var restored=Open(LyricsPath);
        Assert.Equal(1L,Sql(restored,"SELECT COUNT(*) FROM sqlite_master WHERE name='AlbumAppliedBindings'"));
    }

    [Fact]
    public void IdenticalSettingsSkipButChangedDraftAndMissingFileStillSave()
    {
        var path=Path.Combine(root.FullName,"settings.json");
        var writer=new AtomicSettingsWriter();
        Assert.True(writer.Write(path,new { Size=20, Profile=new Dictionary<string,int>{{"a",1}} }));
        DateTime stamp=File.GetLastWriteTimeUtc(path);
        Assert.False(writer.Write(path,new { Size=20, Profile=new Dictionary<string,int>{{"a",1}} }));
        Assert.Equal(stamp,File.GetLastWriteTimeUtc(path));
        Assert.True(writer.Write(path,new { Size=28, Profile=new Dictionary<string,int>{{"a",1}} }));
        Assert.Contains("\"Size\":28",File.ReadAllText(path));
        File.Delete(path);
        Assert.True(writer.Write(path,new { Size=28, Profile=new Dictionary<string,int>{{"a",1}} }));
    }

    [Fact]
    public void FailedAtomicWriteIsRetriedWithoutLosingOldSettings()
    {
        var path=Path.Combine(root.FullName,"settings.json");
        var writer=new AtomicSettingsWriter();
        Assert.True(writer.Write(path,new { Size=20 }));
        Directory.CreateDirectory(path+".tmp");
        Assert.ThrowsAny<IOException>(() => { try { writer.Write(path,new { Size=22 }); } catch(UnauthorizedAccessException e) { throw new IOException("temp unavailable",e); } });
        Assert.Contains("\"Size\":20",File.ReadAllText(path));
        Directory.Delete(path+".tmp");
        Assert.True(writer.Write(path,new { Size=22 }));
        Assert.Contains("\"Size\":22",File.ReadAllText(path));
    }

    [Fact]
    public void RecreatedLogDirectoryAndImmediateCrashExportRetainOrderedLines()
    {
        var log=new AppLog(root.FullName);
        log.Info("test","before");
        Directory.Delete(log.LogDirectory,true);
        log.Info("test","after");
        log.Warn("test","warning");
        log.WriteCrash("synthetic",new InvalidOperationException("failure"));
        var lines=File.ReadAllLines(log.CurrentLogPath);
        Assert.Equal(3,lines.Length);
        Assert.Contains("after",lines[0]);
        Assert.Contains("warning",lines[1]);
        Assert.Contains("failure",lines[2]);
        Assert.Contains("failure",log.BuildDiagnosticBundle("test summary"));
    }

    [Fact]
    public void OrderedRowsOnlyRecreateChangedValuesAndRetainExactOrder()
    {
        var previous=Enumerable.Range(0,120).Select(i=>$"{i}:pending").ToArray();
        var next=previous.ToArray();
        next[62]="62:manual";
        var changes=OrderedRowChanges.Plan(previous,next);
        Assert.Equal(2,changes.Count);
        Assert.Equal(OrderedRowChangeKind.Remove,changes[0].Kind);
        Assert.Equal(OrderedRowChangeKind.Insert,changes[1].Kind);
        Verify(previous,next);
        Verify(next,next.Reverse().ToArray());
        Verify(new[]{"a","b","b","c"},new[]{"b","a","d","b"});
        Verify(next,[]);
        Assert.Empty(OrderedRowChanges.Plan(next,next.ToArray()));
        static void Verify(string[] oldRows,string[] newRows)
        {
            var rows=oldRows.ToList();
            foreach(var change in OrderedRowChanges.Plan(oldRows,newRows))
                switch(change.Kind)
                {
                    case OrderedRowChangeKind.Remove: rows.RemoveAt(change.Index); break;
                    case OrderedRowChangeKind.Insert: rows.Insert(change.Index,newRows[change.Index]); break;
                    case OrderedRowChangeKind.Move:
                        var value=rows[change.From]; rows.RemoveAt(change.From); rows.Insert(change.Index,value); break;
                }
            Assert.Equal(newRows,rows);
        }
    }

    public void Dispose() => root.Delete(true);
}
