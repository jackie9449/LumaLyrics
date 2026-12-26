namespace LumaLyrics.Infrastructure;

/// <summary>Only equivalent in-flight work is shared. Each caller owns its cancellation;
/// the underlying operation is cancelled only when its final consumer leaves.</summary>
public sealed class AsyncLookupFlight<TKey, TResult> where TKey : notnull
{
    private sealed class Entry
    {
        public readonly CancellationTokenSource Cancellation = new();
        public Task<TResult> Task = null!;
        public int Consumers;
    }
    private readonly object gate = new();
    private readonly Dictionary<TKey, Entry> active = new();

    public async Task<TResult> RunAsync(TKey key, Func<CancellationToken, Task<TResult>> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Entry entry;
        lock (gate)
        {
            if (!active.TryGetValue(key, out entry!) || entry.Task.IsCompleted)
            {
                entry = new Entry();
                active[key] = entry;
                var owned = entry;
                entry.Task = Task.Run(() => work(owned.Cancellation.Token));
                // Observe exceptions even if every caller cancelled before the operation completed.
                _ = entry.Task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            entry.Consumers++;
        }
        try { return await entry.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            bool release;
            lock (gate)
            {
                release = --entry.Consumers == 0;
                if (release && active.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                    active.Remove(key);
            }
            if (release)
            {
                if (!entry.Task.IsCompleted) entry.Cancellation.Cancel();
                _ = entry.Task.ContinueWith(_ => entry.Cancellation.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}

/// <summary>Broadcasts transition to idle without a periodic foreground polling loop.</summary>
public sealed class ForegroundActivityGate
{
    private readonly object gate = new();
    private int count;
    private TaskCompletionSource? idle;
    public bool IsBusy { get { lock (gate) return count != 0; } }
    public void Enter() { lock (gate) { if (count++ == 0) idle = new(TaskCreationOptions.RunContinuationsAsynchronously); } }
    public void Exit()
    {
        lock (gate)
        {
            if (--count == 0) { idle!.TrySetResult(); idle = null; }
        }
    }
    public async Task WaitAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task wait;
            lock (gate) { if (count == 0) return; wait = idle!.Task; }
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }
}
