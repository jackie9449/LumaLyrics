using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.Infrastructure.Tests;

public sealed class SharedQueueSnapshotsTests
{
    static MusicQueueSnapshot Queue(string title="fixture")
    {
        var track=new Track(title,"own artist","own album",1000);
        return new(track,[new(track,Inserted:true),new(new("other","own artist","own album",2000)),new(track)],true,true,DateTimeOffset.UtcNow,"own");
    }

    [Fact]
    public async Task ConcurrentConsumersAndQuickPageSwitchShareExactSnapshot()
    {
        using var snapshots=new SharedQueueSnapshots();
        var pending=new TaskCompletionSource<MusicQueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0;
        Task<MusicQueueSnapshot> Read(CancellationToken _){reads++;return pending.Task;}
        var first=snapshots.ReadAsync("apple-0",Read,default);
        var second=snapshots.ReadAsync("apple-0",Read,default);
        Assert.Equal(1,reads);
        var sample=Queue();pending.SetResult(sample);
        var shared=await first;
        Assert.Same(shared,await second);
        Assert.Same(shared,await snapshots.ReadAsync("apple-0",Read,default));
        Assert.True(sample.Upcoming.SequenceEqual(shared.Upcoming));
        Assert.Equal(1,reads);
        Assert.NotSame(sample.Upcoming,shared.Upcoming);
    }

    [Fact]
    public async Task LeavingOneViewDoesNotCancelOtherConsumer()
    {
        using var snapshots=new SharedQueueSnapshots();
        using var leaving=new CancellationTokenSource();
        var pending=new TaskCompletionSource<MusicQueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken native=default;
        Task<MusicQueueSnapshot> Read(CancellationToken token){native=token;return pending.Task;}
        var first=snapshots.ReadAsync("apple-0",Read,leaving.Token);
        var second=snapshots.ReadAsync("apple-0",Read,default);
        leaving.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);
        Assert.False(native.IsCancellationRequested);
        pending.SetResult(Queue());
        Assert.True((await second).Available);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionChangeOrExplicitInvalidationDiscardsLateNativeResults(bool changeContext)
    {
        using var snapshots=new SharedQueueSnapshots();
        var pending=new TaskCompletionSource<MusicQueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken native=default;
        var old=snapshots.ReadAsync("apple-0",token=>{native=token;return pending.Task;},default);
        if(changeContext)Assert.True(snapshots.ObserveContext("apple-1"));else snapshots.Invalidate();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>old);
        Assert.True(native.IsCancellationRequested);
        string key=changeContext?"apple-1":"apple-0";
        var fresh=await snapshots.ReadAsync(key,_=>Task.FromResult(Queue("new")),default);
        pending.SetResult(Queue("old"));
        Assert.Same(fresh,await snapshots.ReadAsync(key,_=>Task.FromResult(Queue("unexpected")),default));
        Assert.Equal("new",fresh.Current!.Title);
    }

    [Fact]
    public async Task LastConsumerCancelsNativeReadAndReentryDoesNotJoinAbandonedFlight()
    {
        using var snapshots=new SharedQueueSnapshots();
        using var leaving=new CancellationTokenSource();
        var pending=new TaskCompletionSource<MusicQueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken native=default;
        var old=snapshots.ReadAsync("apple-0",token=>{native=token;return pending.Task;},leaving.Token);
        leaving.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>old);
        Assert.True(native.IsCancellationRequested);
        var fresh=await snapshots.ReadAsync("apple-0",_=>Task.FromResult(Queue("new")),default);
        pending.SetResult(Queue("old"));
        Assert.Equal("new",fresh.Current!.Title);
        Assert.Same(fresh,await snapshots.ReadAsync("apple-0",_=>Task.FromResult(Queue("unexpected")),default));
    }

    [Fact]
    public async Task InvalidatedOrExpiredCacheDoesNotMasqueradeAsNativeEvidence()
    {
        using var snapshots=new SharedQueueSnapshots(TimeSpan.Zero);
        var first=await snapshots.ReadAsync("apple-0",_=>Task.FromResult(Queue("old")),default);
        var second=await snapshots.ReadAsync("apple-0",_=>Task.FromResult(MusicQueueSnapshot.Unavailable("own unavailable")),default);
        Assert.True(first.Available);Assert.False(second.Available);Assert.False(second.IsComplete);
        var third=await snapshots.ReadAsync("apple-0",_=>Task.FromResult(Queue("partial") with{IsComplete=false}),default);
        Assert.True(third.Available);Assert.False(third.IsComplete);
    }

    [Fact]
    public async Task DisposeCancelsAllConsumersAndIgnoresLateProvider()
    {
        var snapshots=new SharedQueueSnapshots();
        var pending=new TaskCompletionSource<MusicQueueSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken native=default;
        var old=snapshots.ReadAsync("apple-0",token=>{native=token;return pending.Task;},default);
        snapshots.Dispose();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>old);
        Assert.True(native.IsCancellationRequested);
        pending.SetResult(Queue());
        await Assert.ThrowsAsync<ObjectDisposedException>(()=>snapshots.ReadAsync("apple-0",_=>Task.FromResult(Queue()),default));
    }
}
