using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public enum TranslationPreviewRowKind { Translated, Missing, Context }

public sealed record TranslationPreviewRow(
    int GroupIndex,
    double StartMs,
    string OriginalText,
    string? TranslatedText,
    TranslationPreviewRowKind Kind);

public sealed record TranslationPreviewSummary(
    IReadOnlyList<TranslationPreviewRow> Rows,
    int TotalTranslatableLines,
    int TranslatedLines,
    int MissingLines,
    double Coverage,
    IReadOnlyList<int> MissingGroupIndices);

public static class TranslationPreviewBuilder
{
    public static TranslationPreviewSummary Build(LyricsDocument document, ChineseTranslation translation)
    {
        var byIndex = new Dictionary<int, string>();
        foreach (var line in translation.Lines)
        {
            if (line.GroupIndex < 0 || line.GroupIndex >= document.Groups.Count) continue;
            if (!string.IsNullOrWhiteSpace(line.Text))
                byIndex[line.GroupIndex] = line.Text;
        }

        var rows = new List<TranslationPreviewRow>(document.Groups.Count);
        var missingGroups = new List<int>();
        int totalTranslatable = 0;
        int translatedCount = 0;

        for (int i = 0; i < document.Groups.Count; i++)
        {
            var group = document.Groups[i];
            var text = group.Text;
            var hasTranslation = byIndex.TryGetValue(i, out var translated);
            var needsTranslation = TranslationAlignment.NeedsChineseTranslation(document, text);

            if (hasTranslation)
            {
                if (needsTranslation)
                {
                    totalTranslatable++;
                    translatedCount++;
                }
                rows.Add(new(i, group.TimeMs, text, translated, TranslationPreviewRowKind.Translated));
            }
            else if (needsTranslation)
            {
                totalTranslatable++;
                missingGroups.Add(i);
                rows.Add(new(i, group.TimeMs, text, null, TranslationPreviewRowKind.Missing));
            }
            else if (!string.IsNullOrWhiteSpace(text))
            {
                rows.Add(new(i, group.TimeMs, text, null, TranslationPreviewRowKind.Context));
            }
        }

        var coverage = totalTranslatable > 0 ? (double)translatedCount / totalTranslatable : 1.0;
        return new(rows, totalTranslatable, translatedCount, missingGroups.Count, coverage, missingGroups);
    }

    public static string FormatTimestamp(double ms)
    {
        if (!double.IsFinite(ms) || ms < 0) ms = 0;
        var span = TimeSpan.FromMilliseconds(ms);
        return $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
    }
}
