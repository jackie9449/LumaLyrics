using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseAlbumTrackTiming(int Disc, int Number, double AppleMs, double NetEaseMs);

public sealed partial record NetEaseTranslatedTitleEvidence(int TrackIndex, NetEaseAlbumTrackTiming[] Positions)
{
    const double ToleranceMs = 150;

    [GeneratedRegex(@"\b(?:cover|ver(?:sion)?|edit|remaster(?:ed)?|mix|live|rework|arrange(?:d|ment)?|unplugged|demo|acoustic|off[\s-]*vocal|karaoke|instrumental)\b|翻唱|現場|现场|伴奏|重录|重錄|カバー|ライブ|ライヴ|リミックス",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLabel();

    internal static bool CanCompare(Track apple, Track source)
    {
        if (!CatalogRecordingMatch.SameName(apple.Album, source.Album)
            || !MatchRules.SameRecordingVersion(apple, source)
            || VersionLabel().IsMatch(apple.Title) || VersionLabel().IsMatch(source.Title))
            return false;

        bool appleNative = HasNativeTitle(apple.Title), sourceNative = HasNativeTitle(source.Title);
        return appleNative != sourceNative && (appleNative ? source.Title : apple.Title).Any(MatchRules.IsLatinLetter);
    }

    static bool HasNativeTitle(string value) => AppleReleaseCatalog.HasHan(value) || AppleReleaseCatalog.HasJapaneseKana(value);

    internal static bool HasMatchingTimings(NetEaseAlbumTrackTiming[] positions)
    {
        if (positions is not { Length: >= 5 and <= 200 }) return false;
        int close = 0, disc = 1, number = 1;
        foreach (var entry in positions)
        {
            if (entry is null || !double.IsFinite(entry.AppleMs) || !double.IsFinite(entry.NetEaseMs)
                || entry.AppleMs <= 0 || entry.NetEaseMs <= 0) return false;
            if (entry.Disc == disc + 1 && number > 1)
            {
                disc++;
                number = 1;
            }
            if (entry.Disc != disc || entry.Number != number) return false;
            if (Math.Abs(entry.AppleMs - entry.NetEaseMs) <= ToleranceMs) close++;
            number++;
        }
        return close >= 5 && positions.Length - close <= 1;
    }

    internal bool Confirms(Track apple, Track source, int trackCount)
    {
        if (Positions is null || Positions.Length != trackCount || TrackIndex < 0 || TrackIndex >= trackCount
            || !CanCompare(apple, source) || !HasMatchingTimings(Positions)) return false;

        var position = Positions[TrackIndex];
        if (position.AppleMs != apple.DurationMs || position.NetEaseMs != source.DurationMs
            || Math.Abs(position.AppleMs - position.NetEaseMs) > ToleranceMs) return false;
        for (int i = 0; i < Positions.Length; i++)
        {
            if (i == TrackIndex) continue;
            var other = Positions[i];
            if (Math.Abs(position.AppleMs - other.NetEaseMs) <= ToleranceMs
                || Math.Abs(position.NetEaseMs - other.AppleMs) <= ToleranceMs) return false;
        }
        return true;
    }
}
