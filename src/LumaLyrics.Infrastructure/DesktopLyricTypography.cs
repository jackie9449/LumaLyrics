namespace LumaLyrics.Infrastructure;

// Desktop settings are separate from Android and floating-lyric appearance.
public sealed record DesktopLyricFontProfile
{
    public string? Family {get;init;}
    public string? FontLanguage {get;init;}
    public LanguageFontPreferences Languages {get;init;}=new();
    public string? ThemeFontId {get;init;}
    public string? Weight {get;init;}
    public double? Size {get;init;}

    public DesktopLyricFontProfile Normalize()
    {
        var family=LanguageFontPreferences.ValidFamily(Family)?Family!.Trim():null;
        string? language=family is null?null:LyricFontLanguages.NormalizeTag(FontLanguage)??LyricFontLanguages.SystemLanguage;
        return new()
        {
            Family=family,FontLanguage=language,
            Languages=family is null?new():(Languages??new()).Normalize(language!),
            ThemeFontId=family is null && AppThemes.All.Any(t=>t.Id==ThemeFontId)?ThemeFontId:null,
            Weight=Weight is "Light" or "Normal" or "Medium" or "SemiBold" or "Bold" or "Black"?Weight:null,
            Size=Size is {} size && double.IsFinite(size)?Math.Clamp(size,18,96):null
        };
    }
    public OverlayAppearance FontAppearance(string fallbackLanguage)
        =>new(){Font=Family??LyricFontLanguages.Get(fallbackLanguage).Fallback,FontLanguage=FontLanguage??fallbackLanguage,
            LanguageFonts=Languages??new(),Weight=Weight??"SemiBold",FontSize=Size??34};
    public static DesktopLyricFontProfile FromOverlay(OverlayAppearance appearance)
        =>new DesktopLyricFontProfile{Family=appearance.Font,FontLanguage=appearance.FontLanguage,Languages=appearance.LanguageFonts,
            Weight=appearance.Weight,Size=appearance.FontSize}.Normalize();
}
public static class DesktopLyricTypography
{
    public static DesktopLyricFontProfile Default {get;}=new();
    public static Dictionary<string,DesktopLyricFontProfile> NormalizeProfiles(IReadOnlyDictionary<string,DesktopLyricFontProfile>? source)
    {
        var result=new Dictionary<string,DesktopLyricFontProfile>(StringComparer.Ordinal);
        if(source is not null)
            foreach(var (key,value) in source)
                if(AppThemes.All.Any(t=>t.Id==key) && value is not null && value.Normalize() is {} valid && valid!=new DesktopLyricFontProfile())
                    result[key]=valid;
        return result;
    }
    public static DesktopLyricFontProfile Get(AppSettings settings,string? theme,bool immersive)
    {
        var profiles=immersive?settings.DesktopImmersiveFonts:settings.DesktopMainLyricFonts;
        return profiles?.GetValueOrDefault(AppThemes.Find(theme).Id)??Default;
    }
    public static void Set(AppSettings settings,string? theme,bool immersive,DesktopLyricFontProfile value)
    {
        var profiles=NormalizeProfiles(immersive?settings.DesktopImmersiveFonts:settings.DesktopMainLyricFonts);
        string id=AppThemes.Find(theme).Id;var normalized=value.Normalize();
        if(normalized==new DesktopLyricFontProfile())profiles.Remove(id);else profiles[id]=normalized;
        if(immersive)settings.DesktopImmersiveFonts=profiles;else settings.DesktopMainLyricFonts=profiles;
    }
    // A copy is a snapshot of the source values, not a link to its profile.
    public static DesktopLyricFontProfile Copy(DesktopLyricFontProfile source,string sourceTheme,string effectiveWeight,double effectiveSize)
        =>(source with{ThemeFontId=source.Family is null?source.ThemeFontId??AppThemes.Find(sourceTheme).Id:null,
            Weight=source.Weight??effectiveWeight,Size=source.Size??effectiveSize}).Normalize();
}
