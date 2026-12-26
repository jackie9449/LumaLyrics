using System.IO;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public sealed partial class PlaybackCoordinator
{
    readonly CommunityTranslationLookup? ownedCommunity;
    readonly AppleAlbumCatalog? ownedAppleAlbumCatalog;
    readonly AnchoredAlbumLookup anchoredAlbum;
    readonly CommunityTranslationService communityTranslation;
    readonly AlbumSourceApplier albumApplier;
    readonly AlbumOperationCoordinator albumOps;
    readonly DesktopAlbumSourceRunner albumRunner;
    readonly bool isolated, useAnchor, injectedAnchor, injectedService, useAlbum, allowBatch, autoResume;
    internal DesktopAlbumSourceRunner AlbumApply => albumRunner;
    internal bool HasPendingOverrideProtection => albumOps.HasPendingOverrideProtection;
    internal long AlbumPreferenceRevision { get; private set; }
    readonly HashSet<Task> work = [];
    string LyricsPath => Path.Combine(DataRoot,"lyrics.db");

    T TrackWork<T>(T task) where T : Task
    {
        lock(work) work.Add(task);
        _ = task.ContinueWith(t => { lock(work) work.Remove(t); },CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return task;
    }

    async Task DrainWorkAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock(work) tasks = work.ToArray();
            if (tasks.Length == 0) return;
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Logger.Warn("DesktopLyrics","Lookup ended during shutdown",ex); }
            lock(work) work.RemoveWhere(t=>t.IsCompleted);
        }
    }

    async Task<LyricsCandidate?> FindAnchorAsync(Track track,CancellationToken token)
    {
        using var db = new LyricsRepository(LyricsPath,true);
        return await anchoredAlbum.FindMissingOriginalAsync(db,track,token).ConfigureAwait(false);
    }

    async Task<bool> TryPreferenceAsync(Track track,bool translation,Func<bool> current,CancellationToken token)
    {
        bool Valid() => !disposed && Settings.OnlineLookup && !token.IsCancellationRequested &&
            !albumOps.HasPendingOverrideProtection && current();
        if (!Settings.OnlineLookup || !await albumOps.EnsureOverridesFlushedAsync(token).ConfigureAwait(false)
            || !useAlbum || !Valid()) return false;
        var result = translation
            ? await albumApplier.TryApplyTranslationPreferenceOnPlaybackAsync(track,true,token,Valid).ConfigureAwait(false)
            : await albumApplier.TryApplyOriginalPreferenceOnPlaybackAsync(track,token,Valid).ConfigureAwait(false);
        return result.Updated;
    }

    T SaveIndividual<T>(Track track,Func<T> save) =>
        albumOps.RunIndividualSync(save,_=>[new(track,true)]);

    internal Task<T> RunWithBackupLockAsync<T>(Func<CancellationToken,Task<T>> export,CancellationToken token) =>
        TrackWork(albumOps.RunWithBackupLockAsync(export,token));

    void AlbumProgressChanged() => dispatcher.BeginInvoke(() =>
    {
        if(disposed)return;
        if(!albumRunner.CanStop) InvalidateAlbumPreferences();
        Updated?.Invoke();
    });

    void AlbumTrackUpdated(Track track) => dispatcher.BeginInvoke(() =>
    {
        if(!disposed) RefreshAfterCommit(track);
    });

    void RefreshAfterCommit(Track track)
    {
        if(disposed)return;
        InvalidateWorkspace();
        WorkspaceResultsRevision++;
        if(ActiveTrack is {} active && (track==active || SameRecording(track,active)))
        {
            RefreshCachedOriginal(false);
            RefreshTranslation();
        }
        Updated?.Invoke();
    }

    void ResumeAlbumIfEnabled()
    {
        if(!autoResume || disposed || albumRunner.CanStop)return;
        _ = TrackWork(Task.Run(async () =>
        {
            try
            {
                await albumOps.OperationGate.WaitAsync(lifetime.Token);
                try
                {
                    albumRunner.CheckPendingResume();
                }
                finally { albumOps.OperationGate.Release(); }
            }
            catch(OperationCanceledException) { }
            catch(Exception e) { Logger.Warn("DesktopLyrics","Album resume check unavailable",e); }
        }));
    }

    internal Task<bool> ConfirmPendingAlbumResumeAsync(CancellationToken token=default) =>
        AlbumOperationAsync(_=>Task.FromResult(albumRunner.ConfirmPendingResume()),token);

    internal void DiscardPendingAlbumResume() => albumRunner.DiscardPendingResume();

    internal Task<bool> RetryFailedAlbumApplyAsync(CancellationToken token=default) =>
        AlbumOperationAsync(_=>Task.FromResult(albumRunner.RetryFailed()),token);

    internal AlbumOriginalExpectation CaptureAlbumOriginalExpectation(Track track)
    {
        using var lyrics=new LyricsRepository(LyricsPath,true);
        using var repo=new TranslationRepository(DataRoot,true);
        return repo.CaptureAlbumExpectation(lyrics,track);
    }

    readonly Dictionary<Track,AlbumSourcePreference?> trackPreferences = [];
    Track? readingTrack, pendingTrackPreference;
    IReadOnlyList<AlbumSourcePreference>? allPreferences;
    bool readingPreferences;

    void InvalidateAlbumPreferences()
    {
        AlbumPreferenceRevision++;
        trackPreferences.Clear();
        allPreferences=null;
    }

    internal bool TryGetAlbumSourcePreference(Track? track,out AlbumSourcePreference? preference)
    {
        preference=null;
        if(track==null || disposed)return false;
        if(trackPreferences.TryGetValue(track,out preference))return true;
        if(readingTrack==null)
        {
            readingTrack=track;
            _=TrackWork(LoadPreferencesAsync(track));
        }
        else if(readingTrack!=track)pendingTrackPreference=track;
        return false;
    }

    internal bool TryGetAlbumSourcePreferences(out IReadOnlyList<AlbumSourcePreference> preferences)
    {
        preferences=allPreferences ?? [];
        if(allPreferences!=null)return true;
        if(!disposed && !readingPreferences)
        {
            readingPreferences=true;
            _=TrackWork(LoadPreferencesAsync(null));
        }
        return false;
    }

    async Task LoadPreferencesAsync(Track? track)
    {
        var revision=AlbumPreferenceRevision;
        try
        {
            var result=await Task.Run(() =>
            {
                using var repo=new TranslationRepository(DataRoot,true);
                return track==null ? (List:repo.GetAllPreferences(),One:(AlbumSourcePreference?)null)
                    : (List:(IReadOnlyList<AlbumSourcePreference>?)null,One:repo.FindForTrack(track));
            },lifetime.Token);
            if(!disposed && revision==AlbumPreferenceRevision)
            {
                if(track==null) allPreferences=result.List;
                else
                {
                    if(trackPreferences.Count>=64)trackPreferences.Clear();
                    trackPreferences[track]=result.One;
                }
            }
        }
        catch(OperationCanceledException){return;}
        catch(Exception e){Logger.Warn("DesktopLyrics","Preference read failed",e);return;}
        finally
        {
            if(track==null)readingPreferences=false;
            else
            {
                readingTrack=null;
                if(!disposed && pendingTrackPreference is {} next)
                {
                    pendingTrackPreference=null;
                    TryGetAlbumSourcePreference(next,out _);
                }
            }
        }
        if(!disposed)Updated?.Invoke();
    }

    // No dispatcher continuation while OperationGate is held. The applier takes InnerDbGate itself.
    async Task<T> AlbumOperationAsync<T>(Func<CancellationToken,Task<T>> action,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var ct=linked.Token;
        return await TrackWork(Task.Run(async () =>
        {
            await albumOps.OperationGate.WaitAsync(ct);
            try
            {
                await albumOps.RequireOverridesFlushedAsync(ct);
                return await action(ct);
            }
            finally { albumOps.OperationGate.Release(); }
        },ct));
    }

    internal async Task ClearAlbumSourcePreferenceAsync(string key,CancellationToken token=default)
    {
        await AlbumOperationAsync(async ct =>
        {
            albumRunner.CancelIfAlbum(key);
            await albumApplier.ClearPreferenceAsync(key,ct);
            return true;
        },token);
        InvalidateAlbumPreferences();
        if(!disposed)Updated?.Invoke();
    }

    internal Task ApplyManualLyricsToAlbumAsync(Track track,LyricsCandidate candidate,AlbumSourceApplyMode mode,
        CancellationToken token=default,AlbumOriginalExpectation? expected=null) =>
        ApplySeedAsync(track,mode,mode==AlbumSourceApplyMode.LyricsAndTranslation,
            ct=>albumApplier.ApplySeedLyricsAsync(track,candidate,mode,ct,expected:expected),token);

    internal Task ApplyManualTranslationToAlbumAsync(ManualTranslationSearch search,CommunityTranslationCandidate candidate,
        bool lockOriginal,CancellationToken token=default)
    {
        if(!search.Results.Candidates.Contains(candidate))throw new InvalidDataException("候选已失效，请重新搜索。");
        if(lockOriginal && search.BlockReasonForSameOriginal(candidate) is {} reason)throw new InvalidDataException(reason);
        return ApplySeedAsync(search.Track,lockOriginal ? AlbumSourceApplyMode.LyricsAndTranslation : AlbumSourceApplyMode.TranslationOnly,
            false,ct=>albumApplier.ApplySeedTranslationAsync(search.Track,candidate,search.AlbumExpectation,lockOriginal,ct),token);
    }

    internal Task ApplyManualPairedTranslationToAlbumAsync(ManualTranslationSearch search,CommunityPairedTranslationCandidate candidate,
        AlbumSourceApplyMode mode,CancellationToken token=default)
    {
        if(search.BlockReason(candidate,true) is {} reason)throw new InvalidDataException(reason);
        return ApplySeedAsync(search.Track,mode,false,ct=>albumApplier.ApplySeedPairedTranslationAsync(search.Track,
            candidate,search.AlbumExpectation,search.Targets[candidate].ExpectedRevision,ct,mode:mode),token);
    }

    async Task ApplySeedAsync(Track track,AlbumSourceApplyMode mode,bool translateSeed,
        Func<CancellationToken,Task<AlbumSourceTrackResult>> save,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(track.Album))throw new InvalidDataException("当前曲目缺少专辑信息。");
        await AlbumOperationAsync(async ct =>
        {
            if(!allowBatch || !Settings.OnlineLookup)throw new InvalidOperationException("请先开启联网查词。");
            var result=await save(ct);
            if(!result.Updated || result.Preference==null)throw new InvalidDataException("原词或译文已变化，无法应用到整张专辑。");
            albumRunner.Start(track,result.Preference,mode,translateSeed);
            return true;
        },token);
        InvalidateAlbumPreferences();
        RefreshAfterCommit(track);
    }
}
