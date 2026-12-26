using Android.OS;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Android;

/// <summary>All presentation consumers share one main-looper wake. Replaced deadlines cannot fire.</summary>
internal sealed class AndroidPresentationDispatcher
{
    private readonly Handler handler;
    private readonly AndroidPresentationDeadlines deadlines = new();
    private readonly Java.Lang.Runnable wake;
    private long? armedAt;
    private bool dispatching;
    internal long Wakes { get; private set; }
    internal long Callbacks { get; private set; }

    internal AndroidPresentationDispatcher(Handler handler)
    {
        this.handler = handler;
        wake = new(Dispatch);
    }

    internal void Set(AndroidPresentationSlot slot, long? delay, Action callback)
    {
        deadlines.Set(slot, SystemClock.UptimeMillis(), delay, callback, callback.Target);
        Arm();
    }
    internal void Cancel(AndroidPresentationSlot slot, object? owner)
    {
        deadlines.Cancel(slot, owner);
        Arm();
    }

    private void Arm()
    {
        if (dispatching) return;
        long? next = deadlines.NextAt;
        if (armedAt == next) return;
        handler.RemoveCallbacks(wake);
        armedAt = next;
        if (next is long at) handler.PostDelayed(wake, Math.Max(1, at - SystemClock.UptimeMillis()));
    }

    private void Dispatch()
    {
        armedAt = null;
        Wakes++;
        dispatching = true;
        try
        {
            foreach (var entry in deadlines.Due(SystemClock.UptimeMillis()))
            {
                if (!deadlines.TryTake(entry)) continue;
                Callbacks++;
                entry.Callback();
            }
        }
        finally { dispatching = false; Arm(); }
    }
}
