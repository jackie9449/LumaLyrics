using System.Globalization;
using System.Text.RegularExpressions;
namespace LumaLyrics.Core;

public sealed partial class LrcParser : ILyricsParser
{
    [GeneratedRegex(@"\[(\d{1,4}):(\d{2})(?:\.(?<fraction>\d{1,3})|:(?<fraction>\d{3}))?\]")] private static partial Regex Stamp();
    [GeneratedRegex(@"(?m)^[ \t]*\[\d{1,4}:[0-5]\d:[6-9]\d\]")] private static partial Regex CentisecondEvidence();
    [GeneratedRegex(@"^([ \t]*\[\d{1,4}:[0-5]\d):(\d{2}\])")] private static partial Regex CentisecondTag();
    [GeneratedRegex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase)] private static partial Regex Offset();
    [GeneratedRegex(@"^\[(ar|ti|al|by|re|ve|length|au):.*\]$", RegexOptions.IgnoreCase)] private static partial Regex Metadata();
    [GeneratedRegex(@"^\[\d{1,4}:\d{2}(?:[.:]\d{1,3})?-\d+\]\s*(?:作词|作詞|作曲|编曲|編曲|制作人|製作人|词|詞|曲|演唱|原唱|监制|監製|混音|录音|錄音|母带|母帶)\s*[:：].*$")]
    private static partial Regex NetEaseCreditHeader();

    public LyricsDocument Parse(string raw, bool forcePlain = false)
    {
        if (raw.Length > 2 * 1024 * 1024) throw new InvalidDataException("歌词超过 2 MB。");
        if (forcePlain) return new(raw, [], 0, []);
        var lines = new List<(double Time, string Text, int Order)>(); var warnings = new List<string>();
        double offset = 0; int number = 0;
        var input = raw.TrimStart('\uFEFF').Replace("\r", "");
        // An isolated mm:ss:xx could be hh:mm:ss. Require several lines whose
        // final field cannot be seconds. Never rewrite the stored raw document.
        bool centiseconds = input.Contains(':') && CentisecondEvidence().Matches(input).Take(3).Count() == 3;
        foreach (var source in input.Split('\n'))
        {
            var line = centiseconds ? CentisecondTag().Replace(source, "$1.$2") : source;
            number++; var om = Offset().Match(line);
            if (om.Success) { if (double.TryParse(om.Groups[1].Value, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) <= 3600000) offset = -v; else warnings.Add($"第 {number} 行：无效 offset"); continue; }
            if (Metadata().IsMatch(line.Trim()) || string.IsNullOrWhiteSpace(line)) continue;
            var stamps = Stamp().Matches(line);
            if (stamps.Count == 0)
            {
                if (line.StartsWith('[') && !NetEaseCreditHeader().IsMatch(line.Trim()))
                    warnings.Add($"第 {number} 行：跳过无效时间标签");
                continue;
            }
            string text = Stamp().Replace(line, "").Trim();
            foreach (Match m in stamps)
            {
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double ms = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60d + sec) * 1000;
                var fraction = m.Groups["fraction"];
                if (fraction.Success) ms += int.Parse(fraction.Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                if (sec >= 60 || ms > 86400000) { warnings.Add($"第 {number} 行：秒数或时间范围无效"); continue; }
                lines.Add((ms, text, lines.Count));
            }
        }
        var groups = lines.OrderBy(x => x.Time).ThenBy(x => x.Order).GroupBy(x => x.Time).Select(g => new TimedLineGroup(g.Key, g.Select(x => x.Text).ToArray())).ToArray();
        return new(raw, groups, offset, warnings);
    }
}
