using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class TranslationPreviewBuilderTests
{
    static readonly LrcParser Parser = new();

    [Fact]
    public void BuildsAllRowsWithoutThreeLineTruncationAndReportsCoverage()
    {
        const string raw = """
            [00:01]First line of song
            [00:05]Second line of song
            [00:10]Third line of song
            [00:15]Fourth line of song
            [00:20]Fifth line of song
            """;
        var doc = Parser.Parse(raw);
        var translation = new ChineseTranslation(
            TranslationAlignment.Hash(raw),
            [
                new(0, "第一行歌词"),
                new(2, "第三行歌词"),
                new(4, "第五行歌词")
            ],
            "fixture",
            "https://example.org/preview",
            "ok",
            DateTimeOffset.UtcNow);

        var summary = TranslationPreviewBuilder.Build(doc, translation);

        Assert.Equal(5, summary.Rows.Count);
        Assert.Equal(5, summary.TotalTranslatableLines);
        Assert.Equal(3, summary.TranslatedLines);
        Assert.Equal(2, summary.MissingLines);
        Assert.Equal(0.6, summary.Coverage, 6);
        Assert.Equal([1, 3], summary.MissingGroupIndices);
        Assert.Equal(TranslationPreviewRowKind.Translated, summary.Rows[0].Kind);
        Assert.Equal(TranslationPreviewRowKind.Missing, summary.Rows[1].Kind);
        Assert.Equal(TranslationPreviewRowKind.Translated, summary.Rows[2].Kind);
        Assert.Equal(TranslationPreviewRowKind.Missing, summary.Rows[3].Kind);
        Assert.Equal(TranslationPreviewRowKind.Translated, summary.Rows[4].Kind);
        Assert.Equal("第五行歌词", summary.Rows[4].TranslatedText);
    }

    [Fact]
    public void ChineseAndBlankOrCreditLinesDoNotCountAsMissing()
    {
        const string raw = """
            [00:01]作词：测试
            [00:05]
            [00:10]Hello world tonight
            [00:15]这一句已经是中文
            """;
        var doc = Parser.Parse(raw);
        var translation = new ChineseTranslation(
            TranslationAlignment.Hash(raw),
            [new(2, "今晚你好世界")],
            "fixture",
            "https://example.org/preview",
            "ok",
            DateTimeOffset.UtcNow);

        var summary = TranslationPreviewBuilder.Build(doc, translation);

        Assert.Equal(1, summary.TotalTranslatableLines);
        Assert.Equal(1, summary.TranslatedLines);
        Assert.Equal(0, summary.MissingLines);
        Assert.Equal(1.0, summary.Coverage, 6);
        Assert.Empty(summary.MissingGroupIndices);
        Assert.Equal(TranslationPreviewRowKind.Context, summary.Rows[0].Kind);
        Assert.Equal(TranslationPreviewRowKind.Translated, summary.Rows[1].Kind);
        Assert.Equal(TranslationPreviewRowKind.Context, summary.Rows[2].Kind);
    }

    [Fact]
    public void FormatsTimestampsDeterministically()
    {
        Assert.Equal("00:00", TranslationPreviewBuilder.FormatTimestamp(-100));
        Assert.Equal("00:00", TranslationPreviewBuilder.FormatTimestamp(double.NaN));
        Assert.Equal("01:05", TranslationPreviewBuilder.FormatTimestamp(65_400));
        Assert.Equal("12:34", TranslationPreviewBuilder.FormatTimestamp(754_000));
    }
}
