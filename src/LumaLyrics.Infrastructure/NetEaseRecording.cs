using System.Text.RegularExpressions;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

internal static partial class NetEaseRecording
{
    internal const string NoLyricEvidence = "nolyric:true";

    const string CreditText = @"(?:作词|作詞|作曲|编曲|編曲|制作人|製作人|词|詞|曲|演唱|原唱|监制|監製|混音|录音|錄音|母带|母帶)\s*[:：].*$";

    [GeneratedRegex(@"\s*-\s*(?:EP|Single)\s*$",RegexOptions.IgnoreCase)]private static partial Regex AlbumType();
    [GeneratedRegex(@"\[(?:\d+:\d+(?:[.:]\d+)?|(?:ar|ti|al|by|offset|length):[^\]]*)\]",RegexOptions.IgnoreCase)]private static partial Regex Tags();

    [GeneratedRegex(@"^\s*(?:\[(?:ar|ti|al|by|re|ve|length|au|offset):[^\]]*\]\s*)+$", RegexOptions.IgnoreCase)]
    private static partial Regex MetadataLine();

    [GeneratedRegex(@"^\s*(?:\[\d{1,4}:\d{2}(?:[.:]\d{1,3})?(?:-\d+)?\]\s*)*" + CreditText)]
    private static partial Regex CreditLine();

    [GeneratedRegex(@"^\s*\[\d{1,4}:\d{2}(?:[.:]\d{1,3})?-\d+\]\s*" + CreditText)]
    private static partial Regex NegativeSuffixCreditLine();

    internal static bool AdditionalCreditsMatch(Track local,Track catalog)
    {
        if(local.Album.Length==0 || catalog.Album.Length==0 || local.DurationMs is not >0 || catalog.DurationMs is not >0 || Math.Abs(local.DurationMs.Value-catalog.DurationMs.Value)>1000)return false;
        if(!MatchRules.AlbumMatches(AlbumType().Replace(local.Album,""),AlbumType().Replace(catalog.Album,"")))return false;
        if(!MatchRules.ArtistCreditsCover(local.Artist,catalog.Artist,3))return false;
        // The title, edition markers and real duration must still pass the core gate.
        return MatchRules.Score(local,new(0,catalog with{Artist=local.Artist},null,null,false)).Eligible;
    }
    internal static bool IsConfirmedInstrumentalEvidence(string? evidence)
        => evidence == NoLyricEvidence || (!string.IsNullOrWhiteSpace(evidence) && IsExplicitInstrumental(evidence));

    internal static bool IsExplicitInstrumental(string raw)
    {
        var content = raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !MetadataLine().IsMatch(line) && !CreditLine().IsMatch(line))
            .Select(line => Tags().Replace(line, ""));
        string text = MatchRules.Normalize(string.Concat(content));
        return text is "纯音乐" or "纯音乐请欣赏" or "纯音乐无歌词"
            or "此歌曲为没有填词的纯音乐请您欣赏" or "此歌曲为没有填词的纯音乐请欣赏"
            or "instrumental" or "instrumentalonly" or "puremusic";
    }

    internal static bool HasOnlyCredits(string raw) =>
        raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .All(line => MetadataLine().IsMatch(line) || CreditLine().IsMatch(line));

    internal static bool IsCreditsOnlyPlaceholder(string raw)
    {
        var lines = raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length > 0 && lines.All(NegativeSuffixCreditLine().IsMatch);
    }
}
