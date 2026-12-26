using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class Batch7Tests:IDisposable
{
    readonly string root=Path.Combine(Path.GetTempPath(),"Luma-batch7-"+Guid.NewGuid().ToString("N"));
    public Batch7Tests()=>Directory.CreateDirectory(root);
    static Track TrackFor(string title,string album="Own album")=>new(title,"Own artist",album,10000);
    [Fact] public void AlbumRequiresUniqueCurrentTrackAndKeepsOtherEditionsOut()
    {
        var a=TrackFor("Own A");var b=TrackFor("Own B");
        MusicLibrarySong Member(string id,Track track,string albumId)=>new("own",id,track,AlbumPersistentId:albumId);
        var tracks=new[]{Member("a",a,"1"),Member("b",b,"1"),Member("c",TrackFor("Own C"),"2")};
        var selected=MusicLibraryAlbums.ResolveForTrack(tracks,a);
        Assert.NotNull(selected);Assert.Equal(new[]{"a","b"},selected.Songs.Select(s=>s.PersistentId));
        Assert.Null(MusicLibraryAlbums.ResolveForTrack(tracks.Append(Member("ambiguous",a,"2")).ToArray(),a));
        Assert.Null(MusicLibraryAlbums.ResolveForTrack(tracks,a with{Album=""}));
        Assert.Null(MusicLibraryAlbums.ResolveForTrack(tracks,a with{DurationMs=30000}));
        Assert.Null(MusicLibraryAlbums.ResolveForTrack(tracks,TrackFor("Missing")));
    }
    [Fact] public async Task ResetOneCooldownPreservesOtherRetryAndManualBinding()
    {
        var a=TrackFor("Own A");var b=TrackFor("Own B");var c=TrackFor("Own C");
        var path=Path.Combine(root,"lyrics.db");
        using var repository=new LyricsRepository(path);
        repository.SyncLibrary(new("own",3,[new("a",a),new("b",b),new("c",c)],"own"));
        var ma=new LibraryQueueItem("own","a",a);var mb=new LibraryQueueItem("own","b",b);
        var mc=new LibraryQueueItem("own","c",c);
        repository.RecordLookupFailure(a,"own missing",false,true,true,ma);
        repository.RecordLookupFailure(b,"own missing",false,true,true,mb);
        var manual=repository.Save(c,"Own static original","own",true,plain:true);
        using var tr=new TranslationRepository(root);
        var catalog=new LibraryWorkspaceCatalog(root);
        var before=await catalog.ReadAsync("own",1,default);
        Assert.True(before.Songs.Single(s=>s.Key.PersistentId=="a").Status.IsCoolingDown);
        Assert.True(repository.HasFailure(a));Assert.True(repository.HasFailure(b));
        Assert.False(repository.ResetLibraryRetry(ma with{Track=a with{Title="wrong"}}));
        Assert.True(repository.ResetLibraryRetry(ma));
        Assert.False(repository.ResetLibraryRetry(ma));
        Assert.False(repository.ResetLibraryRetry(mc));
        Assert.False(repository.HasFailure(a));Assert.True(repository.HasFailure(b));
        Assert.Equal(manual.Id,repository.FindReadOnly(c)!.Id);
        Assert.Equal("a",Assert.Single(repository.GetLibraryQueue()).PersistentId);
        var after=await catalog.ReadAsync("own",1,default);
        Assert.False(after.Songs.Single(s=>s.Key.PersistentId=="a").Status.IsCoolingDown);
        Assert.True(after.Songs.Single(s=>s.Key.PersistentId=="b").Status.IsCoolingDown);
        Assert.Equal(LibraryOriginalState.ManualPlain,after.Songs.Single(s=>s.Key.PersistentId=="c").Status.Original);
    }
    [Fact] public void FiltersCombineIndependentAxesAndText()
    {
        var status=new LibrarySongStatus(LibraryOriginalState.Static,LibraryChineseState.BlockedOriginal,0,0,false,false,LibraryCoverState.Missing,null,null,null)
            {RetryUtc=DateTimeOffset.UtcNow.AddMinutes(5)};
        var row=new LibraryManagedSong(new("own","a"),TrackFor("Own A"),null,status);
        var query=new LibraryWorkspaceFilter("own a",6,LibraryOriginalState.Static,LibraryChineseState.BlockedOriginal,LibraryCoverState.Missing,true);
        Assert.True(query.Matches(row));
        Assert.False((query with{Cover=LibraryCoverState.Ready}).Matches(row));
        Assert.False((query with{Cooling=false}).Matches(row));
        Assert.False((query with{Chinese=LibraryChineseState.Complete}).Matches(row));
        Assert.False((query with{Search="Other"}).Matches(row));
        Assert.False(query.Matches(row with{Status=status with{RetryUtc=DateTimeOffset.UtcNow.AddSeconds(-1)}}));
    }
    public void Dispose(){SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
}
