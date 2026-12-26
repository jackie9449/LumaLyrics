using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

public partial class MainWindow
{
    DesktopLyricFontProfile? appliedMainTypography;
    string? appliedMainTypographyTheme;
    DesktopLyricFontProfile MainTypography=>DesktopLyricTypography.Get(settings,settings.UiTheme,false);
    void InvalidateMainTypography()=>appliedMainTypography=null;
    void ApplyMainTypographyIfNeeded(DesktopLyricFontProfile profile)
    {
        var theme=AppThemes.Find(settings.UiTheme).Id;
        if(appliedMainTypography==profile && appliedMainTypographyTheme==theme)return;
        appliedMainTypography=profile;appliedMainTypographyTheme=theme;
        for(int i=0;i<lyricBlocks.Count;i++)
        {
            DesktopLyricFontRendering.Apply(lyricBlocks[i],profile,theme);
            DesktopLyricFontRendering.Apply(translationBlocks[i],profile,theme,translated:true);
        }
    }
    void RefreshMainTypography()
    {
        if(lyricBlocks.Count>0 && (appliedMainTypography!=MainTypography || appliedMainTypographyTheme!=AppThemes.Find(settings.UiTheme).Id))
            StyleLyricLines(-1,currentIndex);
    }
}
