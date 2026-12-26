using System.Globalization;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class LibrarySearchIndexTests
{
    static MusicLibrarySong Song(int n,string title,string artist,string album)=>new("own",n.ToString(),new(title,artist,album,1000));
    [Fact]
    public void NormalizedSongSearchMatchesBaselineAndKeepsRepeatedOccurrences()
    {
        var same=Song(1,"Café - 海","藝人","River");var rows=new[]{same,Song(2,"Cafeteria","Artist","River"),same,Song(3,"カナ","別の人","Album"),Song(4,"Other","Artist","River")};
        var index=new NormalizedLibrarySearchIndex<MusicLibrarySong>(rows,s=>[s.Title+" "+s.Artist+" "+s.Album]);
        foreach(var q in new[]{"","c","ca","café","café 海","海 cafe","藝人","artist river","カナ","!!","cafe","  ","c"})
            Assert.Equal(rows.Where(s=>MusicLibraryCatalog.Matches(s,q)),index.Find(q));
        Assert.Same(index.Find("café"),index.Find("ＣＡＦＥ"));
        Assert.Equal(2,index.Find("café 海").Count);
    }
    [Fact]
    public void AlbumAndPlaylistPreserveTheirDistinctFieldSemantics()
    {
        var a=Song(1,"foo","first","album");var b=Song(2,"bar","second","album");
        var albums=MusicLibraryAlbums.Group([a,b]);
        var ai=new NormalizedLibrarySearchIndex<MusicAlbum>(albums,x=>[x.Title+" "+x.Artist+" "+string.Join(" ",x.Songs.Select(s=>s.Title+" "+s.Artist))]);
        var playlists=new[]{new MusicPlaylist("own","p","Own list",3,[a,b,a],true),new MusicPlaylist("own","empty","Empty",0,[],true)};
        var pi=new NormalizedLibrarySearchIndex<MusicPlaylist>(playlists,p=>new[]{p.Name}.Concat(p.Songs.Select(s=>s.Title+" "+s.Artist+" "+s.Album)));
        foreach(var q in new[]{"foo bar","list second","album","!!!","empty","firstbar","FOO","foo","first"})
        {Assert.Equal(albums.Where(x=>x.Matches(q)),ai.Find(q));Assert.Equal(playlists.Where(x=>x.Matches(q)),pi.Find(q));}
    }
    static LibraryManagedSong Row(int n,DateTimeOffset? retry=null)=>new(new("own",n.ToString()),new($"Own track {n}","Café 藝人",$"album {n%17}",1000),null,
        new((LibraryOriginalState)(n%6),(LibraryChineseState)(n%6),2,1,false,false,(LibraryCoverState)(n%4),null,null,null){RetryUtc=retry});
    [Fact]
    public void LargeWorkspaceCombinationsAndCoolingExpiryRemainExact()
    {
        var clock=DateTimeOffset.UtcNow;var rows=Enumerable.Range(0,50000).Select(i=>Row(i,i%5==0?clock.AddMinutes(5):null)).ToArray();
        var index=new LibraryWorkspaceSearchIndex(rows);
        foreach(var q in new[]{new LibraryWorkspaceFilter(),new("CAFÉ 123"),new("藝人",1),new("album 7",4),new("",5,Chinese:LibraryChineseState.Complete),new("1",0,Original:LibraryOriginalState.Ready,Cover:LibraryCoverState.Unreadable),new("",6),new("",Cooling:true),new("",Cooling:false)})
            Assert.Equal(rows.Where(q.Matches),index.Find(q,clock));
        Assert.Empty(index.Find(new(Cooling:true),clock.AddMinutes(6)));
        Assert.Equal(rows,index.Find(new(Cooling:false),clock.AddMinutes(6)));
        var replacement=rows.Take(4).Append(Row(70000)).ToArray();
        Assert.Equal(replacement,new LibraryWorkspaceSearchIndex(replacement).Find(new()));
        Assert.DoesNotContain(index.Find(new()),r=>r.Key.PersistentId=="70000");
    }
    [Fact]
    public void CanceledSnapshotPreparationDoesNotConstructAUsableIndex()
    {
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.Throws<OperationCanceledException>(()=>new NormalizedLibrarySearchIndex<MusicLibrarySong>([Song(1,"a","b","c")],s=>[s.Title],token:cts.Token));
        Assert.Throws<OperationCanceledException>(()=>new LibraryWorkspaceSearchIndex([Row(1)],cts.Token));
    }
    [Fact]
    public void CultureSensitiveWorkspaceResultDoesNotReuseDifferentCulture()
    {
        var old=CultureInfo.CurrentCulture;
        try
        {
            var row=Row(1) with{Track=new("I","artist","album",1000)};var index=new LibraryWorkspaceSearchIndex([row]);var filter=new LibraryWorkspaceFilter("i");
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");Assert.Equal(new[]{row}.Where(filter.Matches),index.Find(filter));
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("tr-TR");Assert.Equal(new[]{row}.Where(filter.Matches),index.Find(filter));
        }
        finally{CultureInfo.CurrentCulture=old;}
    }
}
