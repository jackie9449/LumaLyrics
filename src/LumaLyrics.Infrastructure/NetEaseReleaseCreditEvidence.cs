using System.Text;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed partial record NetEaseReleaseCreditEvidence(string AppleAlbumArtist, string SourceAlbumArtist,
    DateOnly? AppleReleased, DateOnly? SourceReleased, int TrackIndex, NetEaseAlbumTrackTiming[] Positions)
{
    const RegexOptions CreditOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string FeaturedArtist = @"(?:feat\.?|featuring|ft\.?)\s+(?:[^()\[\]]|\([^()\[\]]+\))+";

    [GeneratedRegex(@"(?:\(\s*" + FeaturedArtist + @"\)|\[\s*" + FeaturedArtist + @"\])\s*\z", CreditOptions)]
    private static partial Regex FeaturedSuffix();

    [GeneratedRegex(@"\s+vs\.?\s+|\s*[×✕]\s*", CreditOptions)]
    private static partial Regex CollaborationCreditSeparator();

    internal static string WithoutFeaturing(string name)
    {
        string normalized = name.Normalize(NormalizationForm.FormKC);
        var suffix = FeaturedSuffix().Match(normalized);
        return suffix.Success && suffix.Index > 0 ? normalized[..suffix.Index].TrimEnd() : name;
    }

    internal static bool HasCompatibleAlbum(string appleAlbum, string sourceAlbum, string appleArtist, string sourceArtist,
        DateOnly? appleReleased, DateOnly? sourceReleased)
        => appleReleased is { } appleDate && sourceReleased is { } sourceDate
            && Math.Abs(appleDate.DayNumber - sourceDate.DayNumber) <= 7
            && SameNameIgnoringUnlistedGuest(appleAlbum, sourceAlbum)
            && SharesPrimaryArtist(appleArtist, sourceArtist);

    static bool SameNameIgnoringUnlistedGuest(string apple, string source)
    {
        if (CatalogRecordingMatch.SameName(apple, source)) return true;
        string appleBase = WithoutFeaturing(apple), sourceBase = WithoutFeaturing(source);
        return (appleBase == apple || sourceBase == source) && CatalogRecordingMatch.SameName(appleBase, sourceBase);
    }

    static bool SharesPrimaryArtist(string appleArtist, string sourceArtist)
    {
        if (CatalogRecordingMatch.SameName(appleArtist, sourceArtist)) return true;
        if (string.IsNullOrWhiteSpace(appleArtist)) return false;
        var credits = CollaborationCreditSeparator().Split(appleArtist, 3);
        return credits.Length == 2 && !string.IsNullOrWhiteSpace(credits[1])
            && CatalogRecordingMatch.SameName(credits[0], sourceArtist);
    }

    internal static bool HasCompatibleTitle(Track apple, Track source)
        => MatchRules.SameRecordingVersion(apple, source)
            && SameNameIgnoringUnlistedGuest(apple.Title, source.Title);

    internal bool Confirms(Track apple, Track source, int trackCount)
        => HasCompatibleAlbum(apple.Album, source.Album, AppleAlbumArtist, SourceAlbumArtist, AppleReleased, SourceReleased)
            && HasCompatibleTitle(apple, source)
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source, allowedOutliers: 0);
}
