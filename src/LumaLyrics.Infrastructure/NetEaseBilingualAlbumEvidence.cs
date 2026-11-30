using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseBilingualAlbumEvidence(string AppleAlbum, string AppleAlbumArtist, string SourceAlbumArtist,
    DateOnly? AppleReleased, DateOnly? SourceReleased, int TrackIndex, NetEaseAlbumTrackTiming[] Positions)
{
    internal static bool HasCompatibleAlbum(string apple, string source, string appleArtist, string sourceArtist,
        DateOnly? appleReleased, DateOnly? sourceReleased)
        => appleReleased is { } first && sourceReleased is { } second && Math.Abs(first.DayNumber - second.DayNumber) <= 7
            && CatalogRecordingMatch.SameName(appleArtist, sourceArtist)
            && AppleReleaseCatalog.BilingualReleaseName(apple) is { } names && MatchRules.CatalogAlbumMatches(names.Native, source);

    internal static bool SameTrack(Track apple, Track source)
        => MatchRules.SameRecordingVersion(apple, source) && CatalogRecordingMatch.SameName(apple.Title, source.Title);

    internal bool Confirms(Track published, Track apple, Track source, int trackCount)
        => AppleReleaseCatalog.BilingualReleaseName(AppleAlbum) is { } names
            && HasCompatibleAlbum(AppleAlbum, source.Album, AppleAlbumArtist, SourceAlbumArtist, AppleReleased, SourceReleased)
            && (MatchRules.CatalogAlbumMatches(AppleAlbum, apple.Album) || MatchRules.CatalogAlbumMatches(names.Native, apple.Album))
            && (MatchRules.CatalogAlbumMatches(AppleAlbum, published.Album) || MatchRules.CatalogAlbumMatches(names.Native, published.Album)
                || MatchRules.CatalogAlbumMatches(names.Latin, published.Album))
            && SameTrack(apple, source)
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source, allowedOutliers: 0);
}
