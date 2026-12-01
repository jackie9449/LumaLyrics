using LumaLyrics.Core;
namespace LumaLyrics.Core.Tests;

[CollectionDefinition("Application localization",DisableParallelization=true)]
public sealed class ApplicationLocalizationCollection;

[Collection("Application localization")]
public sealed class UiTextTests : IDisposable
{
    readonly string previous=UiText.Language;
    [Fact]
    public void NestedCanonicalErrorsLocalizeWithoutChangingAFilePath()
    {
        UiText.SetLanguage("en");
        Assert.Equal("Library scan failed: A personal file is missing or failed verification: D:\\音乐\\设置.lrc",UiText.Status("资料库扫描失败：个人文件缺失或校验不一致：D:\\音乐\\设置.lrc"));
    }
    public void Dispose()=>UiText.SetLanguage(previous);

    [Fact]
    public void UnknownLanguageUsesExistingSimplifiedChineseDefault()
    {
        UiText.SetLanguage("unknown");
        Assert.Equal("zh-Hans",UiText.Language);
        Assert.Equal("接下来还没有歌曲",UiText.T("接下来还没有歌曲"));
        Assert.Equal("zh-Hans",UiText.Normalize(null));
    }

    [Theory]
    [InlineData("en","No songs queued next")]
    [InlineData("ja","次に再生する曲はありません")]
    public void FixedMessagesUseTheSelectedCatalog(string language,string expected)
    {
        UiText.SetLanguage(language);
        Assert.Equal(expected,UiText.T("接下来还没有歌曲"));
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    [InlineData("ja")]
    public void DialogCardHeadingsResolveInEveryLanguage(string language)
    {
        UiText.SetLanguage(language);
        foreach (string heading in new[] { "运行状态与媒体连接", "日志与排障", "绑定目标与搜索", "候选歌词与预览", "文件与编码", "歌词内容与解析预览" })
        {
            string localized = UiText.T(heading);
            Assert.False(string.IsNullOrWhiteSpace(localized));
            if (language == "zh-Hans") Assert.Equal(heading, localized);
        }
        Assert.Empty(UiText.MissingKeys);
    }

    [Theory]
    [InlineData("zh-Hans","打开日志目录","最近错误与告警","暂无错误或告警")]
    [InlineData("zh-Hant","開啟日誌目錄","最近的錯誤與警告","目前沒有錯誤或警告")]
    [InlineData("en","Open log folder","Recent errors and warnings","No errors or warnings")]
    [InlineData("ja","ログフォルダーを開く","最近のエラーと警告","エラーや警告はありません")]
    public void DiagnosticsLogControlsUseTheSelectedLanguage(string language,string folder,string heading,string empty)
    {
        UiText.SetLanguage(language);
        Assert.Equal(folder,UiText.T("打开日志目录"));
        Assert.Equal(heading,UiText.T("最近错误与告警"));
        Assert.Equal(empty,UiText.T("暂无错误或告警"));
    }

    [Theory]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    [InlineData("ja")]
    public void VerboseDiagnosticsAndSummaryCopyHaveLocalizedControlsAndFeedback(string language)
    {
        UiText.SetLanguage(language);
        foreach (string caption in new[]
        {
            "记录详细调试日志（排查问题时开启）", "详细日志已开启 · {0}", "详细日志已关闭 · {0}",
            "复制诊断摘要", "已复制脱敏诊断摘要", "剪贴板暂不可用，请重试。"
        })
            Assert.NotEqual(caption, UiText.T(caption));
    }

    [Theory]
    [InlineData("en")][InlineData("ja")]
    public void FormattedMessagesPreserveTheirLiteralArguments(string language)
    {
        UiText.SetLanguage(language);
        const string metadata="纯音乐 · 原創歌名 🌙 {0} C:\\个人歌词\\a.lrc";
        string result=UiText.F($"准备中止：{metadata}");
        Assert.Contains(metadata,result,StringComparison.Ordinal);
        Assert.DoesNotContain("准备中止：",result,StringComparison.Ordinal);
        Assert.Equal("",UiText.T(""));
    }

    [Fact]
    public void NumericFormatsRetainTheirPlaceholderAndRequestedFormat()
    {
        UiText.SetLanguage("en");int count=12345;
        Assert.Equal("Read 12,345 songs; Apple Music has not provided the remaining details yet.",UiText.F($"已读取 {count:N0} 首；Apple Music 暂未完整提供其余信息。"));
    }

    [Fact]
    public void CanonicalProgressLocalizesEveryLineWithoutChangingArguments()
    {
        UiText.SetLanguage("en");
        const string original="资料库 10 首 · 动态歌词 4 · 纯音乐 1 · 手动保留 2\n待处理 3 · 待补齐 2 · 网络待重试 1\n已暂停，下次从本地记录继续";
        Assert.Equal("Library: 10 songs · Timed lyrics: 4 · Instrumentals: 1 · Manual: 2\nPending: 3 · Missing: 2 · Network retries: 1\nPaused. The next run will resume from local records.",UiText.Status(original));
        const string argument="纯音乐 · 用户原始文字 🌙";
        Assert.Equal("Preparation stopped: "+argument,UiText.Status("准备中止："+argument));
    }

    [Fact]
    public void SearchResultsWithUnavailableSourcesLocalizeAsACompleteMessage()
    {
        UiText.SetLanguage("en");
        Assert.Equal("Found 3 candidates: timed 2 · untimed 1 · instrumental 0. Choose the recording. Some sources are unavailable: 原始来源 🌙. Try again later.",UiText.Status("找到 3 个候选：同步 2 · 静态 1 · 纯音乐 0。请选择录音版本。 部分来源暂不可用：原始来源 🌙。可稍后重试。"));
        Assert.Equal("No candidates. Try only the song title or a shorter artist name. Some sources are unavailable: 原始来源. Try again later.",UiText.Status("未找到候选，可只填歌名或简化歌手名重试。 部分来源暂不可用：原始来源。可稍后重试。"));
    }

    [Theory]
    [InlineData("zh-Hans", "标记为纯音乐")]
    [InlineData("zh-Hant", "標記為純音樂")]
    [InlineData("en", "Mark as instrumental")]
    [InlineData("ja", "インストゥルメンタルに設定")]
    public void InstrumentalCommandsAndEvidenceResolveInEveryLanguage(string language, string menuLabel)
    {
        UiText.SetLanguage(language);
        Assert.Equal(menuLabel, UiText.T("标记为纯音乐"));
        foreach (string key in new[] { "手动标记纯音乐", "录音标题标记", "录音标题标记 · 自动检查", "录音标题明确标记为纯音乐或伴奏" })
        {
            string localized = UiText.Status(key);
            if (language == "zh-Hans") Assert.Equal(key, localized);
            else Assert.NotEqual(key, localized);
        }
        Assert.Empty(UiText.MissingKeys);
    }

    [Theory]
    [InlineData("zh-Hans", "将所选 2 首标记为纯音乐")]
    [InlineData("zh-Hant", "將所選 2 首標記為純音樂")]
    [InlineData("en", "Mark 2 selected as instrumental")]
    [InlineData("ja", "選択した 2 曲をインストゥルメンタルに設定")]
    public void BatchInstrumentalMenuFormatsSelectedCount(string language, string expected)
    {
        UiText.SetLanguage(language);
        const int count = 2;
        Assert.Equal(expected, UiText.F($"将所选 {count} 首标记为纯音乐"));
        Assert.Empty(UiText.MissingKeys);
    }

    [Fact]
    public void UnknownContentIsNeverTranslatedOrStripped()
    {
        UiText.SetLanguage("en");
        const string unknown="原创标题と原文 🌙\nC:\\个人资料\\歌词.lrc\r\n";
        Assert.Equal(unknown,UiText.Status(unknown));
        Assert.Equal(unknown,UiText.T(unknown));
    }

    [Fact]
    public void SwitchingLanguagesDoesNotReuseThePreviousStatusCache()
    {
        UiText.SetLanguage("en");Assert.Equal("Chinese complete 3/4",UiText.Status("中文完整 3/4"));
        UiText.SetLanguage("ja");Assert.Equal("中国語訳あり 3/4",UiText.Status("中文完整 3/4"));
        UiText.SetLanguage("zh-Hans");Assert.Equal("中文完整 3/4",UiText.Status("中文完整 3/4"));
    }

    [Fact]
    public void AllTranslatedCatalogsPreserveCompositePlaceholderIndexes()
    {
        foreach(string language in new[]{"zh-Hant","en","ja"})
        {
            Assert.NotEmpty(UiText.Catalogs[language]);
            foreach(var pair in UiText.Catalogs[language])
                Assert.Equal(UiText.Placeholders(pair.Key),UiText.Placeholders(pair.Value));
        }
    }
}
