using System.Text.Json;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure;

public sealed record OverrideRecord(Track Track, bool LyricsSlot, string? TranslationOriginalHash = null);
public sealed record PendingIndividualOverride(Track Track, bool LyricsSlot, string? TranslationOriginalHash,
    string? ExpectedPreferenceId, long ExpectedLyricsGeneration, long ExpectedTranslationGeneration,
    DateTimeOffset RecordedUtc);

internal static class AlbumStateFile
{
    internal static void Write<T>(string path, T value)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(temporary,JsonSerializer.Serialize(value));
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed class AlbumOperationCoordinator
{
    readonly string root, path;
    readonly List<PendingIndividualOverride> pending = [];
    volatile bool corrupted, memoryOnly;
    int count;
    public SemaphoreSlim OperationGate { get; } = new(1,1);
    public SemaphoreSlim InnerDbGate { get; }
    public int PendingIndividualOverrideCount => Volatile.Read(ref count);
    public bool HasPendingOverrideProtection => corrupted || memoryOnly || PendingIndividualOverrideCount != 0;

    public AlbumOperationCoordinator(string root, AlbumSourceApplier applier)
    {
        this.root = root;
        InnerDbGate = applier.Coordinator;
        path = Path.Combine(root,"pending-individual-overrides.json");
        try
        {
            var saved = JsonSerializer.Deserialize<List<PendingIndividualOverride>>(File.ReadAllText(path));
            if (saved == null || saved.Any(x => x?.Track == null || string.IsNullOrWhiteSpace(x.Track.Title) ||
                x.RecordedUtc == default || x.ExpectedLyricsGeneration < 0 || x.ExpectedTranslationGeneration < 0 ||
                !x.LyricsSlot && string.IsNullOrWhiteSpace(x.TranslationOriginalHash)))
                throw new JsonException();
            pending.AddRange(saved);
            count = pending.Count;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (StorageError(e)) { corrupted = true; }
    }

    static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or
        SqliteException or InvalidDataException or JsonException;

    void Persist()
    {
        if (!corrupted)
        {
            try
            {
                if (pending.Count == 0) File.Delete(path);
                else AlbumStateFile.Write(path,pending);
                memoryOnly = false;
            }
            catch (Exception e) when (StorageError(e)) { memoryOnly = true; }
        }
        Volatile.Write(ref count,pending.Count);
    }

    // Both gates are held. Never call the applier from this scope.
    bool TryFlushPendingIndividualOverridesLocked()
    {
        if (corrupted) return false;
        if (pending.Count == 0 && !memoryOnly) return true;
        pending.RemoveAll(item =>
        {
            try
            {
                using var repo = new TranslationRepository(root);
                var live = repo.FindForTrack(item.Track);
                if (item.ExpectedPreferenceId == null && live != null) return false;
                if (live != null && live.PreferenceId == item.ExpectedPreferenceId &&
                    live.LyricsGeneration == item.ExpectedLyricsGeneration &&
                    live.TranslationGeneration == item.ExpectedTranslationGeneration)
                    repo.RecordIndividualOverride(item.Track,item.LyricsSlot,item.TranslationOriginalHash);
                return true;
            }
            catch (Exception e) when (StorageError(e)) { return false; }
        });
        Persist();
        return !HasPendingOverrideProtection;
    }

    void Register(IReadOnlyList<OverrideRecord> records)
    {
        foreach (var record in records)
        {
            AlbumSourcePreference? expected = null;
            for (int attempt=0; ; attempt++)
            {
                try
                {
                    using var repo = new TranslationRepository(root);
                    expected ??= repo.FindForTrack(record.Track);
                    repo.RecordIndividualOverride(record.Track,record.LyricsSlot,record.TranslationOriginalHash);
                    break;
                }
                catch (Exception e) when (StorageError(e))
                {
                    if (attempt < 2) continue;
                    pending.Add(new(record.Track,record.LyricsSlot,record.TranslationOriginalHash,
                        expected?.PreferenceId,expected?.LyricsGeneration ?? 0,expected?.TranslationGeneration ?? 0,
                        DateTimeOffset.UtcNow));
                    Persist();
                    break;
                }
            }
        }
    }

    async Task<T> Locked<T>(Func<Task<T>> work, CancellationToken token)
    {
        await OperationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await InnerDbGate.WaitAsync(token).ConfigureAwait(false);
            // A later synchronous UI caller may wait on these gates. Do not capture its context.
            try { return await Task.Run(work,token).ConfigureAwait(false); }
            finally { InnerDbGate.Release(); }
        }
        finally { OperationGate.Release(); }
    }

    public Task<bool> EnsureOverridesFlushedAsync(CancellationToken token = default) =>
        Locked(() => Task.FromResult(TryFlushPendingIndividualOverridesLocked()),token);

    // Caller holds OperationGate while transitioning from flush to a serialized seed/clear.
    public async Task RequireOverridesFlushedAsync(CancellationToken token = default)
    {
        if (!await LookupDatabase.Run(InnerDbGate,token,TryFlushPendingIndividualOverridesLocked).ConfigureAwait(false))
            throw new InvalidDataException("单曲覆盖记录尚未同步。");
    }

    public T RunIndividualSync<T>(Func<T> dbAction, Func<T,IReadOnlyList<OverrideRecord>> overrideSelector)
    {
        OperationGate.Wait();
        try
        {
            InnerDbGate.Wait();
            try
            {
                TryFlushPendingIndividualOverridesLocked();
                var result = dbAction();
                Register(overrideSelector(result));
                return result;
            }
            finally { InnerDbGate.Release(); }
        }
        finally { OperationGate.Release(); }
    }

    public Task<T> RunIndividualAsync<T>(Func<CancellationToken,Task<T>> dbAction,
        Func<T,IReadOnlyList<OverrideRecord>> overrideSelector, CancellationToken token = default) =>
        Locked(async () =>
        {
            TryFlushPendingIndividualOverridesLocked();
            var result = await dbAction(token).ConfigureAwait(false);
            // A committed write needs protection even if the caller just cancelled.
            Register(overrideSelector(result));
            return result;
        },token);

    public Task<T> RunWithBackupLockAsync<T>(Func<CancellationToken,Task<T>> export, CancellationToken token = default) =>
        Locked(() =>
        {
            if (!TryFlushPendingIndividualOverridesLocked())
                throw new InvalidDataException("单曲覆盖记录尚未同步，无法导出。");
            return export(token);
        },token);
}

public sealed record PersistedAlbumApplyJob(Track SeedTrack, string AlbumKey, string PreferenceId,
    long LyricsGeneration, long TranslationGeneration, AlbumSourceApplyMode Mode, bool TranslateSeed,
    DateTimeOffset CreatedUtc, Guid JobInstanceId);

public enum AlbumApplyJobInspectionStatus { None, Valid, Expired, Invalid }
public sealed record AlbumApplyJobInspection(AlbumApplyJobInspectionStatus Status, PersistedAlbumApplyJob? Job);

public sealed class AlbumApplyJobStore(string root)
{
    static readonly object JobLock = new();
    readonly string path = Path.Combine(root,"album-apply-job.json");

    public void Save(PersistedAlbumApplyJob job)
    {
        if (job.JobInstanceId == Guid.Empty) throw new ArgumentException(nameof(job));
        lock (JobLock) AlbumStateFile.Write(path,job);
    }

    public PersistedAlbumApplyJob? ReadJob()
    {
        lock (JobLock)
        {
            try { return JsonSerializer.Deserialize<PersistedAlbumApplyJob>(File.ReadAllText(path)); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }
    }

    public bool DeleteJob(Guid jobInstanceId)
    {
        lock (JobLock)
        {
            if (jobInstanceId == Guid.Empty || ReadJob()?.JobInstanceId != jobInstanceId) return false;
            File.Delete(path);
            return true;
        }
    }

    public AlbumApplyJobInspection Inspect(AlbumSourcePreference? preference, DateTimeOffset? now = null)
    {
        var job = ReadJob();
        if (job == null) return new(AlbumApplyJobInspectionStatus.None, null);
        if (preference == null || job.SeedTrack == null || job.JobInstanceId == Guid.Empty || !Enum.IsDefined(job.Mode) ||
            string.IsNullOrWhiteSpace(job.AlbumKey) || string.IsNullOrWhiteSpace(job.PreferenceId) ||
            job.AlbumKey != preference.AlbumKey || job.PreferenceId != preference.PreferenceId ||
            job.LyricsGeneration != preference.LyricsGeneration || job.TranslationGeneration != preference.TranslationGeneration ||
            job.TranslateSeed && job.Mode != AlbumSourceApplyMode.LyricsAndTranslation)
            return new(AlbumApplyJobInspectionStatus.Invalid, job);
        var age = (now ?? DateTimeOffset.UtcNow) - job.CreatedUtc;
        if (age < TimeSpan.Zero)
            return new(AlbumApplyJobInspectionStatus.Invalid, job);
        if (job.Mode != AlbumSourceApplyMode.TranslationOnly &&
            (preference.LyricsSource is not {} lyrics || !Enum.IsDefined(lyrics)))
            return new(AlbumApplyJobInspectionStatus.Invalid, job);
        if (job.Mode != AlbumSourceApplyMode.LyricsOnly &&
            (preference.TranslationSource is not {} translation || !Enum.IsDefined(translation) ||
             !AlbumSourceInfo.SupportsTranslation(translation)))
            return new(AlbumApplyJobInspectionStatus.Invalid, job);
        if (job.Mode == AlbumSourceApplyMode.LyricsAndTranslation &&
            preference.LyricsSource != preference.TranslationSource)
            return new(AlbumApplyJobInspectionStatus.Invalid, job);
        if (age > TimeSpan.FromHours(24))
            return new(AlbumApplyJobInspectionStatus.Expired, job);
        return new(AlbumApplyJobInspectionStatus.Valid, job);
    }

    public PersistedAlbumApplyJob? ReadValid(AlbumSourcePreference preference, DateTimeOffset? now = null) =>
        Inspect(preference, now) is { Status: AlbumApplyJobInspectionStatus.Valid, Job: {} job } ? job : null;
}
