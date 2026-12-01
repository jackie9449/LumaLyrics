using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseSoundtrackCastEvidence(string AppleAlbumArtist, string SourceAlbumArtist,
    DateOnly? AppleReleased, DateOnly? SourceReleased, int TrackIndex, NetEaseAlbumTrackTiming[] Positions,
    NetEaseNamedCastRecording FirstCastTrack, NetEaseNamedCastRecording SecondCastTrack)
{
    const string SoundtrackSuffix = "原声大碟";

    static bool IsVariousArtists(string artist)
        => MatchRules.Normalize(artist ?? "") is "群星" or "华语群星" or "variousartists" or "ヴァリアスアーティスト";

    static string ProductionName(string album)
    {
        string name = MatchRules.Normalize(album);
        return name.Length > SoundtrackSuffix.Length && name.EndsWith(SoundtrackSuffix, StringComparison.Ordinal)
            ? name[..^SoundtrackSuffix.Length] : "";
    }

    internal static bool HasCompatibleAlbum(string apple, string source, string appleArtist, string sourceArtist,
        DateOnly? appleReleased, DateOnly? sourceReleased)
        => appleReleased is { } released && sourceReleased is { } issued && Math.Abs(released.DayNumber - issued.DayNumber) <= 7
            && IsVariousArtists(appleArtist) && IsVariousArtists(sourceArtist) && ProductionName(apple).Length > 0
            && MatchRules.CatalogAlbumMatches(apple, source);

    internal static bool SameTrack(Track apple, Track source)
        => MatchRules.SameRecordingVersion(apple, source) && CatalogRecordingMatch.SameName(apple.Title, source.Title);

    static string[] CastNames(string credits, string production)
        => MatchRules.SplitArtistCredits(credits).Select(MatchRules.Normalize).Where(name => name.Length > 0)
            .Select(name => name == production + "演员团队" ? production + "团队" : name).ToArray();

    internal static bool IsNamedCastTrack(Track apple, Track source)
    {
        string production = ProductionName(apple.Album);
        var actors = CastNames(apple.Artist, production);
        return actors.Length > 0 && actors.All(actor => actor != production + "团队" && !IsVariousArtists(actor))
            && MatchRules.ArtistCreditsCover(apple.Artist, source.Artist, 0);
    }

    internal static bool DistinctCastCredits(Track first, Track second)
        => !MatchRules.ArtistCreditsCover(first.Artist, second.Artist, 0);

    internal bool Confirms(Track apple, Track source, int trackCount)
    {
        if (!HasCompatibleAlbum(apple.Album, source.Album, AppleAlbumArtist, SourceAlbumArtist, AppleReleased, SourceReleased)
            || !SameTrack(apple, source) || IsVariousArtists(apple.Artist) || IsVariousArtists(source.Artist)
            || !NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source, allowedOutliers: 0)
            || !ConfirmsCastTrack(FirstCastTrack, apple.Album, source.Album, trackCount)
            || !ConfirmsCastTrack(SecondCastTrack, apple.Album, source.Album, trackCount)
            || FirstCastTrack.Index == SecondCastTrack.Index || !DistinctCastCredits(FirstCastTrack.Apple, SecondCastTrack.Apple)) return false;

        string production = ProductionName(apple.Album);
        var artists = CastNames(apple.Artist, production);
        return artists.Length > 0 && !artists.Any(IsVariousArtists)
            && artists.ToHashSet(StringComparer.Ordinal).SetEquals(CastNames(source.Artist, production));
    }

    bool ConfirmsCastTrack(NetEaseNamedCastRecording? cast, string appleAlbum, string sourceAlbum, int trackCount)
        => cast is { Apple: { } apple, Source: { } source }
            && MatchRules.CatalogAlbumMatches(appleAlbum, apple.Album) && MatchRules.CatalogAlbumMatches(sourceAlbum, source.Album)
            && SameTrack(apple, source) && IsNamedCastTrack(apple, source)
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, cast.Index, apple, source, allowedOutliers: 0);
}
