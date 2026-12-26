using System.IO;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator
{
    CancellationTokenSource? albumPrecacheCancellation;
    internal bool AlbumPrecachePreparing {get;private set;}
    internal async Task PrecacheCurrentAlbumAsync(CancellationToken token=default)
    {
        if(disposed || AlbumPrecachePreparing || WorkspaceBusy)throw new InvalidOperationException("已有准备工作，请等待或暂停。");
        if(!Settings.OnlineLookup)throw new InvalidOperationException("请先在常规设置开启联网查词。");
        var captured=ActiveTrack??throw new InvalidOperationException("当前没有可预缓存的专辑。");
        string? source=Settings.LibraryPath;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var ct=linked.Token;albumPrecacheCancellation=linked;AlbumPrecachePreparing=true;Updated?.Invoke();
        try
        {
            var catalog=await Task.Run(()=>new MusicLibraryCatalog(DataRoot,source).Load(ct),ct);
            if(catalog.ConfirmedMembership is null || catalog.Unavailable)
                throw new InvalidDataException("无法确认本机资料库专辑，请先刷新资料库。");
            var album=MusicLibraryAlbums.ResolveForTrack(catalog.Songs,captured)
                ??throw new InvalidDataException("当前专辑未在本机资料库唯一确认，未开始预缓存。");
            var workspace=await ReadWorkspaceAsync(ct,refresh:true);
            ct.ThrowIfCancellationRequested();
            if(disposed || source!=Settings.LibraryPath || ActiveTrack!=captured || WorkspaceBusy || !Settings.OnlineLookup)
                throw new OperationCanceledException();
            var rows=workspace.Songs.ToDictionary(r=>r.Key,LibrarySongKey.Comparer);
            var selected=new List<LibraryManagedSong>();
            foreach(var member in album.Songs)
            {
                if(!rows.TryGetValue(new(member.Source,member.PersistentId),out var row) || row.Track!=member.Track)
                    throw new InvalidDataException("资料库已变化，请重新预缓存本专辑。");
                selected.Add(row);
            }
            var work=PrepareWorkspaceAsync(selected,false,true,prepareOriginal:true,exportAgent:false);
            AlbumPrecachePreparing=false;Updated?.Invoke();
            await work;
        }
        finally{if(albumPrecacheCancellation==linked){albumPrecacheCancellation=null;AlbumPrecachePreparing=false;}if(!disposed)Updated?.Invoke();}
    }
    internal async Task<bool> ResetSongRetryAsync(LibraryPreparationTarget target,CancellationToken token)
    {
        if(WorkspaceBusy || AlbumPrecachePreparing)throw new InvalidOperationException("已有准备工作，请等待或暂停。");
        var source=Settings.LibraryPath;
        await ConfirmLibraryManualTargetAsync(target,token);
        token.ThrowIfCancellationRequested();
        if(disposed || Settings.LibraryPath!=source || WorkspaceBusy)throw new OperationCanceledException();
        bool changed=await Task.Run(()=>
        {
            token.ThrowIfCancellationRequested();
            if(disposed || Settings.LibraryPath!=source || WorkspaceBusy || AlbumPrecachePreparing)throw new OperationCanceledException();
            using var repo=new LyricsRepository(LyricsPath);
            return repo.ResetLibraryRetry(Member(target));
        },token);
        if(changed && !disposed && source==Settings.LibraryPath){WorkspaceResultsRevision++;InvalidateWorkspace();Updated?.Invoke();}
        return changed;
    }
}
