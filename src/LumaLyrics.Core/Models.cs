namespace LumaLyrics.Core;

public enum PlayState { Closed, Stopped, Paused, Playing }
public enum PositionQuality { Unavailable, Estimated, Reliable }
public sealed record Track(string Title, string Artist, string Album, double? DurationMs)
{
    private string? fingerprint;

    private Track(Track original)
    {
        Title = original.Title;
        Artist = original.Artist;
        Album = original.Album;
        DurationMs = original.DurationMs;
    }

    public string Fingerprint => fingerprint ??= string.Join("|", MatchRules.NormalizeTrackKey(Title), MatchRules.NormalizeTrackKey(Artist), MatchRules.NormalizeTrackKey(Album));

    public bool Equals(Track? other) => other is not null &&
        (Title, Artist, Album, DurationMs).Equals((other.Title, other.Artist, other.Album, other.DurationMs));

    public override int GetHashCode() => HashCode.Combine(Title, Artist, Album, DurationMs);
}
public sealed record PlaybackSnapshot(string SessionId, long Generation, long Revision, Track Track,
    PlayState Status, double? Rate, double? PositionMs, DateTimeOffset? TimelineUtc,
    DateTimeOffset CapturedUtc, long MonotonicTicks, PositionQuality Quality,
    bool CanPlay = false, bool CanPause = false, bool CanNext = false, bool CanPrevious = false, bool CanSeek = false)
{
    public bool HasSameMediaState(PlaybackSnapshot? other) => other is not null &&
        (SessionId, Generation, Revision, Track, Status, Rate, PositionMs, TimelineUtc, Quality,
            CanPlay, CanPause, CanNext, CanPrevious, CanSeek)
        .Equals((other.SessionId, other.Generation, other.Revision, other.Track, other.Status, other.Rate,
            other.PositionMs, other.TimelineUtc, other.Quality, other.CanPlay, other.CanPause, other.CanNext,
            other.CanPrevious, other.CanSeek));
}
public sealed record TimedLineGroup(double TimeMs, string[] Lines)
{
    public string Text => string.Join(Environment.NewLine, Lines);
}
public sealed record LyricsDocument(string Raw, IReadOnlyList<TimedLineGroup> Groups, double FileOffsetMs,
    IReadOnlyList<string> Warnings, bool Instrumental = false)
{
    public bool IsSynced => Groups.Count > 0;
    public int FindIndex(double positionMs, double songOffsetMs = 0, double globalOffsetMs = 0)
    {
        var target = positionMs - FileOffsetMs - songOffsetMs - globalOffsetMs;
        int lo = 0, hi = Groups.Count - 1, answer = -1;
        while (lo <= hi) { int m = (lo + hi) / 2; if (Groups[m].TimeMs <= target) { answer = m; lo = m + 1; } else hi = m - 1; }
        return answer;
    }
}
public sealed record LyricsCandidate(long Id, Track Track, string? SyncedLyrics, string? PlainLyrics, bool Instrumental, string RawJson = "")
{
    public string ProviderName {get;init;}="LRCLIB";
    public CatalogRecordingMatch? CatalogMatch {get;init;}
    // Preserve the provider-checked JSON across candidate copies without duplicating it in storage.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? VerifiedQqJson { get; init; }
    public string SourceLabel=>ProviderName switch
    {
        "Metadata"=>"录音标题标记",
        "QqMusic"=>$"QQ 音乐 #{Id}",
        "Amll"=>$"AMLL TTML #{Id}",
        _=>$"{ProviderName} #{Id}"
    };
    public string Content => !string.IsNullOrWhiteSpace(SyncedLyrics)?SyncedLyrics:PlainLyrics??"";
    public override string ToString() => $"{Track.Title} · {Track.Artist}\n{Track.Album} · {Track.DurationMs / 1000:0}s · {(Instrumental ? "纯音乐" : SyncedLyrics is not null ? "同步歌词" : "静态歌词")} · {SourceLabel}";
}
public sealed record CatalogRecordingMatch(string ProviderName,long Id,Track SourceTrack,Track PublishedTrack,Track LocalizedTrack)
{
    public static bool MatchesLocal(Track input,Track published,Track localized)
    {
        var track=TrackMetadata.FromAppleSession(input);
        return PlausibleDuration(track.DurationMs,published.DurationMs)
            && (MatchRules.ArtistCreditsCover(published.Artist,track.Artist,0) || MatchRules.ArtistCreditsCover(localized.Artist,track.Artist,0))
            && (SameName(track.Title,published.Title) || SameName(track.Title,localized.Title))
            && (MatchRules.CatalogAlbumMatches(track.Album,published.Album) || MatchRules.CatalogAlbumMatches(track.Album,localized.Album));
    }
    public bool Confirms(Track track,LyricsCandidate candidate)
        =>candidate.ProviderName==ProviderName && candidate.Id==Id && candidate.Track==SourceTrack
            && !MatchRules.HasConflictingLiveAnnotations(track,SourceTrack)
            && MatchesLocal(track,PublishedTrack,LocalizedTrack)
            && (ProviderName=="LRCLIB"?ConfirmsLocalizedSource():ProviderName=="QqMusic"
                ?ConfirmsQqSource()
                :PlausibleDuration(track.DurationMs,SourceTrack.DurationMs));

    bool ConfirmsQqSource()=>Id>0 && PlausibleDuration(PublishedTrack.DurationMs,LocalizedTrack.DurationMs)
        && SourceTrack.DurationMs is >0 && MatchRules.SameStrictRecordingVersion(PublishedTrack,LocalizedTrack)
        && (MatchesQqEdition(LocalizedTrack,SourceTrack) || MatchesQqEdition(PublishedTrack,SourceTrack));

    public static bool MatchesQqEdition(Track expected,Track source)=>
        MatchRules.SameStrictRecordingVersion(expected,source) && SameName(expected.Title,source.Title)
        && MatchRules.ArtistCreditsCover(expected.Artist,source.Artist,0)
        && MatchRules.CatalogAlbumMatches(expected.Album,source.Album)
        && PlausibleDuration(expected.DurationMs,source.DurationMs);

    bool ConfirmsLocalizedSource()
    {
        if(Id<=0 || !PlausibleDuration(PublishedTrack.DurationMs,LocalizedTrack.DurationMs) ||
            SourceTrack.DurationMs is not >0 || !MatchRules.SameRecordingVersion(PublishedTrack,LocalizedTrack))
            return false;
        return MatchesSourceEdition(LocalizedTrack) || MatchesSourceEdition(PublishedTrack);

        bool MatchesSourceEdition(Track edition)
        {
            double delta=Math.Abs(SourceTrack.DurationMs.Value-edition.DurationMs!.Value);
            return delta<=2000 && (MatchRules.AlbumMatches(edition.Album,SourceTrack.Album) || delta<=1000)
                && SameName(edition.Title,SourceTrack.Title) && SameName(edition.Artist,SourceTrack.Artist)
                && MatchRules.SameRecordingVersion(edition,SourceTrack);
        }
    }

    public static bool PlausibleDuration(double? first,double? second)
        =>first is >0 && second is >0 && Math.Abs(first.Value-second.Value)<=1000;
    public static bool SameName(string actual,string expected)
    {
        if(string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))return false;
        var name=MatchRules.Normalize(actual);
        return name.Length>0 && name==MatchRules.Normalize(expected);
    }
}
public sealed record ScoredCandidate(LyricsCandidate Candidate, double Score, bool Eligible, string Reason)
{
    public bool UsesJapaneseReading {get;init;}
}
public interface IPlaybackSource : IAsyncDisposable
{
    event Action<PlaybackSnapshot?>? Changed;
    Task StartAsync(CancellationToken token = default);
}
public interface ILyricsParser { LyricsDocument Parse(string raw, bool forcePlain = false); }
public interface ILyricsProvider { Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token); }
public sealed record LyricsBinding(string Id, string TrackId, string Raw, string Source, bool Manual, double OffsetMs, bool Instrumental, bool Plain = false,string? ProviderJson=null)
{
    public const string StaticFallbackSourceSuffix=" · [static-fallback]";
    public bool StaticFallback=>Plain && !Manual && !Instrumental && Source.EndsWith(StaticFallbackSourceSuffix,StringComparison.Ordinal);
    public string DisplaySource=>StaticFallback?Source[..^StaticFallbackSourceSuffix.Length]:Source;
}
public interface ILyricsRepository
{
    LyricsBinding? Find(Track track);
    LyricsBinding Save(Track track, string raw, string source, bool manual, bool instrumental = false, bool plain = false, string? providerJson = null);
    void SetOffset(string bindingId, double offsetMs);
    void RestoreAutomatic(Track track);
    void ClearNetworkCache();
}
