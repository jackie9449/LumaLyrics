using System.Text;
using System.Text.Json;
namespace LumaLyrics.Infrastructure;

public sealed class AppSettings
{
    public string UiTheme { get; set; } = AppThemes.Default;
    public Dictionary<string,DesktopLyricFontProfile> DesktopMainLyricFonts {get;set;}=[];
    public Dictionary<string,DesktopLyricFontProfile> DesktopImmersiveFonts {get;set;}=[];
    public bool ShowPlaybackQueue { get; set; } = true;
    public bool OnlineLookup { get; set; } = true;
    public bool VerboseDiagnostics { get; set; }
    public bool AppleMusicOriginalLyrics {get;set;}=true;
    public bool AutoPrefetchLibrary { get; set; } = true;
    public bool ShowChineseTranslation { get; set; }
    // Legacy code compatibility only; there is no second persisted or runtime state.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OverlayShowChineseTranslation { get=>ShowChineseTranslation; set=>ShowChineseTranslation=value; }
    public string ChineseScript { get; set; } = "original";
    public string UiLanguage { get; set; } = "zh-Hans";
    public string OfflineTranslationLanguage {get;set;}="auto";
    public string? LibraryPath { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public double GlobalOffsetMs { get; set; }
    public double OverlayFontSize { get; set; } = 32;
    public string OverlayColor { get; set; } = "#F5F7FA";
    public string OverlayFont { get; set; } = "Microsoft YaHei UI";
    public string OverlayFontLanguage { get; set; } = "";
    public LanguageFontPreferences OverlayLanguageFonts { get; set; } = new();
    public double OverlayBackgroundOpacity { get; set; } = .65;
    public string OverlayPreset { get; set; } = "柔和卡片";
    public Dictionary<string, OverlayAppearance> OverlayThemeProfiles { get; set; } = [];
    public bool OverlayTwoLines { get; set; } = true;
    public bool OverlayShadow { get; set; } = true;
    public bool OverlayAdaptiveContrast { get; set; }
    public bool OverlayAnimations { get; set; } = true;
    public double OverlayTransitionMs { get; set; } = 220;
    public string OverlayMaterial { get; set; } = "card";
    public string OverlayBackgroundColor { get; set; } = "#101216";
    public string OverlayAccentColor { get; set; } = "#B8A4FF";
    public string OverlayFontWeight { get; set; } = "SemiBold";
    public bool OverlayTransparent { get; set; }
    public bool OverlaySystemBlur { get; set; } = true;
    public bool OverlayLiquidRefraction { get; set; }
    public bool OverlayBorder { get; set; } = true;
    public double OverlayCornerRadius { get; set; } = 24;
    public double? OverlayCornerRatio { get; set; }
    public double OverlayPadding { get; set; } = 24;
    public double OverlayLineGap { get; set; } = 8;
    public double OverlayNextScale { get; set; } = .65;
    public double OverlayNextOpacity { get; set; } = .65;
    public double OverlayShadowStrength { get; set; } = .8;
    public double OverlayGlassIntensity { get; set; } = .55;
    public string OverlayAlignment { get; set; } = "Center";
    public double OverlayWidth { get; set; } = 820;
    public double? OverlayLeft { get; set; }
    public double? OverlayTop { get; set; }
    public string? OverlayMonitor {get;set;}
    public Dictionary<string,OverlayMonitorPlacement> OverlayMonitorPlacements {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public double? MainLeft { get; set; }
    public double? MainTop { get; set; }
    public bool OverlayVisible { get; set; } = true;
    public int OverlayBlankHideSeconds { get; set; } = 10;
    public bool FadeOnPause { get; set; }
    public string ToggleHotkey { get; set; } = "Ctrl+Alt+L";
    public string UnlockHotkey { get; set; } = "Ctrl+Alt+U";
    public Dictionary<string,string> Shortcuts { get; set; } = new();
    public string? PreferredSession { get; set; }
}
public sealed class SettingsStore
{
    public string Root { get; }
    public AppLog Logger { get; }
    readonly string path;
    public SettingsStore(string? root = null)
    {
        Root = DataDirectoryConfiguration.Resolve(root);
        PersonalLibraryArchive.EnsureOutsideSoftware(Root);
        Directory.CreateDirectory(Root);
        DataDirectoryConfiguration.ProtectFromGit(Root);
        path = Path.Combine(Root, "settings.json");
        Logger = new AppLog(Root);
    }
    public AppSettings Load()
    {
        try
        {
            if(!File.Exists(path))return new();
            string raw=File.ReadAllText(path);var settings=JsonSerializer.Deserialize<AppSettings>(raw)??new();
            if(!ArgosLanguages.IsSelection(settings.OfflineTranslationLanguage))settings.OfflineTranslationLanguage="auto";
            settings.OverlayBlankHideSeconds=OverlayBlankHidePolicy.NormalizeSeconds(settings.OverlayBlankHideSeconds);
            settings.OverlayMonitorPlacements=OverlayMonitorLayout.Normalize(settings.OverlayMonitorPlacements);
            settings.DesktopMainLyricFonts=DesktopLyricTypography.NormalizeProfiles(settings.DesktopMainLyricFonts);
            settings.DesktopImmersiveFonts=DesktopLyricTypography.NormalizeProfiles(settings.DesktopImmersiveFonts);
            using var json=JsonDocument.Parse(raw);
            if(json.RootElement.ValueKind==JsonValueKind.Object && !json.RootElement.TryGetProperty(nameof(AppSettings.ShowChineseTranslation),out _) && json.RootElement.TryGetProperty(nameof(AppSettings.OverlayShowChineseTranslation),out var legacy) && legacy.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.ShowChineseTranslation=legacy.GetBoolean();
            return settings;
        }
        catch (Exception e) when (e is JsonException or IOException) { if (File.Exists(path)) File.Copy(path, path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", true); return new(); }
    }
    public void Save(AppSettings settings)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(temp, path, true);
    }
    public void Log(string message) => Logger.Info("App", message);
}
