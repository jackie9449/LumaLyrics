using System.Diagnostics;
using LumaLyrics.Core;
using Windows.Media.Control;
namespace LumaLyrics.Windows;

public sealed class GsmtcPlaybackSource : IPlaybackSource
{
    GlobalSystemMediaTransportControlsSessionManager? manager;
    GlobalSystemMediaTransportControlsSession? selected;
    readonly SemaphoreSlim gate = new(1);
    readonly object preferenceGate=new();
    readonly CancellationTokenSource lifetime = new();
    bool Stopping=>lifetime.IsCancellationRequested;
    Task? poll; long generation, revision, preferenceRevision, selectedPreferenceRevision; string? fingerprint;
    PlaybackSnapshot? latest;
    public PlaybackSnapshot? Latest=>Volatile.Read(ref latest);
    void Publish(PlaybackSnapshot? snapshot)
    {
        var previous=Volatile.Read(ref latest);
        if(previous is null && snapshot is null)return;
        // Native confirmation also needs the capture time of unchanged observations.
        Volatile.Write(ref latest,snapshot);
        if(snapshot?.HasSameMediaState(previous)==true)return;
        Changed?.Invoke(snapshot);
    }
    string? preferredId; DateTimeOffset? minimumTimeline;
    string[] sessionIds=[];
    public event Action<PlaybackSnapshot?>? Changed;
    public event Action<string>? Error;
    public event Action? SessionsUpdated;
    public IReadOnlyList<string> SessionIds => Volatile.Read(ref sessionIds);
    public string? PreferredId => Volatile.Read(ref preferredId);
    public string? SelectedId => Interlocked.Read(ref selectedPreferenceRevision)==PreferenceRevision?Volatile.Read(ref selected)?.SourceAppUserModelId:null;
    public long PreferenceRevision=>Interlocked.Read(ref preferenceRevision);
    public GsmtcPlaybackSource(string? preferred = null) { preferredId = PlaybackSessions.NormalizePreference(preferred); }
    public async Task StartAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            if(Stopping || manager is not null)return;
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(token);
            manager.SessionsChanged += OnSessions;
            manager.CurrentSessionChanged += OnCurrent;
            await RefreshCoreAsync(PreferenceRevision);
            poll = Task.Run(async () => {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                try { while (await timer.WaitForNextTickAsync(lifetime.Token)) await RefreshAsync(); }
                catch (OperationCanceledException) { }
            }, lifetime.Token);
        }
        finally{gate.Release();}
    }
    public async Task SelectAsync(string? id)
    {
        if(Stopping)return;
        id=PlaybackSessions.NormalizePreference(id);
        long version;
        lock(preferenceGate){Volatile.Write(ref preferredId,id);version=Interlocked.Increment(ref preferenceRevision);}
        await gate.WaitAsync(lifetime.Token);
        try
        {
            if(Stopping || version!=PreferenceRevision)return;
            // Clear old media before attaching the newly requested app, even if it is absent.
            Detach();Publish(null);
            await RefreshCoreAsync(version);
            SessionsUpdated?.Invoke();
        }
        finally{gate.Release();}
    }
    public async Task ReconnectAsync()
    {
        if(manager is null){await StartAsync();return;}
        if(Stopping)return;
        await gate.WaitAsync(lifetime.Token);
        try{Detach();Publish(null);await RefreshCoreAsync(PreferenceRevision);}
        finally{gate.Release();}
    }
    async void OnSessions(GlobalSystemMediaTransportControlsSessionManager s, SessionsChangedEventArgs e) => await RefreshAsync();
    async void OnCurrent(GlobalSystemMediaTransportControlsSessionManager s, CurrentSessionChangedEventArgs e) => await RefreshAsync();
    async void OnMedia(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => await RefreshAsync();
    async void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => await RefreshAsync();
    async void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) { try { await Task.Delay(120,lifetime.Token); await RefreshAsync(); } catch(OperationCanceledException) { } }
    void Detach()
    {
        if (selected is not null) { selected.MediaPropertiesChanged -= OnMedia; selected.PlaybackInfoChanged -= OnPlayback; selected.TimelinePropertiesChanged -= OnTimeline; }
        Volatile.Write(ref selected,null); fingerprint = null; minimumTimeline=null; generation++;
    }
    public async Task RefreshAsync()
    {
        if (Stopping || !await gate.WaitAsync(0)) return;
        try { await RefreshCoreAsync(PreferenceRevision); }
        finally { gate.Release(); }
    }
    async Task RefreshCoreAsync(long preferenceVersion)
    {
        try
        {
            var sessions = manager?.GetSessions();
            if (sessions is null || Stopping || preferenceVersion!=PreferenceRevision) return;
            var ids=sessions.Select(s=>s.SourceAppUserModelId).Where(id=>!string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            bool changed=!ids.SequenceEqual(SessionIds,StringComparer.Ordinal);
            if(changed)Volatile.Write(ref sessionIds,ids);
            var system=manager?.GetCurrentSession();
            var chosen=PlaybackSessions.Choose(ids,PreferredId,system?.SourceAppUserModelId,SelectedId);
            var next=chosen is null?null:
                selected is { } old && old.SourceAppUserModelId==chosen && sessions.Any(s=>s.Equals(old))?old:
                system is not null && system.SourceAppUserModelId==chosen && sessions.Any(s=>s.Equals(system))?system:
                sessions.FirstOrDefault(s=>s.SourceAppUserModelId==chosen);
            if(!ReferenceEquals(next,selected))
            {
                Detach();Publish(null);
                Volatile.Write(ref selected,next);
                if(next is not null) { generation++; next.MediaPropertiesChanged += OnMedia; next.PlaybackInfoChanged += OnPlayback; next.TimelinePropertiesChanged += OnTimeline; }
                changed=true;
            }
            Interlocked.Exchange(ref selectedPreferenceRevision,preferenceVersion);
            if(changed)SessionsUpdated?.Invoke();
            if (selected is null) { Publish(null); return; }
            var session = selected; var gen = generation;
            var m = await session.TryGetMediaPropertiesAsync().AsTask(lifetime.Token).WaitAsync(TimeSpan.FromSeconds(6),lifetime.Token);
            if (!Current(session,gen,preferenceVersion)) return;
            var p = session.GetPlaybackInfo(); var t = session.GetTimelineProperties();
            double duration = (t.EndTime - t.StartTime).TotalMilliseconds;
            var track = new Track(m.Title, m.Artist, m.AlbumTitle, duration > 0 ? duration : null);
            if(PlaybackSessions.IsApple(session.SourceAppUserModelId))track=TrackMetadata.FromAppleSession(track);
            if (track.Fingerprint != fingerprint) { if(fingerprint is not null)minimumTimeline=DateTimeOffset.UtcNow; fingerprint = track.Fingerprint; revision++; }
            bool staleForTrack=minimumTimeline.HasValue && t.LastUpdatedTime<minimumTimeline.Value;
            if(staleForTrack)track=track with{DurationMs=null};
            var state = p.PlaybackStatus switch { GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => PlayState.Playing, GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => PlayState.Paused, GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => PlayState.Closed, _ => PlayState.Stopped };
            var quality = !staleForTrack && t.LastUpdatedTime.Year > 2000 && duration > 0 ? PositionQuality.Estimated : PositionQuality.Unavailable;
            var c = p.Controls;
            lock(preferenceGate)if(Current(session,gen,preferenceVersion))
                Publish(new(session.SourceAppUserModelId, generation, revision, track, state, p.PlaybackRate,
                    quality != PositionQuality.Unavailable ? (t.Position - t.StartTime).TotalMilliseconds : null,
                    t.LastUpdatedTime.Year > 2000 ? t.LastUpdatedTime : null, DateTimeOffset.UtcNow, Stopwatch.GetTimestamp(), quality,
                    c.IsPlayEnabled, c.IsPauseEnabled, c.IsNextEnabled, c.IsPreviousEnabled, c.IsPlaybackPositionEnabled));
        }
        catch (OperationCanceledException) when(Stopping){}
        catch (Exception e) { if(preferenceVersion==PreferenceRevision){Error?.Invoke($"媒体会话读取失败：{e.Message}"); Detach();Publish(null);SessionsUpdated?.Invoke();} }
    }
    bool Current(GlobalSystemMediaTransportControlsSession session,long expectedGeneration,long preferenceVersion)
    {
        if(Stopping || !ReferenceEquals(session,selected) || generation!=expectedGeneration || PreferenceRevision!=preferenceVersion || Interlocked.Read(ref selectedPreferenceRevision)!=preferenceVersion)return false;
        var sessions=manager?.GetSessions();
        return sessions is not null && sessions.Any(candidate=>candidate.Equals(session))
            && PlaybackSessions.Choose(sessions.Select(candidate=>candidate.SourceAppUserModelId),PreferredId,manager?.GetCurrentSession()?.SourceAppUserModelId,session.SourceAppUserModelId)==session.SourceAppUserModelId
            && PreferenceRevision==preferenceVersion;
    }
    public async Task<bool> ControlAsync(string action, double? ms = null,PlaybackSnapshot? expected=null)
    {
        expected??=Latest;var s = selected; var gen=generation;var version=PreferenceRevision;
        if (s is null || expected is null || Stopping)return false;
        // Do not wait behind a potentially stale media read then redirect to another app.
        try
        {
            await gate.WaitAsync(lifetime.Token);
            try
            {
                if(!Current(s,gen,version) || !PlaybackSeeking.SameRecording(expected,Latest))return false;
                var media=await s.TryGetMediaPropertiesAsync().AsTask(lifetime.Token).WaitAsync(TimeSpan.FromSeconds(6),lifetime.Token);
                var track=new Track(media.Title,media.Artist,media.AlbumTitle,null);
                if(PlaybackSessions.IsApple(s.SourceAppUserModelId))track=TrackMetadata.FromAppleSession(track);
                if(!Current(s,gen,version) || track.Fingerprint!=expected.Track.Fingerprint || !PlaybackSeeking.SameRecording(expected,Latest))return false;
                global::Windows.Foundation.IAsyncOperation<bool>? command;
                lock(preferenceGate)
                {
                    var c = s.GetPlaybackInfo().Controls;
                    if(!Current(s,gen,version))return false;
                    // Issuing the native command and changing the user preference are
                    // ordered under one gate. Await the issued command outside that gate.
                    command=action switch {
                        "play" when c.IsPlayEnabled => s.TryPlayAsync(),
                        "pause" when c.IsPauseEnabled => s.TryPauseAsync(),
                        "next" when c.IsNextEnabled => s.TrySkipNextAsync(),
                        "previous" when c.IsPreviousEnabled => s.TrySkipPreviousAsync(),
                        "seek" when c.IsPlaybackPositionEnabled && PlaybackSeeking.Target(expected,ms??double.NaN) is {} target => s.TryChangePlaybackPositionAsync(s.GetTimelineProperties().StartTime.Ticks + TimeSpan.FromMilliseconds(target).Ticks),
                        _ => null
                    };
                }
                return command is not null && await command.AsTask(lifetime.Token).WaitAsync(TimeSpan.FromSeconds(8),lifetime.Token);
            }
            finally{gate.Release();}
        }
        catch (OperationCanceledException) when(Stopping){return false;}
        catch (Exception e) { Error?.Invoke(e.Message); return false; }
    }
    public async Task<bool> SeekAsync(PlaybackSnapshot expected,double milliseconds,CancellationToken token)
    {
        var session=selected;var gen=generation;var version=PreferenceRevision;
        if(session is null || Stopping || PlaybackSeeking.Target(expected,milliseconds) is not { } target || !PlaybackSeeking.SameRecording(expected,Latest))return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await gate.WaitAsync(linked.Token);
        try
        {
            if(!Current(session,gen,version) || !PlaybackSeeking.SameRecording(expected,Latest))return false;
            var media=await session.TryGetMediaPropertiesAsync().AsTask(linked.Token).WaitAsync(TimeSpan.FromSeconds(6),linked.Token);
            var timeline=session.GetTimelineProperties();
            var track=new Track(media.Title,media.Artist,media.AlbumTitle,(timeline.EndTime-timeline.StartTime).TotalMilliseconds);
            if(PlaybackSessions.IsApple(session.SourceAppUserModelId))track=TrackMetadata.FromAppleSession(track);
            linked.Token.ThrowIfCancellationRequested();
            if(!Current(session,gen,version) || track.Fingerprint!=expected.Track.Fingerprint || !PlaybackSeeking.SameRecording(expected,Latest) || !session.GetPlaybackInfo().Controls.IsPlaybackPositionEnabled || track.DurationMs is not >0)return false;
            target=Math.Clamp(target,0,track.DurationMs.Value);
            global::Windows.Foundation.IAsyncOperation<bool> command;
            lock(preferenceGate)
            {
                linked.Token.ThrowIfCancellationRequested();
                if(!Current(session,gen,version))return false;
                command=session.TryChangePlaybackPositionAsync(timeline.StartTime.Ticks+TimeSpan.FromMilliseconds(target).Ticks);
            }
            return await command.AsTask(linked.Token);
        }
        finally{gate.Release();}
    }
    public async Task<byte[]?> GetArtworkAsync()
    {
        var s = selected; var before=Latest; var gen=generation;var version=PreferenceRevision;
        if(s is null || before is null || Stopping)return null;
        var m = await s.TryGetMediaPropertiesAsync(); if (m.Thumbnail is null) return null;
        var track=new Track(m.Title,m.Artist,m.AlbumTitle,null);
        if(PlaybackSessions.IsApple(s.SourceAppUserModelId))track=TrackMetadata.FromAppleSession(track);
        if(track.Fingerprint!=before.Track.Fingerprint || !Current(s,gen,version))return null;
        using var stream = await m.Thumbnail.OpenReadAsync();
        if (stream.Size > 8 * 1024 * 1024) return null;
        using var reader = new global::Windows.Storage.Streams.DataReader(stream);
        await reader.LoadAsync((uint)stream.Size); var data = new byte[(int)stream.Size]; reader.ReadBytes(data);
        return Current(s,gen,version) && PlaybackSeeking.SameRecording(before,Latest)?data:null;
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); if (manager is not null){manager.SessionsChanged -= OnSessions;manager.CurrentSessionChanged-=OnCurrent;}
        if (poll is not null) { try { await poll; } catch(OperationCanceledException) when(Stopping) { } }
        await gate.WaitAsync(); try { Detach(); } finally { gate.Release(); }
        lifetime.Dispose();
    }
}
