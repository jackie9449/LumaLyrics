using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumaLyrics.Core;

public static partial class ExplicitInstrumentalMetadata
{
    const string Marker = @"(?<marker>(?:" + MatchRules.BackingTrackLabel + @")(?:\s+(?:version|ver\.?|only|mix))*)";

    [GeneratedRegex(@"(?:\(\s*" + Marker + @"\s*\)|（\s*" + Marker + @"\s*）|\[\s*" + Marker + @"\s*\]|【\s*"
        + Marker + @"\s*】|\s+(?:[-–—]\s*)?" + Marker + @"\s*\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionMarker();

    public static string? TryExtractExplicitMarker(string title)
    {
        foreach (Match match in VersionMarker().Matches(title))
        {
            if (title[..match.Index].Any(char.IsLetterOrDigit) || title[(match.Index + match.Length)..].Any(char.IsLetterOrDigit))
                return match.Groups["marker"].Value;
        }
        return null;
    }

    public static AutomaticLyricsChoice? TryConfirm(Track input, IReadOnlyList<LyricsCandidate> candidates)
    {
        var track = TrackMetadata.FromAppleSession(input);
        if (AutomaticLyricsMatcher.Select(track, candidates) is not null
            || TryExtractExplicitMarker(track.Title) is not { } marker
            || candidates.Any(source => !source.Instrumental && !string.IsNullOrWhiteSpace(source.Content)
                && MatchRules.Score(track, source).Eligible))
            return null;

        var provenance = JsonSerializer.Serialize(new
        {
            provider = "Metadata",
            kind = "ExplicitInstrumentalTitle",
            track = new { track.Title, track.Artist, track.Album, track.DurationMs },
            marker
        });
        var candidate = new LyricsCandidate(0, track, null, null, Instrumental: true, provenance) { ProviderName = "Metadata" };
        return new(candidate, new(true, false, 1, "录音标题明确标记为纯音乐或伴奏"), 1.0);
    }
}
