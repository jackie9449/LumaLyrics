// Small deterministic platform double for AndroidMediaSessionSource. These are
// test-only adapters, not an Android emulator or device power measurement.
using LumaLyrics.Infrastructure;

namespace Java.Lang
{
    public class Object : System.IDisposable { public virtual void Dispose() { } }
    public class RuntimeException : System.Exception { }
    public sealed class SecurityException : RuntimeException { }
    public sealed class Runnable(System.Action run) : Object { public void Run() => run(); }
}
namespace Android.OS
{
    public sealed class Looper { public static Looper MainLooper { get; } = new(); }
    public static class SystemClock
    {
        public static long UptimeMillis() => Handler.Now;
        public static long ElapsedRealtime() => Handler.Now;
    }
    public sealed class Handler
    {
        public Handler(Looper looper) => ArgumentNullException.ThrowIfNull(looper);
        private sealed record Work(Handler Owner, Java.Lang.Runnable Callback, long At, long Sequence);
        [ThreadStatic] private static List<Work>? queue;
        [ThreadStatic] private static long now, sequence;
        private static List<Work> Queue => queue ??= [];
        public static long Now => now;
        public static int Pending => Queue.Count;
        public static void Reset() { Queue.Clear(); now = 100_000; sequence = 0; }
        public void Post(Java.Lang.Runnable callback) => PostDelayed(callback, 0);
        public void PostDelayed(Java.Lang.Runnable callback, long delay) =>
            Queue.Add(new(this, callback, now + delay, ++sequence));
        public void RemoveCallbacks(Java.Lang.Runnable callback) =>
            Queue.RemoveAll(w => ReferenceEquals(w.Owner, this) && ReferenceEquals(w.Callback, callback));
        public void RemoveCallbacksAndMessages(object? token) => Queue.RemoveAll(w => ReferenceEquals(w.Owner, this));
        public static void Advance(long milliseconds)
        {
            long target = now + milliseconds;
            for (int i = 0; ; i++)
            {
                if (i > 100_000) throw new InvalidOperationException("Scheduler spun without making progress.");
                var work = Queue.Where(w => w.At <= target).OrderBy(w => w.At).ThenBy(w => w.Sequence).FirstOrDefault();
                if (work is null) break;
                Queue.Remove(work);
                now = work.At;
                work.Callback.Run();
            }
            now = target;
        }
    }
}
namespace Android.Content
{
    public sealed class ComponentName { }
    public sealed class Context(Android.Media.Session.MediaSessionManager media, Android.App.NotificationManager notifications)
    {
        public const string MediaSessionService = "media";
        public const string NotificationService = "notifications";
        public object GetSystemService(string service) => service == MediaSessionService ? media : notifications;
    }
}
namespace Android.App
{
    public sealed class NotificationManager
    {
        public bool Granted { get; set; } = true;
        public int PermissionChecks { get; private set; }
        public bool IsNotificationListenerAccessGranted(Android.Content.ComponentName component)
        {
            PermissionChecks++;
            return Granted;
        }
    }
}
namespace Android.Graphics
{
    public sealed class Bitmap : Java.Lang.Object
    {
        public int Width => 10;
        public int Height => 10;
        public static Bitmap CreateScaledBitmap(Bitmap bitmap, int width, int height, bool filter) => new();
        public Bitmap Copy(Config config, bool mutable) => new();
        public sealed class Config { public static Config Argb8888 { get; } = new(); }
    }
}
namespace Android.Media
{
    public sealed class MediaMetadata(string title, string artist = "test artist", string album = "test album",
        long duration = 180_000) : Java.Lang.Object
    {
        public const string MetadataKeyTitle = "title", MetadataKeyArtist = "artist", MetadataKeyAlbum = "album",
            MetadataKeyDuration = "duration", MetadataKeyAlbumArt = "albumart", MetadataKeyArt = "art";
        public string? GetString(string key) => key switch { MetadataKeyTitle => title, MetadataKeyArtist => artist, MetadataKeyAlbum => album, _ => null };
        public long GetLong(string key) => key == MetadataKeyDuration ? duration : 0;
        public Android.Graphics.Bitmap? GetBitmap(string key) => null;
    }
}
namespace Android.Media.Session
{
    public enum PlaybackStateCode { None, Playing, Paused, Stopped }
    public sealed class PlaybackState(PlaybackStateCode state, long position = 0, long? elapsed = null, float speed = 1) : Java.Lang.Object
    {
        public const long ActionPlay = 1, ActionPause = 2, ActionPlayPause = 4, ActionSkipToNext = 8,
            ActionSkipToPrevious = 16, ActionSeekTo = 32;
        public PlaybackStateCode State { get; } = state;
        public long Position { get; } = position;
        public long LastPositionUpdateTime { get; } = elapsed ?? Android.OS.SystemClock.ElapsedRealtime();
        public float PlaybackSpeed { get; } = speed;
        public long Actions => 63;
    }
    public sealed class MediaSession
    {
        public sealed record Token(string Id);
    }
    public sealed class MediaController(string package, string id, Android.Media.MediaMetadata? metadata, PlaybackState? state)
    {
        private Android.Media.MediaMetadata? currentMetadata = metadata;
        private PlaybackState? currentState = state;
        private readonly List<Callback> callbacks = [];
        public string PackageName { get; } = package;
        public MediaSession.Token SessionToken { get; } = new(id);
        public int MetadataReads { get; private set; }
        public int StateReads { get; private set; }
        public int RegisteredCallbacks => callbacks.Count;
        public Callback? LastCallback { get; private set; }
        public Android.Media.MediaMetadata? Metadata { get { MetadataReads++; return currentMetadata; } }
        public PlaybackState? PlaybackState { get { StateReads++; return currentState; } }
        public void RegisterCallback(Callback callback, Android.OS.Handler handler) { callbacks.Add(callback); LastCallback = callback; }
        public void UnregisterCallback(Callback callback) => callbacks.Remove(callback);
        public void SetState(PlaybackState? next, bool signal = true)
        {
            currentState = next;
            if (signal) foreach (var callback in callbacks.ToArray()) callback.OnPlaybackStateChanged(next);
        }
        public void SetMetadata(Android.Media.MediaMetadata? next, bool signal = true)
        {
            currentMetadata = next;
            if (signal) foreach (var callback in callbacks.ToArray()) callback.OnMetadataChanged(next);
        }
        public void Destroy() { foreach (var callback in callbacks.ToArray()) callback.OnSessionDestroyed(); }
        public TransportControls GetTransportControls() => Controls;
        public TransportControls Controls { get; } = new();
        public sealed class TransportControls
        {
            public string? LastAction { get; private set; }
            public long? LastSeek { get; private set; }
            public void Play() => LastAction = "play";
            public void Pause() => LastAction = "pause";
            public void SkipToNext() => LastAction = "next";
            public void SkipToPrevious() => LastAction = "previous";
            public void SeekTo(long position) { LastAction = "seek"; LastSeek = position; }
        }
        public class Callback : Java.Lang.Object
        {
            public virtual void OnMetadataChanged(Android.Media.MediaMetadata? data) { }
            public virtual void OnPlaybackStateChanged(PlaybackState? data) { }
            public virtual void OnSessionDestroyed() { }
        }
    }
    public sealed class MediaSessionManager
    {
        private IOnActiveSessionsChangedListener? listener;
        private IList<MediaController> controllers = [];
        public int FullScans { get; private set; }
        public bool Registered => listener is not null;
        public IList<MediaController> GetActiveSessions(Android.Content.ComponentName name) { FullScans++; return controllers.ToList(); }
        public void AddOnActiveSessionsChangedListener(IOnActiveSessionsChangedListener target, Android.Content.ComponentName name,
            Android.OS.Handler handler) => listener = target;
        public void RemoveOnActiveSessionsChangedListener(IOnActiveSessionsChangedListener target)
        { if (ReferenceEquals(target, listener)) listener = null; }
        public void SetSessions(IList<MediaController> next, bool signal = true)
        { controllers = next; if (signal) listener?.OnActiveSessionsChanged(next); }
        public interface IOnActiveSessionsChangedListener { void OnActiveSessionsChanged(IList<MediaController>? controllers); }
    }
}
namespace LumaLyrics.Android
{
    public static class LyricsNotificationListenerService
    {
        public static bool IsConnected { get; private set; } = true;
        public static global::Android.Content.ComponentName ComponentName { get; } = new();
        public static event Action? ConnectionChanged;
        public static bool TryRequestRebind(AppLog log, bool force = false) => false;
        public static void SetConnected(bool connected)
        {
            if (IsConnected == connected) return;
            IsConnected = connected;
            ConnectionChanged?.Invoke();
        }
    }
}
