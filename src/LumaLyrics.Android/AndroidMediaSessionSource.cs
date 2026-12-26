using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using MediaController = global::Android.Media.Session.MediaController;
using PlayState = LumaLyrics.Core.PlayState;

namespace LumaLyrics.Android;

public sealed class AndroidMediaSessionSource : IPlaybackSource
{
    private readonly Handler handler = new(Looper.MainLooper!);
    private readonly MediaSessionManager manager;
    private readonly NotificationManager notifications;
    private readonly AppLog log;
    private readonly Func<string> preferredPackage;
    private readonly Java.Lang.Runnable pollRunnable, eventRunnable, connectionRunnable;
    private readonly List<SessionEntry> sessions = [];
    private bool activeMode, eventQueued, metadataDirty, selectionDirty, forceFull;
    private long lastScanAt, lastProbeAt, recoveringUntil;
    private readonly long startedAt = SystemClock.ElapsedRealtime();
    private long fullScans, listEvents, stateEvents, metadataEvents, metadataReads, stateReads, samples, missedEvents;

    public AndroidMediaSessionSource(Context context, AppLog log, Func<string> preferredPackage)
    {
        this.log = log;
        this.preferredPackage = preferredPackage;
        manager = (MediaSessionManager)context.GetSystemService(Context.MediaSessionService)!;
        notifications = (NotificationManager)context.GetSystemService(Context.NotificationService)!;
        pollRunnable = new(Poll);
        eventRunnable = new(DrainEvents);
        connectionRunnable = new(() => Refresh(false));
    }

    private SessionListener? listener;
    private SessionEntry? selected;
    private Track? selectedTrack;
    private long generation, revision, nativeTimeline;
    private DateTimeOffset? timelineUtc;
    private bool? lastConnected, lastGranted;
    private string lastSessionsKey = "";
    private string? lastSelectedPkg, lastIssue;

    public string? PackageName => selected?.Package;
    public bool IsListenerAccessGranted { get; private set; }
    public IReadOnlyList<string> ActiveSessionPackages { get; private set; } = [];
    public string? LastRefreshIssue { get; private set; }
    public PlaybackSnapshot? Latest { get; private set; }
    public Bitmap? CurrentArtwork { get; private set; }
    // Bound missed-art retries; a metadata callback always resets the deadline.
    private long artworkRetryAt;
    public event Action<PlaybackSnapshot?>? Changed;
    internal event Action? DiagnosticsChanged;

    internal string PerformanceSummary => $"ElapsedMs={Math.Max(0, SystemClock.ElapsedRealtime() - startedAt)} " +
        $"ConsumerActive={activeMode} FullScans={Interlocked.Read(ref fullScans)} SessionListEvents={Interlocked.Read(ref listEvents)} " +
        $"StateCallbacks={Interlocked.Read(ref stateEvents)} MetadataCallbacks={Interlocked.Read(ref metadataEvents)} " +
        $"MetadataReads={Interlocked.Read(ref metadataReads)} StateReads={Interlocked.Read(ref stateReads)} " +
        $"SelectedSamples={Interlocked.Read(ref samples)} WatchdogMisses={Interlocked.Read(ref missedEvents)}";

    public Task StartAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (listener is not null) return Task.CompletedTask;
        listener = new(this);
        LyricsNotificationListenerService.ConnectionChanged += OnConnectionChanged;
        Refresh();
        return Task.CompletedTask;
    }

    private void OnConnectionChanged()
    {
        // Also safe when invoked off the main looper; only the main handler owns sessions.
        handler.RemoveCallbacks(connectionRunnable);
        handler.Post(connectionRunnable);
    }

    private bool Healthy => listener is { Registered: true } && IsListenerAccessGranted &&
        LastRefreshIssue is null;

    private void SchedulePoll()
    {
        handler.RemoveCallbacks(pollRunnable);
        if (listener is null || !activeMode) return;
        long now = SystemClock.UptimeMillis();
        long? full = AndroidMediaPowerPolicy.NextFullScan(activeMode, Healthy);
        long? sample = AndroidMediaPowerPolicy.NextSample(activeMode, selected is not null,
            Latest?.Status ?? PlayState.Closed, now < recoveringUntil);
        long due = full is long scan ? lastScanAt + scan : long.MaxValue;
        if (sample is long interval) due = Math.Min(due, lastProbeAt + interval);
        if (due != long.MaxValue) handler.PostDelayed(pollRunnable, Math.Max(1, due - now));
    }

    private void Poll()
    {
        if (listener is null || !activeMode) return;
        long now = SystemClock.UptimeMillis();
        var before = Latest;
        if (AndroidMediaPowerPolicy.NextFullScan(activeMode, Healthy) is long scan && now - lastScanAt >= scan)
        {
            Refresh();
            NoteWatchdogMiss(before);
            SchedulePoll();
            return;
        }
        if (selected is { } current &&
            AndroidMediaPowerPolicy.NextSample(activeMode, true, Latest?.Status ?? PlayState.Closed,
                now < recoveringUntil) is long interval && now - lastProbeAt >= interval)
        {
            try
            {
                // Read only the selected controller, never enumerate all sessions for
                // position health. Metadata is sampled here to recover dropped callbacks.
                ReadState(current);
                ChooseAndSample(readMetadata: true, readSelectedState: false);
                NoteWatchdogMiss(before);
            }
            catch (Java.Lang.RuntimeException) { Refresh(); }
        }
        SchedulePoll();
    }

    private void NoteWatchdogMiss(PlaybackSnapshot? before)
    {
        if (!AndroidMediaPowerPolicy.MissedSemanticChange(before, Latest)) return;
        Interlocked.Increment(ref missedEvents);
        recoveringUntil = SystemClock.UptimeMillis() + AndroidMediaPowerPolicy.RecoveryWindowMs;
    }

    public void SetActiveMode(bool active)
    {
        if (activeMode == active) return;
        activeMode = active;
        if (listener is null) return;
        if (active)
        {
            // Coalesce with the explicit refresh that an entering Activity or screen-on
            // event may perform in the same looper turn.
            forceFull = true;
            QueueEvents();
        }
        else
        {
            handler.RemoveCallbacks(pollRunnable);
        }
    }

    internal void Refresh() => Refresh(false);

    // A visible surface can request a fresh publication after screen sleep even if
    // its media properties are identical. The runtime owns clock invalidation.
    internal void Refresh(bool requestRebindIfNeeded, bool forcePublish = false)
    {
        if (listener is null) return;
        handler.RemoveCallbacks(eventRunnable);
        eventQueued = metadataDirty = selectionDirty = forceFull = false;
        lastScanAt = SystemClock.UptimeMillis();
        Interlocked.Increment(ref fullScans);
        bool connected = LyricsNotificationListenerService.IsConnected;
        bool granted;
        try
        {
            granted = notifications.IsNotificationListenerAccessGranted(LyricsNotificationListenerService.ComponentName);
        }
        catch (Java.Lang.RuntimeException) { granted = connected; }

        IsListenerAccessGranted = granted;
        string? issue = null;
        try
        {
            if (!granted && !connected)
            {
                UnregisterListener();
                ClearSessions(forcePublish);
                return;
            }

            if (granted && !connected)
                LyricsNotificationListenerService.TryRequestRebind(log, force: requestRebindIfNeeded);

            if (!listener.Registered)
            {
                manager.AddOnActiveSessionsChangedListener(listener, LyricsNotificationListenerService.ComponentName, handler);
                listener.Registered = true;
            }

            ApplySessions(manager.GetActiveSessions(LyricsNotificationListenerService.ComponentName), forcePublish);
        }
        catch (Java.Lang.RuntimeException e)
        {
            issue = e is Java.Lang.SecurityException
                ? "Media session access denied." : $"Media session refresh failed ({e.GetType().Name}).";
            UnregisterListener();
            ClearSessions(forcePublish);
        }
        finally
        {
            LastRefreshIssue = issue;
            LogRefreshTransitions(granted, connected);
            SchedulePoll();
        }
    }

    private void LogRefreshTransitions(bool granted, bool connected)
    {
        string sessionsKey = string.Join(",", ActiveSessionPackages);
        string? package = PackageName;
        string? issue = LastRefreshIssue;
        if (lastGranted == granted && lastConnected == connected && lastSessionsKey == sessionsKey &&
            lastSelectedPkg == package && lastIssue == issue) return;

        if (lastConnected != connected || lastGranted != granted)
        {
            if (connected) log.Info("AndroidMedia", "Notification listener connected.");
            else if (granted) log.Info("AndroidMedia", "Notification listener permission granted (service unbound); querying active media sessions directly.");
            else log.Info("AndroidMedia", "Notification listener permission not granted.");
        }
        if (lastSessionsKey != sessionsKey)
            log.Debug("AndroidMedia", $"Active sessions: {(sessionsKey.Length == 0 ? "none" : sessionsKey)}.");
        if (lastSelectedPkg != package)
            log.Info("AndroidMedia", $"Selected media package: {package ?? "none"}.");
        if (lastIssue != issue)
        {
            if (issue is null) log.Info("AndroidMedia", "Media session refresh recovered.");
            else log.Warn("AndroidMedia", issue);
        }

        lastConnected = connected;
        lastGranted = granted;
        lastSessionsKey = sessionsKey;
        lastSelectedPkg = package;
        lastIssue = issue;
        DiagnosticsChanged?.Invoke();
    }

    private void UnregisterListener()
    {
        if (listener is not { Registered: true }) return;
        listener.Registered = false;
        try { manager.RemoveOnActiveSessionsChangedListener(listener); }
        catch (Java.Lang.RuntimeException) { }
    }

    private void ApplySessions(IList<MediaController>? controllers, bool forcePublish = false)
    {
        // Retain controllers and callback ownership by session token, not package.
        // Several sessions can belong to one package; a stale token must not render.
        var next = new List<SessionEntry>();
        try
        {
            foreach (var controller in controllers ?? [])
            {
                var token = controller.SessionToken;
                if (token is null || next.Any(e => e.Token.Equals(token))) continue;
                var entry = sessions.FirstOrDefault(e => e.Alive && e.Token.Equals(token));
                if (entry is null)
                {
                    entry = new SessionEntry(this, controller, token);
                    next.Add(entry);
                    controller.RegisterCallback(entry.Callback, handler);
                }
                else next.Add(entry);
                ReadState(entry);
            }
        }
        catch
        {
            foreach (var entry in next)
                if (!sessions.Contains(entry)) ReleaseEntry(entry);
            throw;
        }
        foreach (var entry in sessions)
            if (!next.Contains(entry)) ReleaseEntry(entry);
        sessions.Clear();
        sessions.AddRange(next);
        ActiveSessionPackages = sessions.Select(e => e.Package).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        ChooseAndSample(readMetadata: true, readSelectedState: false, forcePublish);
    }

    private void ClearSessions(bool forcePublish = false)
    {
        foreach (var entry in sessions) ReleaseEntry(entry);
        sessions.Clear();
        ActiveSessionPackages = [];
        Select(null);
        Publish(null, force: forcePublish);
    }

    private static void ReleaseEntry(SessionEntry entry)
    {
        entry.Alive = false;
        try { entry.Controller.UnregisterCallback(entry.Callback); }
        catch (Java.Lang.RuntimeException) { }
        // No Dispose here: an already-enqueued platform callback may still be
        // delivered. Alive and ownership checks reject it; GC releases the peer.
    }

    private void Select(SessionEntry? entry)
    {
        if (ReferenceEquals(selected, entry)) return;
        selected = entry;
        selectedTrack = null;
        artworkRetryAt = 0;
        SetArtwork(null);
        generation++;
        nativeTimeline = 0;
        timelineUtc = null;
    }

    private void ReadState(SessionEntry entry)
    {
        Interlocked.Increment(ref stateReads);
        using var state = entry.Controller.PlaybackState;
        entry.State = NativeState.From(state);
    }

    private void ChooseAndSample(bool readMetadata, bool readSelectedState, bool forcePublish = false)
    {
        int index = AndroidMediaPowerPolicy.SelectSession(
            sessions.Select(e => (e.Package, e.State.Status == PlayState.Playing)).ToArray(), preferredPackage());
        var next = index < 0 ? null : sessions[index];
        bool selectionChanged = !ReferenceEquals(selected, next);
        Select(next);
        if (next is null)
        {
            Publish(null, force: forcePublish);
            return;
        }
        if (selectionChanged || readSelectedState) ReadState(next);
        Sample(next, readMetadata || selectionChanged, forcePublish);
    }

    private void Sample(SessionEntry entry, bool readMetadata, bool forcePublish)
    {
        if (!entry.Alive || !ReferenceEquals(selected, entry)) return;
        Interlocked.Increment(ref samples);
        bool artworkChanged = false;
        if (readMetadata)
        {
            lastProbeAt = SystemClock.UptimeMillis();
            Interlocked.Increment(ref metadataReads);
            using var metadata = entry.Controller.Metadata;
            var title = metadata?.GetString(MediaMetadata.MetadataKeyTitle);
            if (string.IsNullOrWhiteSpace(title))
            {
                selectedTrack = null;
                artworkRetryAt = 0;
                SetArtwork(null);
                Publish(null, force: forcePublish);
                return;
            }
            var duration = metadata!.GetLong(MediaMetadata.MetadataKeyDuration);
            var track = new Track(title, metadata.GetString(MediaMetadata.MetadataKeyArtist) ?? "",
                metadata.GetString(MediaMetadata.MetadataKeyAlbum) ?? "", duration > 0 ? duration : null);
            if (entry.Package == "com.apple.android.music") track = TrackMetadata.FromAppleSession(track);
            bool recordingChanged = Latest?.Track != track || Latest.Generation != generation;
            if (recordingChanged) revision++;
            selectedTrack = track;
            if (AndroidRenderPowerPolicy.ShouldProbeArtwork(recordingChanged, CurrentArtwork is not null, lastProbeAt, artworkRetryAt))
            {
                using var cover = metadata.GetBitmap(MediaMetadata.MetadataKeyAlbumArt) ?? metadata.GetBitmap(MediaMetadata.MetadataKeyArt);
                Bitmap? artwork = null;
                if (cover is not null)
                {
                    float scale = Math.Min(1f, 384f / Math.Max(cover.Width, cover.Height));
                    artwork = scale < 1 ? Bitmap.CreateScaledBitmap(cover, Math.Max(1, (int)(cover.Width * scale)),
                        Math.Max(1, (int)(cover.Height * scale)), true) : cover.Copy(Bitmap.Config.Argb8888!, false);
                }
                artworkRetryAt = AndroidRenderPowerPolicy.ArtworkRetryAt(artwork is not null, lastProbeAt);
                artworkChanged = CurrentArtwork is not null || artwork is not null;
                SetArtwork(artwork);
            }
        }
        if (selectedTrack is not { } currentTrack)
        {
            Publish(null, force: forcePublish);
            return;
        }

        var state = entry.State;
        var now = DateTimeOffset.UtcNow;
        bool available = state.Position >= 0 && state.LastPositionUpdateTime > 0;
        if (available && nativeTimeline != state.LastPositionUpdateTime)
        {
            nativeTimeline = state.LastPositionUpdateTime;
            var ageMs = Math.Max(0, SystemClock.ElapsedRealtime() - state.LastPositionUpdateTime);
            timelineUtc = now - TimeSpan.FromMilliseconds(ageMs);
        }
        bool Supports(long action) => (state.Actions & action) != 0;
        Publish(new(entry.Package, generation, revision, currentTrack, state.Status, state.Rate,
            available ? state.Position : null, available ? timelineUtc : null, now, TimeProvider.System.GetTimestamp(),
            available ? PositionQuality.Reliable : PositionQuality.Unavailable,
            Supports(PlaybackState.ActionPlay | PlaybackState.ActionPlayPause),
            Supports(PlaybackState.ActionPause | PlaybackState.ActionPlayPause),
            Supports(PlaybackState.ActionSkipToNext), Supports(PlaybackState.ActionSkipToPrevious),
            Supports(PlaybackState.ActionSeekTo)), artworkChanged, forcePublish);
    }

    private void SetArtwork(Bitmap? artwork)
    {
        var previous = CurrentArtwork;
        CurrentArtwork = artwork;
        previous?.Dispose();
    }

    private void Publish(PlaybackSnapshot? snapshot, bool artworkChanged = false, bool force = false)
    {
        var previous = Latest;
        Latest = snapshot;
        if (!force && !artworkChanged && (snapshot is null ? previous is null : snapshot.HasSameMediaState(previous))) return;
        Changed?.Invoke(snapshot);
    }

    private void QueueEvents()
    {
        if (listener is null || eventQueued) return;
        eventQueued = true;
        handler.Post(eventRunnable);
    }

    private void DrainEvents()
    {
        eventQueued = false;
        if (listener is null) return;
        if (forceFull) { Refresh(); return; }
        bool readMetadata = metadataDirty, reselect = selectionDirty;
        metadataDirty = selectionDirty = false;
        try
        {
            // The state callback carries all timing/control evidence. Only a metadata
            // change (or different selected token) reads metadata from Binder.
            if (reselect || selected is null) ChooseAndSample(readMetadata, readSelectedState: readMetadata);
            else if (selected is { } current)
            {
                if (readMetadata) ReadState(current);
                Sample(current, readMetadata, forcePublish: false);
            }
            LogRefreshTransitions(IsListenerAccessGranted, LyricsNotificationListenerService.IsConnected);
        }
        catch (Java.Lang.RuntimeException) { Refresh(); }
        finally { SchedulePoll(); }
    }

    private void OnSessionsChanged(SessionListener sender, IList<MediaController>? controllers)
    {
        if (!ReferenceEquals(listener, sender) || !sender.Registered) return;
        Interlocked.Increment(ref listEvents);
        // A queued list payload may predate an explicit refresh or token
        // destruction. Coalesce list signals, then read the current list once.
        // This also rechecks permission after an empty-list access revocation.
        forceFull = true;
        QueueEvents();
    }

    private void OnState(SessionEntry entry, PlaybackState? state)
    {
        if (!entry.Alive || !sessions.Contains(entry)) return;
        Interlocked.Increment(ref stateEvents);
        bool wasPlaying = entry.State.Status == PlayState.Playing;
        entry.State = NativeState.From(state);
        bool playingChanged = wasPlaying != (entry.State.Status == PlayState.Playing);
        if (playingChanged) selectionDirty = true;
        if (ReferenceEquals(selected, entry) || playingChanged) QueueEvents();
    }

    private void OnMetadata(SessionEntry entry)
    {
        if (!entry.Alive || !sessions.Contains(entry)) return;
        Interlocked.Increment(ref metadataEvents);
        if (!ReferenceEquals(selected, entry)) return;
        artworkRetryAt = 0;
        metadataDirty = true;
        QueueEvents();
    }

    private void OnDestroyed(SessionEntry entry)
    {
        if (!entry.Alive || !sessions.Contains(entry)) return;
        ReleaseEntry(entry);
        sessions.Remove(entry);
        if (ReferenceEquals(selected, entry))
        {
            Select(null);
            Publish(null);
        }
        forceFull = true;
        QueueEvents();
    }

    public Task ControlAsync(string action, long? seekMs = null)
    {
        Refresh();
        var state = Latest;
        var controls = selected?.Controller.GetTransportControls();
        if (state is null || controls is null) return Task.CompletedTask;
        switch (action)
        {
            case "play" when state.CanPlay: controls.Play(); break;
            case "pause" when state.CanPause: controls.Pause(); break;
            case "next" when state.CanNext: controls.SkipToNext(); break;
            case "previous" when state.CanPrevious: controls.SkipToPrevious(); break;
            case "seek" when state.CanSeek && seekMs is >= 0: controls.SeekTo(seekMs.Value); break;
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        LyricsNotificationListenerService.ConnectionChanged -= OnConnectionChanged;
        handler.RemoveCallbacksAndMessages(null);
        UnregisterListener();
        listener = null;
        ClearSessions();
        pollRunnable.Dispose();
        eventRunnable.Dispose();
        connectionRunnable.Dispose();
        return ValueTask.CompletedTask;
    }

    private readonly record struct NativeState(PlayState Status, long Position, long LastPositionUpdateTime, float? Rate, long Actions)
    {
        internal static NativeState From(PlaybackState? state) => new(state?.State switch
        {
            PlaybackStateCode.Playing => PlayState.Playing,
            PlaybackStateCode.Paused => PlayState.Paused,
            PlaybackStateCode.Stopped => PlayState.Stopped,
            _ => PlayState.Closed
        }, state?.Position ?? -1, state?.LastPositionUpdateTime ?? 0, state?.PlaybackSpeed, state?.Actions ?? 0);
    }

    private sealed class SessionEntry
    {
        internal readonly MediaController Controller;
        internal readonly MediaSession.Token Token;
        internal readonly string Package;
        internal readonly ControllerCallback Callback;
        internal bool Alive = true;
        internal NativeState State;
        internal SessionEntry(AndroidMediaSessionSource owner, MediaController controller, MediaSession.Token token)
        {
            Controller = controller;
            Token = token;
            Package = controller.PackageName ?? "";
            Callback = new(owner, this);
        }
    }

    private sealed class SessionListener(AndroidMediaSessionSource source) : Java.Lang.Object, MediaSessionManager.IOnActiveSessionsChangedListener
    {
        public bool Registered { get; set; }
        public void OnActiveSessionsChanged(IList<MediaController>? controllers) => source.OnSessionsChanged(this, controllers);
    }

    private sealed class ControllerCallback(AndroidMediaSessionSource source, SessionEntry entry) : MediaController.Callback
    {
        public override void OnMetadataChanged(MediaMetadata? metadata) => source.OnMetadata(entry);
        public override void OnPlaybackStateChanged(PlaybackState? state) => source.OnState(entry, state);
        public override void OnSessionDestroyed() => source.OnDestroyed(entry);
    }
}
