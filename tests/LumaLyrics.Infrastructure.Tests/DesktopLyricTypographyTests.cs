namespace LumaLyrics.Infrastructure.Tests;

public sealed class DesktopLyricTypographyTests:IDisposable
{
    readonly string data=Path.Combine(Path.GetTempPath(),"Luma-batch8-"+Guid.NewGuid().ToString("N"));
    public DesktopLyricTypographyTests()=>Directory.CreateDirectory(data);
    [Fact] public void SurfaceAndThemeProfilesPersistIndependentlyAndOverlayUnaffected()
    {
        var store=new SettingsStore(data);var settings=store.Load();var overlay=OverlayAppearance.From(settings);
        var main=new DesktopLyricFontProfile{Family="Noto Sans",FontLanguage="en",Weight="Bold",Size=30,Languages=new LanguageFontPreferences().Set("ja","Noto Sans CJK JP")};
        var immersive=main with{Size=50,Weight="Normal"};
        DesktopLyricTypography.Set(settings,"liquid",false,main);
        DesktopLyricTypography.Set(settings,"liquid",true,immersive);
        DesktopLyricTypography.Set(settings,"paper",true,immersive with{Size=66});
        store.Save(settings);var loaded=store.Load();
        Assert.Equal(main.Normalize(),DesktopLyricTypography.Get(loaded,"liquid",false));
        Assert.Equal(immersive.Normalize(),DesktopLyricTypography.Get(loaded,"liquid",true));
        Assert.Equal(66,DesktopLyricTypography.Get(loaded,"paper",true).Size);
        Assert.Equal(new DesktopLyricFontProfile(),DesktopLyricTypography.Get(loaded,"paper",false));
        Assert.Equal(overlay,OverlayAppearance.From(loaded));
    }
    [Fact] public void CopyCapturesDefaultsAndDoesNotLinkLaterEdits()
    {
        var settings=new AppSettings();
        var copy=DesktopLyricTypography.Copy(new(),"paper","Normal",34);
        DesktopLyricTypography.Set(settings,"liquid",true,copy);
        DesktopLyricTypography.Set(settings,"paper",false,new(){Size=45});
        Assert.Equal("paper",DesktopLyricTypography.Get(settings,"liquid",true).ThemeFontId);
        Assert.Equal(34,DesktopLyricTypography.Get(settings,"liquid",true).Size);
        Assert.Equal("Normal",DesktopLyricTypography.Get(settings,"liquid",true).Weight);
    }
    [Fact] public void NormalizationRejectsPathsUnknownThemeAndBadSizes()
    {
        var profile=new DesktopLyricFontProfile{Family="../some/private.ttf",FontLanguage="invalid",ThemeFontId="bad",Weight="bad",Size=double.NaN};
        Assert.Equal(new DesktopLyricFontProfile(),profile.Normalize());
        Assert.Equal(96,new DesktopLyricFontProfile{Size=500}.Normalize().Size);
        Assert.Empty(DesktopLyricTypography.NormalizeProfiles(new Dictionary<string,DesktopLyricFontProfile>{{"bad",new(){Size=45}}}));
    }
    public void Dispose()=>Directory.Delete(data,true);
}
