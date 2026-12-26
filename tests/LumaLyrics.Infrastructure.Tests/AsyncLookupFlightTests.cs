using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AsyncLookupFlightTests
{
    [Fact]
    public async Task EquivalentConcurrentRequestsShareAndOneConsumerCanCancel()
    {
        var flight = new AsyncLookupFlight<Track, int>();
        var track = new Track("same", "artist", "album", 10000);
        using var firstCancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        async Task<int> Work(CancellationToken token)
        {
            Interlocked.Increment(ref calls); started.TrySetResult();
            await release.Task.WaitAsync(token); return 42;
        }
        var first = flight.RunAsync(track, Work, firstCancellation.Token);
        await started.Task;
        var rest = Enumerable.Range(0, 8).Select(_ => flight.RunAsync(track with {}, Work, default)).ToArray();
        firstCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.All(await Task.WhenAll(rest), n => Assert.Equal(42, n));
        Assert.Equal(1, calls); // 9 consumers, 1 execution
    }

    [Fact]
    public async Task LastConsumerCancelsAndNewRequestDoesNotJoinCancelledFlight()
    {
        var flight = new AsyncLookupFlight<int, int>();
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = flight.RunAsync(1, async token =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); return 0; }
            finally { ended.SetResult(); }
        }, cts.Token);
        await started.Task; cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(7, await flight.RunAsync(1, _ => Task.FromResult(7), default));
    }

    [Fact]
    public async Task FullRecordingIdentityAndLookupModeAreNotCollapsedAndFailureCanRetry()
    {
        var flight = new AsyncLookupFlight<(Track, bool), int>();
        var track = new Track("one", "artist", "album", 12000);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        async Task<int> Work(CancellationToken ct) { Interlocked.Increment(ref calls); await release.Task.WaitAsync(ct); return 1; }
        var keys = new[] { (track, false), (track, true), (track with { DurationMs = 12001 }, false), (track with { Album = "other" }, false), (track with { Title = "ONE" }, false) };
        var tasks = keys.Select(k => flight.RunAsync(k, Work, default)).ToArray();
        release.SetResult(); await Task.WhenAll(tasks);
        Assert.Equal(5, calls);
        await Assert.ThrowsAsync<IOException>(() => flight.RunAsync(keys[0], _ => Task.FromException<int>(new IOException()), default));
        Assert.Equal(2, await flight.RunAsync(keys[0], _ => Task.FromResult(2), default));
    }

    [Fact]
    public async Task ForegroundGateWakesOnlyWhenEveryForegroundConsumerLeaves()
    {
        var gate = new ForegroundActivityGate();
        gate.Enter(); gate.Enter();
        var waiting = gate.WaitAsync(default);
        using var cancelled = new CancellationTokenSource();
        var second = gate.WaitAsync(cancelled.Token);
        gate.Exit(); Assert.True(gate.IsBusy); Assert.False(waiting.IsCompleted);
        cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>second);
        gate.Exit(); await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(gate.IsBusy);
        gate.Enter(); var next = gate.WaitAsync(default); Assert.False(next.IsCompleted); gate.Exit(); await next;
    }
}
