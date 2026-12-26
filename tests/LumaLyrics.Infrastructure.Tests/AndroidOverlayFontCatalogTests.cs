using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidOverlayFontCatalogTests
{
    [Fact]
    public void EachOfTheThirtyLanguagesHasAtLeastTenBuiltInChoicesBeyondSystemDefault()
    {
        Assert.Equal(30, LyricFontLanguages.All.Count);
        foreach (var language in LyricFontLanguages.All)
        {
            var options = AndroidOverlayFontCatalog.FilterForLanguage(language.Tag, [], []);
            Assert.Equal("", options[0].Id);
            int minimum = language.Tag switch { "en" => 50, "ru" => 25, _ => 10 };
            Assert.True(options.Count(font => font.Id.Length > 0) >= minimum, language.Tag);
        }
    }

    [Fact]
    public void SimplifiedChineseListsItsRegionalFacesWithFixedWeights()
    {
        var options = AndroidOverlayFontCatalog.FilterForLanguage("zh-CN", [], []);
        Assert.Equal(
        [
            "", "Noto Sans CJK SC", "Noto Sans CJK SC Thin", "Noto Sans CJK SC Light",
            "Noto Sans CJK SC Medium", "Noto Sans CJK SC Bold", "Noto Sans CJK SC Black",
            "Noto Serif CJK SC", "Noto Serif CJK SC Light", "Noto Serif CJK SC Bold", "Noto Serif CJK SC Black"
        ], options.Select(font => font.Id));
        Assert.Equal<int?>([null, null, 100, 250, 500, 700, 850, null, 300, 700, 900],
            options.Select(font => font.FixedWeight));
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("ar")]
    [InlineData("he")]
    [InlineData("hi")]
    [InlineData("th")]
    [InlineData("bn")]
    [InlineData("ta")]
    public void ScriptSpecificOptionsBelongToTheRequestedLanguage(string tag)
    {
        var options = AndroidOverlayFontCatalog.FilterForLanguage(tag, [], []);
        Assert.Equal(11, options.Count);
        Assert.All(options.Skip(1), font =>
        {
            Assert.Equal([tag], font.Languages);
            Assert.Empty(font.Scripts);
        });
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("ru", false)]
    [InlineData("el", false)]
    public void WesternScriptOptionsExcludeUnrelatedAndLatinOnlyFaces(string tag, bool latin)
    {
        var options = AndroidOverlayFontCatalog.FilterForLanguage(tag, [], []);
        string script = LyricFontLanguages.Get(tag).Script;
        Assert.All(options.Skip(1), font => Assert.True(font.Scripts.Contains(script) || font.Languages.Contains(tag), font.Id));
        Assert.Contains(options, font => font.Id == "Noto Sans");
        Assert.Equal(latin, options.Any(font => font.Id == "cursive"));
    }

    [Fact]
    public void CoverageFiltersImportedVendorAndDisplayFontsWhileKeepingSavedChoices()
    {
        bool Covers(string id, string tag)
        {
            Assert.NotEmpty(id);
            Assert.Equal("en", tag);
            return id is "Readable.ttf" or "OneSans";
        }

        var options = AndroidOverlayFontCatalog.FilterForLanguage("en-US",
            ["Readable.ttf", "Unreadable.ttf", "Saved.ttf"], ["OneSans", "PingFang", "Readable.ttf"], Covers, "Saved.ttf");
        Assert.Contains(options, font => font.Id == "OneSans");
        Assert.Contains(options, font => font.Id == "Saved.ttf");
        Assert.Single(options, font => font.Id == "Readable.ttf");
        Assert.DoesNotContain(options, font => font.Id is "PingFang" or "Unreadable.ttf" or "cursive" or "monospace" or "Caveat");

        var legacy = AndroidOverlayFontCatalog.FilterForLanguage("zh-Hans", [], [], currentSelectedId: "sans-serif-smallcaps");
        Assert.Equal("sans-serif-smallcaps", legacy[^1].Id);
        Assert.Equal(AndroidOverlayFontCatalog.FindBuiltIn("Carrois Gothic SC")!.Name, legacy[^1].Name);
        Assert.DoesNotContain(legacy, font => font.Id == "Carrois Gothic SC");

        var synced = AndroidOverlayFontCatalog.FilterForLanguage("en", [], [], currentSelectedId: "Noto Sans CJK JP");
        Assert.Equal("Noto Sans CJK JP", synced[^1].Id);
        Assert.Equal("思源黑体 · 日文", synced[^1].Name);
    }

    [Fact]
    public void UnfilteredChoicesDeduplicateAndDefaultVendorCoverageIsChineseOnly()
    {
        var options = AndroidOverlayFontCatalog.FilterForLanguage(null, ["Custom.ttf"], ["custom.ttf", "MiSans"]);
        Assert.Equal(AndroidOverlayFontCatalog.BuiltIn.Count + 2, options.Count);
        Assert.Equal("", options[0].Id);
        Assert.Contains("MiSans", AndroidOverlayFontCatalog.FilterForLanguage("zh-TW", [], ["MiSans"]).Select(font => font.Id));
        Assert.DoesNotContain("MiSans", AndroidOverlayFontCatalog.FilterForLanguage("ja", [], ["MiSans"]).Select(font => font.Id));
    }

    [Fact]
    public void DownloadableCatalogContainsOnlyUniqueCjkPacks()
    {
        var builtInIds = AndroidOverlayFontCatalog.BuiltIn.Select(font => font.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(AndroidOverlayFontCatalog.BuiltIn.Count, builtInIds.Count);
        var fonts = AndroidOverlayFontCatalog.Downloadable;
        Assert.True(fonts.Count >= 66);
        Assert.Equal(fonts.Count, fonts.Select(font => font.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(fonts.Count, fonts.Select(font => font.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(AndroidOverlayFontCatalog.GetDownloadableForLanguage("zh-CN").Count >= 15);
        Assert.True(AndroidOverlayFontCatalog.GetDownloadableForLanguage("zh-TW").Count >= 12);
        Assert.True(AndroidOverlayFontCatalog.GetDownloadableForLanguage("ja-JP").Count >= 18);
        Assert.True(AndroidOverlayFontCatalog.GetDownloadableForLanguage("ko-KR").Count >= 18);
        Assert.Equal(fonts.Count, AndroidOverlayFontCatalog.GetDownloadableForLanguage(null).Count);
        Assert.Empty(AndroidOverlayFontCatalog.GetDownloadableForLanguage("en"));
        string[] tags = ["zh-Hans", "zh-Hant", "ja", "ko"];
        Assert.All(fonts, font =>
        {
            Assert.NotEmpty(font.Languages);
            Assert.All(font.Languages, tag => Assert.Contains(tag, tags));
            Assert.Equal(font.Languages.Count, font.Languages.Distinct().Count());
            Assert.DoesNotContain(font.Id, builtInIds);
            Assert.NotEmpty(font.StyleTag);
            Assert.NotEmpty(font.Name);
            Assert.Equal(Path.GetExtension(font.RepoPath), Path.GetExtension(font.FileName));
            Assert.Contains(Path.GetExtension(font.FileName), new[] { ".ttf", ".otf" });
            Assert.InRange(font.ApproxBytes, 16 * 1024L, 20 * 1024 * 1024L);
            Assert.NotNull(AndroidOverlayFontCatalog.FindDownloadable(font.Id.ToLowerInvariant()));
        });
    }

    [Theory]
    [InlineData("ZCOOL KuaiLe", "google/fonts", "ofl/zcoolkuaile/ZCOOLKuaiLe-Regular.ttf")]
    [InlineData("LXGW WenKai Lite", "lxgw/LxgwWenKai-Lite", "fonts/TTF/LXGWWenKaiLite-Regular.ttf")]
    [InlineData("Noto Sans SC", "notofonts/noto-cjk", "Sans/SubsetOTF/SC/NotoSansSC-Regular.otf")]
    [InlineData("Hahmlet", "google/fonts", "ofl/hahmlet/Hahmlet%5Bwght%5D.ttf")]
    public void DownloadMirrorsFollowTheConfiguredFallbackOrder(string id, string repository, string path)
    {
        var font = AndroidOverlayFontCatalog.FindDownloadable(id)!;
        string[] expected =
        [
            $"https://fastly.jsdelivr.net/gh/{repository}@main/{path}",
            $"https://cdn.jsdelivr.net/gh/{repository}@main/{path}",
            $"https://raw.githubusercontent.com/{repository}/main/{path}"
        ];
        var urls = AndroidOverlayFontCatalog.BuildMirrorUrls(font);
        Assert.Equal(expected, urls);
        Assert.All(urls, url => Assert.Equal(Uri.UriSchemeHttps, new Uri(url, UriKind.Absolute).Scheme));
        Assert.Equal(expected, AndroidOverlayFontCatalog.BuildMirrorUrls(font with { Repo = repository }));
    }

    [Fact]
    public void DownloadedChoicesMergeByLanguageAndSavedPacksKeepTheirNames()
    {
        string[] installed = ["zcool kuaile", "ZCOOL KuaiLe", "Huninn", "Unknown"];
        var simplified = AndroidOverlayFontCatalog.FilterForLanguage("zh-Hans",
            ["ZCOOL KuaiLe"], ["zcool kuaile"], downloadedIds: installed);
        var downloaded = Assert.Single(simplified, font => font.Id == "ZCOOL KuaiLe");
        Assert.Equal("站酷快乐体", downloaded.Name);
        Assert.Equal(["zh-Hans"], downloaded.Languages);
        Assert.DoesNotContain(simplified, font => font.Id is "Huninn" or "Unknown");

        var all = AndroidOverlayFontCatalog.FilterForLanguage(null, [], [], downloadedIds: installed);
        Assert.Equal(AndroidOverlayFontCatalog.BuiltIn.Count + 2, all.Count);
        Assert.Contains(all, font => font.Id == "Huninn" && font.Name == "粉圓體");

        foreach (string? language in new[] { "ja", null })
        {
            var saved = AndroidOverlayFontCatalog.FilterForLanguage(language, [], [], currentSelectedId: "huninn");
            Assert.Equal("huninn", saved[^1].Id);
            Assert.Equal("粉圓體", saved[^1].Name);
        }
    }

    [Theory]
    [InlineData("", "系统默认")]
    [InlineData("Noto Sans CJK SC", "思源黑体 · 简体中文")]
    [InlineData("HUNINN", "粉圓體")]
    [InlineData("Personal.ttf", "Personal.ttf")]
    [InlineData(null, "")]
    public void DisplayNameUsesCatalogNamesAndKeepsUnknownIds(string? id, string expected) =>
        Assert.Equal(expected, AndroidOverlayFontCatalog.DisplayName(id));
}
