using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseFeaturedReleaseEvidence(string AlbumArtist, DateOnly? AppleReleased, DateOnly? SourceReleased,
    int TrackIndex, NetEaseAlbumTrackTiming[] Positions)
{
    internal static bool SameBaseTitle(Track apple, Track source)
        => MatchRules.SameRecordingVersion(apple, source)
            && CatalogRecordingMatch.SameName(NetEaseReleaseCreditEvidence.WithoutFeaturing(apple.Title),
                NetEaseReleaseCreditEvidence.WithoutFeaturing(source.Title));

    internal bool Confirms(Track apple, Track source, int trackCount)
    {
        if (AppleReleased is not { } released || SourceReleased is not { } issued
            || Math.Abs(released.DayNumber - issued.DayNumber) > 7
            || !CatalogRecordingMatch.SameName(AlbumArtist, apple.Artist)
            || !MatchRules.CatalogAlbumMatches(apple.Album, source.Album) || !SameBaseTitle(apple, source)) return false;

        NetEaseReleaseCreditEvidence.WithoutFeaturing(apple.Title, out string guest);
        if (guest.Length == 0 || NetEaseReleaseCreditEvidence.WithoutFeaturing(source.Title) != source.Title) return false;
        return (MatchRules.ArtistCreditsCover(guest, source.Artist, 0)
                || MatchRules.ArtistCreditsCover(apple.Artist + " & " + guest, source.Artist, 0))
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source, allowedOutliers: 0);
    }
}
