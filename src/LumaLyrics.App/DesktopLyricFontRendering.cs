using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

internal static class DesktopLyricFontRendering
{
    internal static string DefaultWeight(string theme)
    {
        var weight=ThemeDesign.For(theme).Weight;
        // Match the main lyric surface's existing Bauhaus treatment.
        if(theme=="bauhaus")return "SemiBold";
        return weight==FontWeights.Light?"Light":weight==FontWeights.Normal?"Normal":weight==FontWeights.Bold?"Bold":"SemiBold";
    }
    internal static FontWeight Weight(DesktopLyricFontProfile profile,string theme)=>(profile.Weight??DefaultWeight(profile.ThemeFontId??theme)) switch
    {
        "Light"=>FontWeights.Light,"Normal"=>FontWeights.Normal,"Medium"=>FontWeights.Medium,
        "Bold"=>FontWeights.Bold,"Black"=>FontWeights.Black,_=>FontWeights.SemiBold
    };
    internal static FontFamily ThemeFamily(string theme,bool translated=false)
        =>new(translated?UiTypography.Sans:theme is "paper" or "studio"?UiTypography.Display(ThemeDesign.For(theme).DisplayFont):UiTypography.Sans);
    internal static void Apply(TextBlock line,DesktopLyricFontProfile profile,string theme,bool translated=false,string? languageOverride=null)
    {
        if(profile.Family is not null)
        {
            var font=profile.FontAppearance(LyricFontLanguages.SystemLanguage).Normalize();
            LyricFontRenderer.Apply(line,font,languageOverride??(translated?LyricFontRenderer.ChineseLanguage(line.Text,font.FontLanguage):null));
        }
        else
        {
            // Remove the custom font runs before returning to theme defaults.
            string text=line.Text; if(line.Inlines.Count>0){line.Inlines.Clear();line.Text=text;}
            line.ClearValue(FrameworkElement.LanguageProperty);line.ClearValue(FrameworkElement.FlowDirectionProperty);
            line.FontFamily=ThemeFamily(profile.ThemeFontId??theme,translated);
        }
        line.FontWeight=translated?FontWeights.Normal:Weight(profile,theme);
    }
}
