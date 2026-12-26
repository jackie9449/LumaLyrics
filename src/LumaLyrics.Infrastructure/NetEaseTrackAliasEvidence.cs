using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseTrackAliasEvidence(
    long PublishedAlbumId, long PublishedSongId, long LocalizedAlbumId, long LocalizedSongId,
    int Disc, int Number, int AppleTrackCount, int SourceTrackCount,
    DateOnly? AppleReleased = null, DateOnly? SourceReleased = null)
{
    internal static bool Allows(Track alias, Track source, DateOnly? appleReleased = null, DateOnly? sourceReleased = null)
        => MatchRules.SameStrictRecordingVersion(alias, source)
            && CatalogRecordingMatch.SameName(alias.Title, source.Title)
            && MatchRules.ArtistCreditsCover(alias.Artist, source.Artist, 0)
            && MatchRules.CatalogAlbumMatches(alias.Album, source.Album)
            && alias.DurationMs is > 0 && source.DurationMs is > 0
            && Math.Abs(alias.DurationMs.Value - source.DurationMs.Value) <= 500
            && (appleReleased is not { } a || sourceReleased is not { } b || Math.Abs(a.DayNumber - b.DayNumber) <= 30);

    internal bool Confirms(NetEaseReleaseEvidence evidence)
        => PublishedAlbumId > 0 && PublishedSongId > 0 && Disc > 0 && Number > 0
            && AppleTrackCount > 0 && SourceTrackCount > 0
            && PublishedAlbumId == LocalizedAlbumId && PublishedSongId == LocalizedSongId
            && PublishedAlbumId == evidence.AppleReleaseId && PublishedSongId == evidence.AppleSongId
            && evidence.SourceAlbumId > 0 && evidence.SourceSongId > 0 && evidence.TrackCount == SourceTrackCount
            && MatchRules.SameStrictRecordingVersion(evidence.Published, evidence.Japanese)
            && CatalogRecordingMatch.PlausibleDuration(evidence.Published.DurationMs, evidence.Japanese.DurationMs)
            && Allows(evidence.Japanese, evidence.Source, AppleReleased, SourceReleased);
}
