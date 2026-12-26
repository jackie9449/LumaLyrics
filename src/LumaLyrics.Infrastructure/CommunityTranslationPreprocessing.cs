using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal sealed partial record CommunityTranslationPreprocessing(
    LyricsDocument Original, LyricsDocument Translation, string? Engine)
{
    internal bool IsPlatformMachine => Engine is not null;

    internal ChineseTranslation MarkOrigin(ChineseTranslation translation, CommunityTranslationSource source, bool partial = false) =>
        !IsPlatformMachine ? translation : translation with
        {
            PlatformMachine = true,
            Review = partial ? translation.Review
                : $"{CommunityTranslationLookup.SourceName(source)}机翻（{Engine}） · 原文及逐行对应已检查 · 语义未人工逐首校对"
        };

    // Called only after recording validation. The views keep exact raw bytes and group positions.
    internal static CommunityTranslationPreprocessing Prepare(Track track, LyricsDocument original, LyricsDocument translation)
    {
        var source = Clean(original, track, false, null, out _, out var creditTime);
        var firstLyric = source.Groups.FirstOrDefault(group => TranslationAlignment.IsLyricText(group.Text));
        var translated = Clean(translation, track, true, creditTime, out var engine, out _,
            firstLyric?.TimeMs + source.FileOffsetMs);
        return new(source, translated, engine);
    }

    internal static LyricsDocument Local(LyricsDocument document, Track track) =>
        Clean(document, track, false, null, out _, out _);

    private static LyricsDocument Clean(LyricsDocument document, Track track, bool translated, double? originalCredit,
        out string? engine, out double? creditTime, double? firstLyricTime = null)
    {
        engine = null;
        creditTime = null;
        TimedLineGroup[]? groups = null;
        int inspected = 0;
        for (int i = 0; i < document.Groups.Count; i++)
        {
            var group = document.Groups[i];
            double time = group.TimeMs + document.FileOffsetMs;
            if (time > 5000 || time > firstLyricTime) break;
            if (string.IsNullOrWhiteSpace(group.Text)) continue;
            if (++inspected > 4 || group.Lines.Length != 1) break;
            string line = group.Text.Trim();
            if (translated && engine is null && Declaration().Match(line) is { Success: true } declaration)
                engine = declaration.Groups[1].Value.Trim();
            else if (creditTime is null && IsCredit(line, track, translated && originalCredit == time))
                creditTime = time;
            else if (!TranslationAlignment.IsLyricText(line)) continue;
            else break;

            groups ??= document.Groups.ToArray();
            groups[i] = group with { Lines = [""] };
        }
        return groups is null ? document : document with { Groups = groups };
    }

    private static bool IsCredit(string line, Track track, bool paired)
    {
        string title = MatchRules.Normalize(track.Title), artist = MatchRules.Normalize(track.Artist);
        if (title.Length == 0 || artist.Length == 0 || line.Length > 512) return false;
        foreach (Match separator in Separator().Matches(line))
        {
            string left = line[..separator.Index].Trim(), right = line[(separator.Index + separator.Length)..].Trim();
            if (MatchRules.Normalize(left) == artist && IsTitle(right) ||
                MatchRules.Normalize(right) == artist && IsTitle(left)) return true;
        }
        return false;

        bool IsTitle(string value) => MatchRules.Normalize(value) == title ||
            MatchRules.Normalize(Remaster().Replace(value, "")) == title ||
            paired && value.Length is > 0 and <= 80 && TranslationAlignment.ContainsHan(value) &&
            (value[0] == '《' && value[^1] == '》' || value.All(c => c is >= '\u3400' and <= '\u9fff'));
    }

    [GeneratedRegex(@"(?:\s+[-–—－]\s+|[–—－])")]
    private static partial Regex Separator();
    [GeneratedRegex(@"\s*[\(（\[]\s*(?:(?:\d{4}\s+)?(?:digital\s+)?remaster(?:ed)?|remastered\s+\d{4})\s*[\)）\]]\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Remaster();
    [GeneratedRegex(@"\A(?:以下)?歌词翻译由\s*([\p{L}\p{N}][\p{L}\p{N} ._+-]{0,39}?)\s*提供[。！!]?\z")]
    private static partial Regex Declaration();
}
