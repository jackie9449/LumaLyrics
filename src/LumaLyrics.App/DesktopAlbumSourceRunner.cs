using System.IO;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

internal sealed record PendingAlbumResume(
    PersistedAlbumApplyJob Job,
    AlbumSourcePreference? Preference,
    string Album,
    AlbumLyricSource? Source,
    bool Expired);

internal sealed class DesktopAlbumSourceRunner(string root, AlbumSourceApplier applier,
    AlbumOperationCoordinator ops, AppleAlbumCatalog catalog, Func<bool> online,
    Func<bool> foreground, AppLog log)
{
    readonly object sync = new();
    readonly AlbumApplyJobStore jobs = new(root);
    CancellationTokenSource? active;
    PersistedAlbumApplyJob? current;
    Guid? retainedJobId;
    volatile PendingAlbumResume? pendingResume;
    volatile bool wasStopped;
    Task completion = Task.CompletedTask;
    volatile AlbumSourceProgress? progress;
    internal AlbumSourceProgress? Progress => progress;
    internal PendingAlbumResume? PendingResume => pendingResume;
    internal bool WasStopped => wasStopped;
    internal string? Title => progress?.Album;
    internal string? ProgressText => progress?.Message;
    internal double Fraction
    {
        get
        {
            var p = progress;
            if (p is not { Total: > 0 }) return 0;
            var numerator = p.Processed;
            return Math.Clamp((double)numerator / p.Total, 0, 1);
        }
    }
    internal bool CanStop => progress?.Running == true;
    internal bool CanDismiss => progress?.Running == false;
    internal bool CanRetry { get { lock(sync) return retainedJobId != null && progress is { Running: false, Failed: > 0 }; } }
    internal bool IsActiveJobRunning => CanStop;
    internal string? ActiveOrPendingAlbumName => CanStop ? progress?.Album : pendingResume is { Expired: false } p ? p.Album : null;
    internal Task Completion { get { lock(sync) return completion; } }
    internal event Action? Changed;
    internal event Action<Track>? TrackUpdated;

    internal void Start(Track seed, AlbumSourcePreference preference, AlbumSourceApplyMode mode, bool translateSeed)
    {
        var job = new PersistedAlbumApplyJob(seed,preference.AlbumKey,preference.PreferenceId,
            preference.LyricsGeneration,preference.TranslationGeneration,mode,translateSeed,DateTimeOffset.UtcNow,Guid.NewGuid());
        lock(sync)
        {
            pendingResume = null;
            retainedJobId = null;
            wasStopped = false;
            jobs.Save(job);
            if(online()) Launch(job,preference);
            else SuspendForShutdown();
        }
    }

    internal PendingAlbumResume? CheckPendingResume(DateTimeOffset? now = null)
    {
        PendingAlbumResume? detected = null;
        lock(sync)
        {
            if (active != null) return null;
            var job = jobs.ReadJob();
            if (job == null)
            {
                pendingResume = null;
                return null;
            }
            AlbumSourcePreference? preference = null;
            if (job.SeedTrack != null && File.Exists(Path.Combine(root,"translations.db")))
            {
                using var repo = new TranslationRepository(root,true);
                preference = repo.FindForTrack(job.SeedTrack);
            }
            var inspection = jobs.Inspect(preference,now);
            switch (inspection.Status)
            {
                case AlbumApplyJobInspectionStatus.Valid:
                    var source = job.Mode == AlbumSourceApplyMode.TranslationOnly
                        ? preference!.TranslationSource
                        : preference!.LyricsSource;
                    detected = new(job,preference,preference.Album,source,Expired:false);
                    pendingResume = detected;
                    break;
                case AlbumApplyJobInspectionStatus.Expired:
                    jobs.DeleteJob(job.JobInstanceId);
                    detected = new(job,preference,preference?.Album ?? job.SeedTrack?.Album ?? "",null,Expired:true);
                    pendingResume = detected;
                    break;
                default:
                    jobs.DeleteJob(job.JobInstanceId);
                    pendingResume = null;
                    break;
            }
        }
        Changed?.Invoke();
        return detected;
    }

    internal bool ConfirmPendingResume()
    {
        lock(sync)
        {
            if (active != null || !online()) return false;
            var job = jobs.ReadJob();
            if (job?.SeedTrack == null || !File.Exists(Path.Combine(root,"translations.db")))
            {
                pendingResume = null;
                Changed?.Invoke();
                return false;
            }
            using var repo = new TranslationRepository(root,true);
            var preference = repo.FindForTrack(job.SeedTrack);
            if (jobs.Inspect(preference).Status != AlbumApplyJobInspectionStatus.Valid || preference == null)
            {
                jobs.DeleteJob(job.JobInstanceId);
                pendingResume = null;
                Changed?.Invoke();
                return false;
            }
            pendingResume = null;
            retainedJobId = null;
            wasStopped = false;
            Launch(job,preference);
            return true;
        }
    }

    internal void DiscardPendingResume()
    {
        lock(sync)
        {
            if (pendingResume is { Expired: false } pending)
                jobs.DeleteJob(pending.Job.JobInstanceId);
            pendingResume = null;
        }
        Changed?.Invoke();
    }

    internal bool RetryFailed()
    {
        lock(sync)
        {
            if (active != null || !online() || progress is not { Running: false, Failed: > 0 }) return false;
            var job = jobs.ReadJob();
            if (job?.SeedTrack == null || !File.Exists(Path.Combine(root,"translations.db")))
            {
                retainedJobId = null;
                Changed?.Invoke();
                return false;
            }
            using var repo = new TranslationRepository(root,true);
            var preference = repo.FindForTrack(job.SeedTrack);
            if (jobs.Inspect(preference).Status != AlbumApplyJobInspectionStatus.Valid || preference == null)
            {
                jobs.DeleteJob(job.JobInstanceId);
                retainedJobId = null;
                Changed?.Invoke();
                return false;
            }
            pendingResume = null;
            retainedJobId = null;
            wasStopped = false;
            Launch(job,preference);
            return true;
        }
    }

    void Launch(PersistedAlbumApplyJob job, AlbumSourcePreference preference)
    {
        active?.Cancel();
        var cancellation = active = new();
        current = job;
        var source = job.Mode == AlbumSourceApplyMode.TranslationOnly ? preference.TranslationSource : preference.LyricsSource;
        progress = new(true,preference.Album,source!.Value,job.Mode,0,0,0,0,0,0,"0/0");
        Changed?.Invoke();
        var prior = completion;
        completion = Task.Run(async () =>
        {
            await prior.ConfigureAwait(false);
            var token = cancellation.Token;
            bool Owns() => !token.IsCancellationRequested && ReferenceEquals(Volatile.Read(ref current),job);
            bool CanCommit() => Owns() && online() && !ops.HasPendingOverrideProtection;
            async Task BeforeTrack(CancellationToken ct)
            {
                while (foreground()) await Task.Delay(200,ct).ConfigureAwait(false);
                if (!online() || !await ops.EnsureOverridesFlushedAsync(ct).ConfigureAwait(false) || !CanCommit())
                    throw new OperationCanceledException(ct);
            }
            void Report(AlbumSourceProgress p)
            {
                lock(sync)
                {
                    if (!Owns()) return;
                    progress = p with { Message=$"{p.Processed}/{p.Total}" };
                }
                Changed?.Invoke();
            }
            try
            {
                await BeforeTrack(token);
                using var library = new LyricsRepository(Path.Combine(root,"lyrics.db"),true);
                var tracks = library.GetLibraryQueue(true).Select(m=>m.Track)
                    .Where(track=>MatchRules.CatalogAlbumMatches(preference.Album,track.Album)).ToArray();
                var result = await applier.ApplyAlbumBatchAsync(job.SeedTrack,new(preference,job.Mode,CanCommit),
                    catalog,tracks,token,Report,BeforeTrack,(track,_)=>{if (Owns()) TrackUpdated?.Invoke(track);},job.TranslateSeed,message=>log.Info("AlbumBatch",message));
                lock(sync)
                {
                    var completedCleanly = false;
                    if (CanCommit() && result.Total > 0 && result.Failed == 0 && result.Completed == result.Total)
                    {
                        jobs.DeleteJob(job.JobInstanceId);
                        completedCleanly = true;
                    }
                    if (Owns())
                        retainedJobId = !completedCleanly && result.Failed > 0 ? job.JobInstanceId : null;
                }
                Report(result);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.Warn("DesktopLyrics","Album application interrupted",ex); }
            finally
            {
                lock(sync)
                {
                    if (active == cancellation)
                    {
                        active = null;
                        if (progress is {} p) progress = p with { Running=false };
                    }
                    cancellation.Dispose();
                }
                Changed?.Invoke();
            }
        });
    }

    void Cancel(string? key, bool delete, bool userStopped = false)
    {
        lock(sync)
        {
            if (key == null || current?.AlbumKey == key)
            {
                active?.Cancel();
                current = null;
                active = null;
                if (progress is { Running: true } p)
                {
                    if (userStopped) wasStopped = true;
                    progress = p with { Running=false };
                }
            }
            if (delete)
            {
                if (pendingResume is {} pending && (key == null || key == pending.Job.AlbumKey))
                    pendingResume = null;
                if (retainedJobId is {} retained && (key == null || jobs.ReadJob()?.AlbumKey == key))
                {
                    if (jobs.ReadJob()?.JobInstanceId == retained) retainedJobId = null;
                }
                if (jobs.ReadJob() is {} job && (key == null || key == job.AlbumKey))
                    jobs.DeleteJob(job.JobInstanceId);
            }
        }
        Changed?.Invoke();
    }

    internal void Stop() => Cancel(null,true,userStopped:true);
    internal void CancelIfAlbum(string key) => Cancel(key,true,userStopped:true);
    internal void SuspendForShutdown() => Cancel(null,false,userStopped:false);
    internal void Dismiss()
    {
        lock(sync)
        {
            if (!CanDismiss) return;
            if (retainedJobId is {} jobId) jobs.DeleteJob(jobId);
            retainedJobId = null;
            wasStopped = false;
            progress = null;
        }
        Changed?.Invoke();
    }
}
