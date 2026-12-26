using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace LumaLyrics.App;

internal sealed partial class MusicLibraryView
{
    public static readonly DependencyProperty NativePlaybackAvailableProperty=DependencyProperty.Register(nameof(NativePlaybackAvailable),typeof(bool),typeof(MusicLibraryView),new PropertyMetadata(true));
    public bool NativePlaybackAvailable{get=>(bool)GetValue(NativePlaybackAvailableProperty);private set=>SetValue(NativePlaybackAvailableProperty,value);}
    Func<bool>? nativeAvailable;Func<CancellationToken>? nativePreferenceToken;
    readonly TextBlock nativeNotice=new(){Visibility=Visibility.Collapsed,FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    internal void ConfigureNativePlaybackAvailability(Func<bool> available,Func<CancellationToken>? preferenceToken=null){nativeAvailable=available;nativePreferenceToken=preferenceToken;RefreshNativePlaybackAvailability();}
    void SetupNativeNotice()
    {
        nativeNotice.Text=UiText.T("此播放器不提供 Apple Music 原生队列、资料库播放或原词校对。");
        ThemeManager.Bind(nativeNotice,TextBlock.ForegroundProperty,"MutedBrush");headingCopy.Children.Add(nativeNotice);
    }
    bool RefreshNativePlaybackAvailability()
    {
        bool available=nativeAvailable?.Invoke()??true;
        if(NativePlaybackAvailable==available)return available;
        NativePlaybackAvailable=available;nativeNotice.Visibility=available?Visibility.Collapsed:Visibility.Visible;
        if(available && status.Text==nativeNotice.Text)status.Text=UiText.T("双击歌曲或按 Enter 播放 · 歌词与封面随实际播放同步");
        UpdatePlaylistSelectedControl(showingPlaylists&&!showingQueue);
        playAlbumButton.IsEnabled=available&&selectedAlbum?.CanPlay==true&&playAlbum is not null;
        playlistPlay.IsEnabled=available&&selectedPlaylist?.CanPlay==true&&(playPlaylist is not null||playPlaylistSelection is not null);
        playlistOrder.IsEnabled=playlistRepeat.IsEnabled=available&&playPlaylistSelection is not null;
        lastTrack="\0"; // Re-evaluate native library highlight even if metadata is identical.
        return available;
    }
    bool RequireNativePlayback()
    {
        if(RefreshNativePlaybackAvailability())return true;
        status.Text=UiText.T("此播放器不提供 Apple Music 原生队列、资料库播放或原词校对。");return false;
    }
    internal static MultiBinding NativeActionBinding(string path,MusicLibraryView? source=null)
    {
        var binding=new MultiBinding{Converter=NativeActionConverter.Instance};
        binding.Bindings.Add(new Binding(path));
        var availability=new Binding(nameof(NativePlaybackAvailable));
        if(source is not null)availability.Source=source;
        else availability.RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(MusicLibraryView),1);
        binding.Bindings.Add(availability);
        return binding;
    }
    sealed class NativeActionConverter:IMultiValueConverter
    {
        public static readonly NativeActionConverter Instance=new();
        public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)=>values.Length==2&&values[0] is true&&values[1] is true;
        public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }
}
