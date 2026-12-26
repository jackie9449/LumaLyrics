using System.IO;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator
{
    static async Task<IReadOnlyList<LyricsCandidate>> ReadManualCandidatesAsync(ILyricsProvider source,Track query,
        Track? currentTrack,string? sourceFilter,CancellationToken token)
    {
        if(source is ResilientLyricsProvider resilient)
            return await resilient.SearchManualAsync(query,currentTrack,sourceFilter,token);
        var result=source is IManualLyricsSearch search ? await search.SearchManualAsync(query,token) : await source.LookupAsync(query,token);
        return sourceFilter is null or "all" ? result : new LyricsLookupResult(
            result.Where(c=>c.ProviderName==sourceFilter),(result as LyricsLookupResult)?.UnavailableSources);
    }

    static string ManualCandidateStatus(IReadOnlyList<LyricsCandidate> results)
    {
        int synced=results.Count(c=>!c.Instrumental && !string.IsNullOrWhiteSpace(c.SyncedLyrics));
        int plain=results.Count(c=>!c.Instrumental && string.IsNullOrWhiteSpace(c.SyncedLyrics));
        string status=results.Count==0?"未找到候选，可只填歌名或简化歌手名重试。"
            :$"找到 {results.Count} 个候选：同步 {synced} · 静态 {plain} · 纯音乐 {results.Count(c=>c.Instrumental)}。请选择录音版本。";
        if(results is LyricsLookupResult{UnavailableSources.Count:>0} partial)
            status+=" 部分来源暂不可用："+string.Join("、",partial.UnavailableSources)+"。可稍后重试。";
        return status;
    }

    internal Task<(IReadOnlyList<LyricsCandidate> Candidates,string Status)> SearchLibraryCandidatesAsync(Track query,CancellationToken cancellationToken)
        =>SearchLibraryCandidatesAsync(query,query,null,cancellationToken);

    internal async Task<(IReadOnlyList<LyricsCandidate> Candidates,string Status)> SearchLibraryCandidatesAsync(Track query,Track? currentTrack,string? sourceFilter,CancellationToken cancellationToken)
    {
        if(!Settings.OnlineLookup)return ([],"请先在设置中开启联网查词。");
        using var request=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,lifetime.Token);
        try
        {
            using var foreground=EnterForegroundLookup();
            var candidates=await TrackWork(ReadManualCandidatesAsync(manualProvider,query,currentTrack,sourceFilter,request.Token));
            request.Token.ThrowIfCancellationRequested();
            return Settings.OnlineLookup?(candidates,ManualCandidateStatus(candidates)):([],"请先在设置中开启联网查词。");
        }
        catch(OperationCanceledException){return ([],"");}
        catch(Exception e) when(e is LyricsProviderException or System.Net.Http.HttpRequestException or IOException or InvalidDataException)
        {
            return ([],e.Message);
        }
    }

    internal void SelectLibraryCandidate(LibraryPreparationTarget target,LyricsCandidate candidate)
    {
        var binding=SaveIndividual(target.Track,()=>repository.Save(target.Track,candidate.Content,candidate.SourceLabel,true,candidate.Instrumental,
            plain:!candidate.Instrumental && string.IsNullOrWhiteSpace(candidate.SyncedLyrics),
            providerJson:candidate.RawJson,expectedLibrary:Member(target),expectedBindingId:target.BindingId));
        ApplyLibraryOriginal(target,binding);
    }

    internal void MarkLibraryInstrumental(LibraryPreparationTarget target)=>MarkLibraryInstrumentalBatch([target]);

    internal void MarkLibraryInstrumentalBatch(IReadOnlyList<LibraryPreparationTarget> targets)
    {
        var saved=albumOps.RunIndividualSync(()=>repository.SaveManualInstrumentalBatch(targets.Select(t=>(Member(t),t.BindingId)).ToArray()),
            rows=>rows.Select(row=>new OverrideRecord(row.Member.Track,true)).ToArray());
        ApplyLibraryOriginals(saved.Select(item=>(item.Member.Track,item.Binding)));
    }

    void ApplyLibraryOriginal(LibraryPreparationTarget target,LyricsBinding binding)
        =>ApplyLibraryOriginals([(target.Track,binding)]);

    void ApplyLibraryOriginals(IEnumerable<(Track Track,LyricsBinding Binding)> originals)
    {
        WorkspaceResultsRevision++;
        InvalidateWorkspace();
        var latest=Source.Latest;
        if(Snapshot is {} current && (latest is null || latest.SessionId==current.SessionId && latest.Generation==current.Generation
            && latest.Revision==current.Revision))
        {
            foreach(var (track,binding) in originals)
            {
                if(!SameRecording(current.Track,track) || latest is not null && !SameRecording(latest.Track,track))continue;
                lookup?.Cancel();
                NextRequest();
                CancelPlaybackTranslation();
                Apply(binding);
                ScheduleCurrentTranslation();
                return;
            }
        }
        Updated?.Invoke();
    }

    internal Task ConfirmLibraryManualTargetAsync(LibraryPreparationTarget target,CancellationToken token)
        =>ConfirmLibraryManualTargetsAsync([target],token);

    internal async Task ConfirmLibraryManualTargetsAsync(IReadOnlyList<LibraryPreparationTarget> targets,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(targets.All(t=>repository.IsCurrentLibraryMember(Member(t))))return;
        await SynchronizeWorkspaceAsync(token);
        token.ThrowIfCancellationRequested();
        if(!targets.All(t=>repository.IsCurrentLibraryMember(Member(t))))
            throw new InvalidDataException("目标不在已确认资料库，请先刷新来源。");
    }

    static bool SameRecording(Track left,Track right)
    {
        left=TrackMetadata.FromAppleSession(left);
        right=TrackMetadata.FromAppleSession(right);
        return left.Fingerprint==right.Fingerprint && left.DurationMs is >0 && right.DurationMs is >0
            && Math.Abs(left.DurationMs.Value-right.DurationMs.Value)<=1000;
    }
}
