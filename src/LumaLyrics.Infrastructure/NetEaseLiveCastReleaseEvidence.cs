using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseNamedCastRecording(int Index, Track Apple, Track Source);
public sealed record NetEaseLiveCastTrackTitles(int Index, string Apple, string Source);

public sealed partial record NetEaseLiveCastReleaseEvidence(string SourceAlbumArtist, DateOnly? AppleReleased,
    DateOnly? SourceReleased, int TrackIndex, NetEaseAlbumTrackTiming[] Positions, NetEaseNamedCastRecording NamedCast)
{
    const RegexOptions LabelOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseLiveCastTrackTitles[]? SimilarTitles { get; init; }

    [GeneratedRegex(@"\(\s*(?<cast>(?:[0-9]{4}\s+)?original\s+cast\s+[\p{L}\p{M}][\p{L}\p{M}\p{Zs}.\-]*(?:\s+[0-9]{4})?)\s*\)", LabelOptions)]
    private static partial Regex CastAnnotation();

    [GeneratedRegex(@"(?:\(\s*(?:gesamtaufnahme\s+live|(?:complete|full)\s+live\s+recording)\s*\)|\[\s*(?:gesamtaufnahme\s+live|(?:complete|full)\s+live\s+recording)\s*\])\s*\z", LabelOptions)]
    private static partial Regex FullLiveSuffix();

    [GeneratedRegex(@"(?:\(\s*live\s*\)|\[\s*live\s*\])\s*\z", LabelOptions)]
    private static partial Regex LiveLabel();

    internal static bool IsFullLiveRelease(string name) => FullLiveSuffix().IsMatch(name);

    internal static bool HasCompatibleAlbum(string apple, string source, string sourceAlbumArtist, DateOnly? appleReleased, DateOnly? sourceReleased)
    {
        if (appleReleased is not { } first || sourceReleased is not { } second
            || Math.Abs(first.DayNumber - second.DayNumber) > 7 || !IsFullLiveRelease(apple) || !LiveLabel().IsMatch(source))
            return false;
        var credit = CastAnnotation().Match(source);
        return credit.Success && !credit.NextMatch().Success && CatalogRecordingMatch.SameName(credit.Groups["cast"].Value, sourceAlbumArtist)
            && CatalogRecordingMatch.SameName(apple, source.Remove(credit.Index, credit.Length));
    }

    internal static bool SameTitle(Track apple, Track source)
        => MatchRules.SameRecordingVersion(apple, source)
            && CatalogRecordingMatch.SameName(TitleForComparison(apple.Title), TitleForComparison(source.Title));

    static string TitleForComparison(string title)
        => LiveLabel().Replace(title, "").Replace('´', '\'');

    internal static bool HasNamedCastCredit(Track apple, Track source, string sourceAlbumArtist)
        => CatalogRecordingMatch.SameName(apple.Artist, source.Artist)
            && !CatalogRecordingMatch.SameName(source.Artist, sourceAlbumArtist);

    internal bool Confirms(Track apple, Track source, int trackCount)
        => HasCompatibleAlbum(apple.Album, source.Album, SourceAlbumArtist, AppleReleased, SourceReleased)
            && SameTitle(apple, source)
            && ConfirmsTrack(apple, source, trackCount)
            && NamedCast is { Apple: { } a, Source: { } b }
            && CatalogRecordingMatch.SameName(a.Album, apple.Album) && CatalogRecordingMatch.SameName(b.Album, source.Album)
            && HasNamedCastCredit(a, b, SourceAlbumArtist) && SameTitle(a, b)
            && NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, NamedCast.Index, a, b, allowedOutliers: 0);

    bool ConfirmsTrack(Track apple, Track source, int trackCount)
    {
        if (!NetEaseAlbumTrackTiming.ConfirmsPosition(Positions, trackCount, TrackIndex, apple, source,
            allowedOutliers: 0, requireDistinctDuration: SimilarTitles is null)) return false;
        if (SimilarTitles is null) return true;

        string target = TitleForComparison(apple.Title);
        return SimilarTitles.Length > 0 && SimilarTitles.Length < trackCount
            && NetEaseAlbumTrackTiming.SimilarDurationPositions(Positions, TrackIndex).SequenceEqual(SimilarTitles.Select(row => row?.Index ?? -1))
            && SimilarTitles.All(row => !string.IsNullOrWhiteSpace(row.Apple) && !string.IsNullOrWhiteSpace(row.Source)
                && !CatalogRecordingMatch.SameName(target, TitleForComparison(row.Apple))
                && !CatalogRecordingMatch.SameName(target, TitleForComparison(row.Source)));
    }
}
