using System.Diagnostics;
namespace LumaLyrics.Infrastructure;

/// <summary>
/// Shares short-lived native queue observations between the two desktop queue surfaces.
/// The provider never sees a consumer's token: consumers can leave independently.
/// An invalidated or abandoned flight cannot publish a result, even if native code
/// ignores cancellation. A command must still revalidate against its own fresh
/// native observation rather than using this presentation-layer cache.
/// </summary>
internal sealed class SharedQueueSnapshots : IDisposable
{
    readonly object gate=new();
    readonly TimeSpan maximumAge;
    bool disposed;
    string? context;
    Flight? active;
    MusicQueueSnapshot? cached;
    long captured,generation;

    sealed class Flight(long generation)
    {
        internal readonly CancellationTokenSource Cancellation=new();
        internal readonly object CancellationGate=new();
        internal readonly TaskCompletionSource<MusicQueueSnapshot> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly long Generation=generation;
        internal int Consumers;
        internal bool Cancelled,Finished;
    }

    internal SharedQueueSnapshots(TimeSpan? maximumAge=null)
        =>this.maximumAge=maximumAge??TimeSpan.FromSeconds(5);

    // Observe changes even when neither page is visible. A generation/revision
    // change clears the previous queue immediately, not only on the next read.
    internal bool ObserveContext(string key)
    {
        Flight? abandoned;
        lock(gate)
        {
            if(disposed || context==key)return false;
            context=key;
            abandoned=InvalidateLocked();
        }
        Cancel(abandoned);
        return true;
    }

    internal void Invalidate()
    {
        Flight? abandoned;
        lock(gate){if(disposed)return;abandoned=InvalidateLocked();}
        Cancel(abandoned);
    }

    Flight? InvalidateLocked()
    {
        cached=null;generation++;
        var previous=active;
        active=null;
        if(previous is not null){previous.Cancelled=true;previous.Result.TrySetCanceled();}
        return previous;
    }

    internal async Task<MusicQueueSnapshot> ReadAsync(string key,Func<CancellationToken,Task<MusicQueueSnapshot>> provider,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Flight? abandoned=null;
        Flight flight;
        bool start=false;
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(context!=key){context=key;abandoned=InvalidateLocked();}
            if(cached is { } available && Stopwatch.GetElapsedTime(captured)<maximumAge)return available;
            if(active is null){active=new(generation);start=true;}
            flight=active;
            flight.Consumers++;
        }
        Cancel(abandoned);
        if(start)_=ProduceAsync(flight,provider);
        try
        {
            var result=await flight.Result.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock(gate){if(disposed || flight.Generation!=generation)throw new OperationCanceledException();}
            return result;
        }
        finally
        {
            Flight? unused=null;
            lock(gate)
            {
                flight.Consumers--;
                if(flight.Consumers==0 && ReferenceEquals(active,flight) && !flight.Finished)
                    unused=InvalidateLocked();
            }
            Cancel(unused);
        }
    }

    async Task ProduceAsync(Flight flight,Func<CancellationToken,Task<MusicQueueSnapshot>> provider)
    {
        try
        {
            var snapshot=await provider(flight.Cancellation.Token).ConfigureAwait(false);
            lock(gate)
            {
                // Do not publish a late result following invalidation, disposal,
                // consumer cancellation, native handoff or a different session.
                if(!disposed && ReferenceEquals(active,flight) && !flight.Cancelled)
                {
                    // Freeze the exact occurrence sequence. No sorting, grouping or
                    // inference, including duplicate recordings and partial reads.
                    snapshot=snapshot with{Upcoming=Array.AsReadOnly(snapshot.Upcoming.ToArray())};
                    cached=snapshot;captured=Stopwatch.GetTimestamp();
                    flight.Finished=true;active=null;
                    flight.Result.TrySetResult(snapshot);
                }
            }
        }
        catch(OperationCanceledException)
        {
            lock(gate){flight.Finished=true;if(ReferenceEquals(active,flight))active=null;flight.Result.TrySetCanceled();}
        }
        catch(Exception ex)
        {
            lock(gate){flight.Finished=true;if(ReferenceEquals(active,flight))active=null;flight.Result.TrySetException(ex);}
        }
        finally
        {
            lock(gate)
            {
                flight.Finished=true;
                if(ReferenceEquals(active,flight))active=null;
            }
            lock(flight.CancellationGate)flight.Cancellation.Dispose();
        }
    }

    static void Cancel(Flight? flight)
    {
        if(flight is null)return;
        // Native implementations may complete between dropping the coordinator lock
        // and this cancellation. The result TCS was already invalidated under lock.
        lock(flight.CancellationGate)try{flight.Cancellation.Cancel();}catch(ObjectDisposedException){}
    }

    public void Dispose()
    {
        Flight? abandoned;
        lock(gate){if(disposed)return;disposed=true;abandoned=InvalidateLocked();}
        Cancel(abandoned);
    }
}
