using System.Windows;
namespace LumaLyrics.App;

public partial class MainWindow
{
    ImmersiveLyricsWindow? immersiveWindow;
    internal bool ImmersiveVisible=>immersiveWindow?.IsVisible==true;
    void ImmersiveLyricsClicked(object sender,RoutedEventArgs e)=>OpenImmersiveLyrics();
    internal ImmersiveLyricsWindow OpenImmersiveLyrics()
    {
        if(immersiveWindow is {} existing)
        {
            if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Maximized;
            existing.Activate();return existing;
        }
        var window=new ImmersiveLyricsWindow(coordinator,()=>SyncImmersiveLyrics(force:true)){Owner=this};
        immersiveWindow=window;
        window.Closed+=(_,_)=>{if(ReferenceEquals(immersiveWindow,window))immersiveWindow=null;};
        window.Show();SyncImmersiveLyrics(force:true);return window;
    }
    void SyncImmersiveLyrics(bool force=false)
    {
        immersiveWindow?.Sync(displayed,displayOriginalLines,displayTranslationLines,displayedTranslationEnabled,currentIndex,force);
    }
}
