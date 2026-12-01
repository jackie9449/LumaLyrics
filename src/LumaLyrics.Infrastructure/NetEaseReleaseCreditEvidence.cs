using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed partial record NetEaseReleaseCreditEvidence(string AppleAlbumArtist, string SourceAlbumArtist,
    DateOnly? AppleReleased, DateOnly? SourceReleased, int TrackIndex, NetEaseAlbumTrackTiming[] Positions)
{
    const RegexOptions CreditOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string FeaturedArtist = @"(?:feat\.?|featuring|ft\.?)\s+(?<artist>(?:[^()\[\]]|\([^()\[\]]+\))+?)";

    [GeneratedRegex(@"(?:\(\s*" + FeaturedArtist + @"\)|\[\s*" + FeaturedArtist + @"\])\s*\z", CreditOptions)]
    private static partial Regex FeaturedSuffix();

    [GeneratedRegex(@"\(\s*with\s+(?<artist>[^()\[\]]+)\)\s*\z", CreditOptions)]
    private static partial Regex WithCreditSuffix();

    [GeneratedRegex(@"\s+vs\.?\s+|\s*[×✕]\s*", CreditOptions)]
    private static partial Regex CollaborationCreditSeparator();

    [GeneratedRegex(@"\s+配信盤\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex DigitalSuffix();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DigitalRelease { get; init; }

    internal static string WithoutFeaturing(string name)
        => WithoutFeaturing(name, out _);

    internal static string WithoutFeaturing(string name, out string artist)
    {
        string normalized = name.Normalize(NormalizationForm.FormKC);
        var suffix = FeaturedSuffix().Match(normalized);
        artist = suffix.Success && suffix.Index > 0 ? suffix.Groups["artist"].Value.Trim() : "";
        return artist.Length > 0 ? normalized[..suffix.Index].TrimEnd() : name;
    }

    internal static bool HasCompatibleAlbum(string appleAlbum, string sourceAlbum, string appleArtist, string sourceArtist,
        DateOnly? appleReleased, DateOnly? sourceReleased)
        => appleReleased is { } appleDate && sourceReleased is { } sourceDate
            && Math.Abs(appleDate.DayNumber - sourceDate.DayNumber) <= 7
            && (SameNameIgnoringUnlistedGuest(appleAlbum, sourceAlbum)
                || MatchesAlbumWithoutWithCredit(appleAlbum, sourceAlbum, out _))
            && SharesPrimaryArtist(appleArtist, sourceArtist);

    internal static bool HasCompatibleDigitalAlbum(string appleAlbum, string sourceAlbum, string appleArtist, string sourceArtist,
        DateOnly? appleReleased, DateOnly? sourceReleased)
        => appleReleased is { } released && sourceReleased is { } issued && Math.Abs(released.DayNumber - issued.DayNumber) <= 1
            && CatalogRecordingMatch.SameName(appleArtist, sourceArtist) && DigitalSuffix().Match(sourceAlbum) is { Success: true } suffix
            && CatalogRecordingMatch.SameName(appleAlbum, sourceAlbum[..suffix.Index]);

    internal static string WithoutWithCredit(string name, out string artist)
    {
        string normalized = name.Normalize(NormalizationForm.FormKC);
        var suffix = WithCreditSuffix().Match(normalized);
        artist = suffix.Success && suffix.Index > 0 ? suffix.Groups["artist"].Value.Trim() : "";
        return artist.Length > 0 ? normalized[..suffix.Index].TrimEnd() : name;
    }

    static bool MatchesAlbumWithoutWithCredit(string appleAlbum, string sourceAlbum, out string guest)
    {
        string name = AppleReleaseCatalog.AlbumSearchName(appleAlbum);
        string withoutCredit = WithoutWithCredit(name, out guest);
        return guest.Length > 0 && MatchRules.CatalogAlbumMatches(withoutCredit + appleAlbum[name.Length..], sourceAlbum);
    }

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
    {
        if (!MatchRules.SameRecordingVersion(apple, source)
            || (MatchesAlbumWithoutWithCredit(apple.Album, source.Album, out string albumGuest)
                && !CatalogRecordingMatch.SameName(albumGuest, source.Artist))) return false;

        if (SameNameIgnoringUnlistedGuest(apple.Title, source.Title)) return true;
        string title = WithoutWithCredit(apple.Title, out string guest);
        return guest.Length > 0 && CatalogRecordingMatch.SameName(guest, source.Artist)
            && CatalogRecordingMatch.SameName(title, source.Title);
    }

    internal bool Confirms(Track apple, Track source, int trackCount)
        => (DigitalRelease
            ? HasCompatibleDigitalAlbum(apple.Album, source.Album, AppleAlbumArtist, SourceAlbumArtist, AppleReleased, SourceReleased)
                && NetEaseBilingualAlbumEvidence.SameTrack(apple, source)
            : HasCompatibleAlbum(apple.Album, source.Album, AppleAlbumArtist, SourceAlbumArtist, AppleReleased, SourceReleased)
                && HasCompatibleTitle(apple, source))
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source, allowedOutliers: 0);
}
