using System.IO.Compression;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class DesktopLyricsImportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"LumaDesktopTests-{Guid.NewGuid():N}");
    private static readonly Track Song = new("Test recording", "Test artist", "Test album", 180000);
    private static readonly Track Other = Song with { Title = "Second recording" };
    private const string Timed = "[00:01.00]The morning light returns\n[00:45.00]A new day begins\n[01:20.00]We follow the road";
    private static readonly ChineseTranslation Translation = new(TranslationAlignment.Hash(Timed),
        [new(0, "晨光归来"), new(1, "新的一天开始"), new(2, "我们沿路前行")],
        "Test translation", "https://example.org/translation", "Test review", DateTimeOffset.UtcNow);

    [Fact]
    public void ExportedPersonalZipImportsTimedOriginalOffsetAndTranslation()
    {
        string source = Create("source");
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
        {
            var binding = lyrics.Save(Song, Timed, "Test source", manual: true);
            lyrics.SetOffset(binding.Id, 425);
        }
        using (var translations = new TranslationRepository(source)) translations.Save(Song, Translation, manual: true);

        string zip = Path.Combine(root, "personal.lumalibrary.zip");
        PersonalLibraryArchive.ExportZip(source, zip);
        string target = Path.Combine(root, "target");
        Assert.Equal(new DesktopImportResult(1, 0, 1, 0, "zip"), DesktopLyricsImport.Import(zip, target));
        Assert.Equal(new DesktopImportResult(0, 1, 0, 1, "zip"), DesktopLyricsImport.Import(zip, target));
        using var imported = new LyricsRepository(Path.Combine(target, "lyrics.db"), readOnly: true);
        var original = Assert.IsType<LyricsBinding>(imported.FindReadOnly(Song));
        Assert.Equal(Timed, original.Raw);
        Assert.Equal(425, original.OffsetMs);
        Assert.True(original.Manual);
        using var restored = new TranslationRepository(target, readOnly: true);
        var translated = Assert.Single(restored.ReadAll());
        Assert.True(translated.Manual);
        Assert.Equal(Translation.SourceHash, translated.Translation.SourceHash);
        Assert.Equal(Translation.Lines.ToArray(), translated.Translation.Lines.ToArray());
    }

    [Fact]
    public void ExportedZipAndDirectoryImportActiveLanguageFonts()
    {
        string source = Create("source");
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
            lyrics.Save(Song, Timed, "Fixture", manual: true);
        File.WriteAllText(Path.Combine(source, "settings.json"), """
            {
              "OverlayFont": " Arial ",
              "OverlayFontLanguage": "en-US",
              "OverlayLanguageFonts": {
                "Fonts": {
                  "zh-CN": "Noto Sans CJK SC",
                  "zh-TW": "Noto Serif CJK TC",
                  "ja-JP": "Noto Sans CJK JP",
                  "en": "Georgia",
                  "ko": "bad/family"
                },
                "Order": ["zh-CN", "zh-TW", "ja-JP", "en", "ko"]
              }
            }
            """);
        string exported = Path.Combine(root, "exported");
        PersonalLibraryArchive.Export(source, exported);
        string zip = Path.Combine(root, "personal.lumalibrary.zip");
        ZipFile.CreateFromDirectory(exported, zip);

        foreach (string input in new[] { source, exported, zip })
        {
            string target = Path.Combine(root, Guid.NewGuid().ToString("N"));
            var result = DesktopLyricsImport.Import(input, target);
            Assert.Equal(1, result.ImportedLyrics);
            var fonts = Assert.IsType<DesktopFontPreferences>(result.ImportedFontPreferences);
            Assert.Equal(("Arial", "en"), (fonts.Font, fonts.FontLanguage));
            Assert.Equal(["zh-Hans", "zh-Hant", "ja"], fonts.LanguageFonts.Languages);
            Assert.Equal("Noto Sans CJK SC", fonts.LanguageFonts.Fonts["zh-Hans"]);
            Assert.Equal("Noto Serif CJK TC", fonts.LanguageFonts.Fonts["zh-Hant"]);
            Assert.Equal("Noto Sans CJK JP", fonts.LanguageFonts.Fonts["ja"]);
        }
    }

    [Theory]
    [InlineData("{invalid")]
    [InlineData("{\"OverlayFont\":\"bad/family\"}")]
    [InlineData(null)]
    public void InvalidOptionalSettingsDoNotInterruptZipImport(string? settings)
    {
        string source = Create("source");
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
            lyrics.Save(Song, Timed, "Fixture", manual: true);
        string exported = Path.Combine(root, "exported");
        PersonalLibraryArchive.Export(source, exported);
        File.WriteAllText(Path.Combine(exported, "settings.json"),
            settings ?? new string(' ', 1024 * 1024) + "{\"OverlayFont\":\"Arial\"}");
        string zip = Path.Combine(root, "backup.zip");
        ZipFile.CreateFromDirectory(exported, zip, CompressionLevel.Fastest, includeBaseDirectory: true);

        var result = DesktopLyricsImport.Import(zip, Path.Combine(root, "target"));
        Assert.Equal(1, result.ImportedLyrics);
        Assert.Null(result.ImportedFontPreferences);
    }

    [Fact]
    public void LegacyDesktopDefaultFontUsesSystemDefaultAndNormalizesChinese()
    {
        string source = Create("source");
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
            lyrics.Save(Song, Timed, "Fixture", manual: true);
        File.WriteAllText(Path.Combine(source, "settings.json"),
            """{"OverlayFont":"Microsoft YaHei UI","OverlayFontLanguage":"zh"}""");

        var result = DesktopLyricsImport.Import(source, Path.Combine(root, "target"));
        var fonts = Assert.IsType<DesktopFontPreferences>(result.ImportedFontPreferences);
        Assert.Equal(("", "zh-Hans"), (fonts.Font, fonts.FontLanguage));
        Assert.Empty(fonts.LanguageFonts.Fonts);
    }

    [Fact]
    public void LooseDatabasesKeepManualRecordsAndImportMissingRecordings()
    {
        string source = Create("source");
        string target = Create("target");
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
        {
            lyrics.Save(Song, Timed, "Automatic fixture", manual: false);
            lyrics.Save(Other, Timed, "Automatic fixture", manual: false);
        }
        using (var lyrics = new LyricsRepository(Path.Combine(target, "lyrics.db")))
            lyrics.Save(Song, "Retained manual original", "Manual", manual: true, plain: true);
        using (var translations = new TranslationRepository(source))
        {
            translations.Save(Song, Translation);
            translations.Save(Other, Translation);
        }
        using (var translations = new TranslationRepository(target))
            translations.Save(Song, Translation with { Source = "Retained manual translation" }, manual: true);

        Assert.Equal(new DesktopImportResult(1, 1, 0, 0, "sqlite"), DesktopLyricsImport.Import(Path.Combine(source, "lyrics.db"), target));
        Assert.Equal(new DesktopImportResult(0, 0, 1, 1, "sqlite"), DesktopLyricsImport.Import(Path.Combine(source, "translations.db"), target));
        using var imported = new LyricsRepository(Path.Combine(target, "lyrics.db"), readOnly: true);
        Assert.Equal("Retained manual original", imported.FindReadOnly(Song)?.Raw);
        Assert.Equal(Timed, imported.FindReadOnly(Other)?.Raw);
        using var restored = new TranslationRepository(target, readOnly: true);
        var rows = restored.ReadAll();
        Assert.Equal("Retained manual translation", rows.Single(item => item.Track == Song).Translation.Source);
        Assert.Equal(Translation.SourceHash, rows.Single(item => item.Track == Other).Translation.SourceHash);
    }

    [Fact]
    public void InvalidFileAndTraversalArchiveAreRejectedAndStagingIsCleaned()
    {
        Directory.CreateDirectory(root);
        string corrupt = Path.Combine(root, "corrupt.db");
        File.WriteAllText(corrupt, "Invalid database fixture");
        string zip = Path.Combine(root, "unsafe.zip");
        string escaped = $"escape-{Guid.NewGuid():N}.db";
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("lyrics.db").Open())) writer.Write("staged");
            using (var writer = new StreamWriter(archive.CreateEntry("../" + escaped).Open())) writer.Write("unsafe");
        }
        string[] before = StagingDirectories();
        string target = Path.Combine(root, "target");
        Assert.Throws<InvalidDataException>(() => DesktopLyricsImport.Import(corrupt, target));
        Assert.Throws<InvalidDataException>(() => DesktopLyricsImport.Import(zip, target));
        Assert.Equal(before, StagingDirectories());
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), escaped)));
        Assert.False(Directory.Exists(target));
    }

    private static string[] StagingDirectories() =>
        Directory.GetDirectories(Path.GetTempPath(), "LumaDesktopImport-*").Order().ToArray();

    private string Create(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
