using System.Text.Json;
using LumaLyrics.Infrastructure;
using static LumaLyrics.Infrastructure.ImmersiveFontProfiles;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class ImmersiveFontProfilesTests
{
    [Fact]
    public void EachApplicationThemeKeepsItsOwnProfileAcrossSwitchesAndJsonReload()
    {
        Assert.Equal(6, AppThemes.All.Count);
        var profiles = new Dictionary<string, ImmersiveFontSettings>();
        var expected = new Dictionary<string, ImmersiveFontSettings>();
        string active = AppThemes.Default;
        var flat = DefaultProfile;
        foreach (var theme in AppThemes.All)
        {
            var value = DefaultProfile with
            {
                SizeSp = MinimumSize + expected.Count, Weight = "Medium", UniversalFamily = "serif",
                Languages = new LanguageFontPreferences().Set(LyricFontLanguages.SystemLanguage, theme.Id)
            };
            expected.Add(theme.Id, value);
            var previous = profiles;
            (profiles, flat) = Set(profiles, active, theme.Id, value, flat, flat.SizeSp!.Value);
            Assert.DoesNotContain(theme.Id, previous.Keys);
            Assert.Equal(expected[active], flat);
        }
        profiles = JsonSerializer.Deserialize<Dictionary<string, ImmersiveFontSettings>>(JsonSerializer.Serialize(profiles))!;
        foreach (var theme in AppThemes.All.Reverse())
        {
            (profiles, flat) = SwitchActiveTheme(profiles, active, flat, flat.SizeSp!.Value, null, theme.Id);
            active = theme.Id;
            Assert.Equal(expected[active], flat);
            Assert.Equal(expected[active], Get(profiles, active, null, null, DefaultSize));
            Assert.Equal(active, flat.Languages.Fonts[LyricFontLanguages.SystemLanguage]);
            Assert.False(Initialize(profiles, active, flat, flat.SizeSp!.Value, _ => null).Changed);
        }
    }

    [Fact]
    public void LegacyFlatJsonUsesSeparateSizeAndOnlyMigratesToActiveTheme()
    {
        var legacy = JsonSerializer.Deserialize<ImmersiveFontSettings>("""
            {"Source":"custom","Weight":"Black","UniversalFamily":"","Languages":{"Fonts":{"zh-Hans":"KaiTi"},"Order":["zh-Hans"]}}
            """)!;
        Assert.Null(legacy.SizeSp);
        var result = Initialize(null, "studio", legacy, 40, _ => null);
        Assert.True(result.Changed);
        Assert.Equal("studio", Assert.Single(result.Profiles).Key);
        Assert.Equal("sans-serif", result.ActiveProfile.UniversalFamily);
        Assert.Equal("Black", result.ActiveProfile.Weight);
        Assert.Equal(40, result.ActiveProfile.SizeSp);
        Assert.Equal("KaiTi", result.ActiveProfile.Languages.Fonts["zh-Hans"]);
        Assert.Equal(result.ActiveProfile, Get(null, "studio", null, legacy, 40));
        Assert.Equal(DefaultProfile, Get(null, "studio", "paper", legacy, 40));
        Assert.Equal(DefaultProfile, Get(result.Profiles, "paper", null, legacy, 40));
        Assert.False(Initialize(result.Profiles, "studio", result.ActiveProfile, 40, _ => null).Changed);
    }

    [Theory]
    [InlineData("app:paper", "serif", "Bold", 41)]
    [InlineData("app:bauhaus", "sans-serif", "Black", 41)]
    [InlineData("overlay:saved", null, "Medium", 36)]
    public void LinkedLegacySourceDetachesOnce(string source, string? family, string weight, int size)
    {
        var overlay = new OverlayAppearance { Font = "Custom", FontLanguage = "en", Weight = "Medium", FontSize = 35.8 };
        var result = Initialize(null, "frost", new(source), 41, name => name == "saved" ? overlay : null);
        Assert.True(result.Changed);
        Assert.Equal("frost", Assert.Single(result.Profiles).Key);
        Assert.Equal(Custom, result.ActiveProfile.Source);
        Assert.Equal(family, result.ActiveProfile.UniversalFamily);
        Assert.Equal(weight, result.ActiveProfile.Weight);
        Assert.Equal(size, result.ActiveProfile.SizeSp);
        if (source.StartsWith(OverlayPrefix)) Assert.Equal("Custom", result.ActiveProfile.Languages.Fonts["en"]);
        Assert.False(Initialize(result.Profiles, "frost", result.ActiveProfile, size, _ => throw new InvalidOperationException()).Changed);
    }

    [Fact]
    public void SwitchPreservesLegacyOnlyOnOldThemeAndHonorsExplicitNewProfiles()
    {
        var legacy = new ImmersiveFontSettings(Weight: "Bold");
        var switched = SwitchActiveTheme(null, "paper", legacy, 38, null, "studio");
        Assert.Equal(DefaultProfile, switched.ActiveProfile);
        Assert.Equal(legacy with { SizeSp = 38 }, switched.Profiles["paper"]);

        var next = new Dictionary<string, ImmersiveFontSettings> { ["paper"] = DefaultProfile, ["studio"] = new(Weight: "Black") };
        switched = SwitchActiveTheme(null, "paper", legacy, 38, next, "studio");
        Assert.Equal("studio", Assert.Single(switched.Profiles).Key);
        Assert.Equal("Black", switched.ActiveProfile.Weight);
        Assert.Equal(DefaultSize, switched.ActiveProfile.SizeSp);
    }

    [Fact]
    public void CopiesPreserveSourceAndResetAffectsOnlyTarget()
    {
        var legacy = new ImmersiveFontSettings(Weight: "Bold") { Languages = new LanguageFontPreferences().Set("en", "English") };
        var overlay = new OverlayAppearance
        {
            FontLanguage = "zh-Hans", Font = "KaiTi", Weight = "Medium", FontSize = 60,
            LanguageFonts = new LanguageFontPreferences().Set("en", "Other")
        };
        var copy = CopyFromSource(null, "paper", "studio", "overlay:example", legacy, 37, name => name == "example" ? overlay : null);
        Assert.True(copy.Applied);
        Assert.Equal(legacy with { SizeSp = 37 }, copy.ActiveProfile);
        var saved = copy.Profiles["studio"];
        Assert.Null(saved.UniversalFamily);
        Assert.Equal(MaximumSize, saved.SizeSp);
        Assert.Equal("Medium", saved.Weight);
        Assert.Equal("KaiTi", saved.Languages.Fonts["zh-Hans"]);
        Assert.Equal("Other", saved.Languages.Fonts["en"]);
        copy = CopyFromSource(copy.Profiles, "paper", "frost", "immersive:studio", null, DefaultSize, _ => null);
        Assert.True(copy.Applied);
        Assert.Equal(saved, copy.Profiles["frost"]);
        var title = CopyFromSource(copy.Profiles, "paper", "studio", "app:bauhaus", null, DefaultSize, _ => null);
        Assert.True(title.Applied);
        Assert.Equal(new ImmersiveFontSettings(Custom, "Black") { UniversalFamily = "sans-serif", SizeSp = MaximumSize }, title.Profiles["studio"]);
        Assert.Equal(saved, title.Profiles["frost"]);
        Assert.Equal(saved, copy.Profiles["studio"]);
        var reset = Reset(title.Profiles, "paper", "studio", null, DefaultSize);
        Assert.DoesNotContain("studio", reset.Profiles.Keys);
        Assert.Equal(title.ActiveProfile, reset.ActiveProfile);
        Assert.Equal(saved, reset.Profiles["frost"]);
        reset = Reset(reset.Profiles, "paper", null, reset.ActiveProfile, 37);
        Assert.Equal(DefaultProfile, reset.ActiveProfile);
        Assert.Equal("frost", Assert.Single(reset.Profiles).Key);
    }

    [Fact]
    public void InitializationRepairsInvalidEntriesAndFlatMirrorsOnce()
    {
        var profiles = new Dictionary<string, ImmersiveFontSettings>
        {
            ["paper"] = new("unknown", "unknown") { SizeSp = 3, UniversalFamily = "unknown" },
            ["bad-key"] = new(Weight: "Bold"), ["studio"] = DefaultProfile, ["liquid"] = null!
        };
        var result = Initialize(profiles, "paper", DefaultProfile, 100, _ => null);
        Assert.True(result.Changed);
        Assert.Equal("paper", Assert.Single(result.Profiles).Key);
        Assert.Equal(DefaultProfile with { SizeSp = MinimumSize }, result.ActiveProfile);
        Assert.True(Initialize(result.Profiles, "paper", DefaultProfile, MinimumSize, _ => null).Changed);
        Assert.True(Initialize(result.Profiles, "paper", result.ActiveProfile, MaximumSize, _ => null).Changed);
        Assert.False(Initialize(result.Profiles, "paper", result.ActiveProfile, MinimumSize, _ => null).Changed);
        Assert.Equal(4, profiles.Count);
        Assert.False(Initialize(new Dictionary<string, ImmersiveFontSettings>(), "paper", DefaultProfile, DefaultSize, _ => null).Changed);
    }
}
