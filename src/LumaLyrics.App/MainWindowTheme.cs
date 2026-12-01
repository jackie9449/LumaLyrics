using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;

namespace LumaLyrics.App;

public partial class MainWindow
{
    void ApplyThemeIdentity()
    {
        NativeWindow.ApplyFrameChrome(this,settings.UiTheme,ThemeManager.Current.IsDark);
        foreach(Window window in System.Windows.Application.Current.Windows)
            if(window!=this && WindowChrome.GetWindowChrome(window) is not null)
                NativeWindow.ApplyFrameChrome(window,settings.UiTheme,ThemeManager.Current.IsDark);
        var d=ThemeDesign.For(settings.UiTheme);
        NavigationColumn.Width=new(d.RailWidth);
        NavigationShell.CornerRadius=d.Id switch{"frost"=>new(24),"material"=>new(32),_=>new(0)};
        NavigationShell.Margin=d.Id switch{"frost"=>new(8,12,0,20),"material"=>new(10,12,2,20),_=>new(0,6,0,20)};
        NavigationShell.BorderThickness=d.Id is "frost" or "material"?new(0):new(0,0,1,0);
        PlaybackHeader.Margin=new(0,0,0,d.Id=="paper"?24:20);
        LyricsPanel.BorderThickness=d.Id switch{"frost" or "material"=>new(0),"paper"=>new(1,0,0,0),"bauhaus"=>new(1.5),_=>new(1)};
        LyricsPanel.Effect=d.Id=="frost"?new DropShadowEffect{BlurRadius=28,ShadowDepth=7,Opacity=.065,Color=(Color)ColorConverter.ConvertFromString(ThemeManager.Current.Muted),RenderingBias=RenderingBias.Performance}:null;
        ApplyPlaybackLayout();ClipArtwork();
    }
}
