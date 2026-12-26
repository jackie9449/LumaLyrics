namespace LumaLyrics.Infrastructure;

public sealed record ImmersiveFontSettings(string Source = "custom", string Weight = "SemiBold")
{
    public string? UniversalFamily { get; init; }
    public LanguageFontPreferences Languages { get; init; } = new();
    public int? SizeSp { get; init; }
}

public static class ImmersiveFontProfiles
{
    public const string Custom = "custom", AppPrefix = "app:", OverlayPrefix = "overlay:", ImmersivePrefix = "immersive:";
    public const int MinimumSize = 22, MaximumSize = 52, DefaultSize = 32;
    public static ImmersiveFontSettings DefaultProfile { get; } = new(Custom, "SemiBold") { SizeSp = DefaultSize };

    public static string CanonicalThemeId(string? themeId) => AppThemes.Find(themeId).Id;

    public static (string Family, string Weight) AppThemeTitleTypography(string themeId) =>
        (themeId == "paper" ? "serif" : "sans-serif", themeId == "bauhaus" ? "Black" : "Bold");

    public static ImmersiveFontSettings Normalize(ImmersiveFontSettings? profile, int fallbackSizeSp = DefaultSize) =>
        new(Custom, profile?.Weight is "Normal" or "Medium" or "SemiBold" or "Bold" or "Black" ? profile.Weight : "SemiBold")
        {
            UniversalFamily = profile?.UniversalFamily switch { "" => "sans-serif", "sans-serif" or "serif" => profile.UniversalFamily, _ => null },
            Languages = (profile?.Languages ?? new()).Normalize(""),
            SizeSp = Math.Clamp(profile?.SizeSp ?? fallbackSizeSp, MinimumSize, MaximumSize)
        };

    public static bool IsDefault(ImmersiveFontSettings? profile) => Normalize(profile) == DefaultProfile;

    public static Dictionary<string, ImmersiveFontSettings> NormalizeDictionary(IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles)
    {
        var result = new Dictionary<string, ImmersiveFontSettings>(StringComparer.Ordinal);
        if (profiles is null) return result;
        foreach (var (id, saved) in profiles)
        {
            if (saved is null || CanonicalThemeId(id) != id) continue;
            var profile = Normalize(saved);
            if (profile != DefaultProfile) result.Add(id, profile);
        }
        return result;
    }

    public static ImmersiveFontSettings Get(IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles,
        string? activeThemeId, string? targetThemeId, ImmersiveFontSettings? legacyFlat, int legacySizeSp)
    {
        var active = CanonicalThemeId(activeThemeId);
        var target = CanonicalThemeId(targetThemeId ?? activeThemeId);
        if (profiles?.GetValueOrDefault(target) is { } saved) return Normalize(saved);
        return profiles is not { Count: > 0 } && target == active && legacyFlat is not null
            ? Normalize(legacyFlat, legacySizeSp) : DefaultProfile;
    }

    public static (Dictionary<string, ImmersiveFontSettings> Profiles, ImmersiveFontSettings ActiveProfile) Set(
        IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles, string? activeThemeId, string? targetThemeId,
        ImmersiveFontSettings value, ImmersiveFontSettings? legacyFlat, int legacySizeSp)
    {
        var dict = NormalizeDictionary(profiles);
        var active = CanonicalThemeId(activeThemeId);
        var target = CanonicalThemeId(targetThemeId ?? activeThemeId);
        if (profiles is not { Count: > 0 } && target != active && legacyFlat is not null)
        {
            var migrated = Normalize(legacyFlat, legacySizeSp);
            if (migrated != DefaultProfile) dict[active] = migrated;
        }
        var normalized = Normalize(value);
        if (normalized == DefaultProfile) dict.Remove(target);
        else dict[target] = normalized;
        return (dict, dict.GetValueOrDefault(active) ?? DefaultProfile);
    }

    public static (Dictionary<string, ImmersiveFontSettings> Profiles, ImmersiveFontSettings ActiveProfile) Reset(
        IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles, string? activeThemeId, string? targetThemeId,
        ImmersiveFontSettings? legacyFlat, int legacySizeSp) =>
        Set(profiles, activeThemeId, targetThemeId, DefaultProfile, legacyFlat, legacySizeSp);

    public static (Dictionary<string, ImmersiveFontSettings> Profiles, ImmersiveFontSettings ActiveProfile, bool Changed) Initialize(
        IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles, string? activeThemeId, ImmersiveFontSettings? legacyFlat,
        int legacySizeSp, Func<string, OverlayAppearance?> resolveOverlayProfile)
    {
        var active = CanonicalThemeId(activeThemeId);
        var dict = NormalizeDictionary(profiles);
        if (profiles is not { Count: > 0 } && legacyFlat is not null)
        {
            if (legacyFlat.Source?.StartsWith(AppPrefix, StringComparison.Ordinal) == true ||
                legacyFlat.Source?.StartsWith(OverlayPrefix, StringComparison.Ordinal) == true)
            {
                var copy = CopyFromSource(dict, active, active, legacyFlat.Source, legacyFlat, legacySizeSp, resolveOverlayProfile);
                if (copy.Applied) return (copy.Profiles, copy.ActiveProfile, true);
            }
            var migrated = Normalize(legacyFlat, legacySizeSp);
            if (migrated != DefaultProfile) dict[active] = migrated;
        }
        var activeProfile = dict.GetValueOrDefault(active) ?? DefaultProfile;
        bool changed = profiles is null || dict.Count != profiles.Count ||
            dict.Any(entry => !MatchesStored(profiles.GetValueOrDefault(entry.Key), entry.Value)) ||
            !MatchesStored(legacyFlat, activeProfile) || legacySizeSp != activeProfile.SizeSp;
        return (dict, activeProfile, changed);
    }

    // LanguageFontPreferences equality compares effective language order, including its fallback
    // to the map keys. Persist repairs to the actual serialized Order and Fonts fields as well.
    private static bool MatchesStored(ImmersiveFontSettings? stored, ImmersiveFontSettings normalized) =>
        stored == normalized && stored?.Languages?.Fonts is not null &&
        stored.Languages.Order?.SequenceEqual(normalized.Languages.Order) == true;

    public static (Dictionary<string, ImmersiveFontSettings> Profiles, ImmersiveFontSettings ActiveProfile) SwitchActiveTheme(
        IReadOnlyDictionary<string, ImmersiveFontSettings>? oldProfiles, string? oldUiTheme, ImmersiveFontSettings? oldFlat, int oldSizeSp,
        IReadOnlyDictionary<string, ImmersiveFontSettings>? newProfiles, string? newUiTheme)
    {
        var dict = NormalizeDictionary(newProfiles is { Count: > 0 } ? newProfiles : oldProfiles);
        var oldActive = CanonicalThemeId(oldUiTheme);
        if (oldProfiles is not { Count: > 0 } && oldFlat is not null && newProfiles?.ContainsKey(oldActive) != true)
        {
            var migrated = Normalize(oldFlat, oldSizeSp);
            if (migrated != DefaultProfile) dict[oldActive] = migrated;
        }
        return (dict, dict.GetValueOrDefault(CanonicalThemeId(newUiTheme)) ?? DefaultProfile);
    }

    public static (Dictionary<string, ImmersiveFontSettings> Profiles, ImmersiveFontSettings ActiveProfile, bool Applied) CopyFromSource(
        IReadOnlyDictionary<string, ImmersiveFontSettings>? profiles, string? activeThemeId, string? targetThemeId, string? source,
        ImmersiveFontSettings? legacyFlat, int legacySizeSp, Func<string, OverlayAppearance?> resolveOverlayProfile)
    {
        ImmersiveFontSettings Read(string? id) => Get(profiles, activeThemeId, id, legacyFlat, legacySizeSp);
        ImmersiveFontSettings copy;
        switch (source?.Split(':', 2))
        {
            case ["immersive", var id] when id == CanonicalThemeId(id):
                copy = Read(id);
                break;
            case ["app", var appId] when appId == CanonicalThemeId(appId):
                var (family, weight) = AppThemeTitleTypography(appId);
                copy = new(Custom, weight) { UniversalFamily = family, SizeSp = Read(targetThemeId).SizeSp };
                break;
            case ["overlay", var name] when resolveOverlayProfile(name) is { } overlay:
                var fonts = (overlay.LanguageFonts ?? new()).Normalize("");
                if (LanguageFontPreferences.ValidFamily(overlay.Font))
                    fonts = fonts.Set(LyricFontLanguages.NormalizeTag(overlay.FontLanguage) ?? LyricFontLanguages.SystemLanguage, overlay.Font);
                copy = new(Custom, overlay.Weight)
                {
                    Languages = fonts,
                    SizeSp = double.IsFinite(overlay.FontSize) ? (int)Math.Clamp(Math.Round(overlay.FontSize), MinimumSize, MaximumSize) : DefaultSize
                };
                break;
            default:
                return (NormalizeDictionary(profiles), Read(activeThemeId), false);
        }

        var result = Set(profiles, activeThemeId, targetThemeId, copy, legacyFlat, legacySizeSp);
        return (result.Profiles, result.ActiveProfile, true);
    }
}
