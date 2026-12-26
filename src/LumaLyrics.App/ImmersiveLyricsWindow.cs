using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

// Uses the main coordinator's already-converted display arrays and timing index.
// This window never initiates lookup, rebinds lyrics or changes playback offsets.
internal sealed class ImmersiveLyricsWindow:Window
{
    readonly PlaybackCoordinator coordinator;
    readonly Action refresh;
    readonly StackPanel rows=new(){MaxWidth=1120,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly TextBlock title=new(){FontSize=23,TextTrimming=TextTrimming.CharacterEllipsis},artist=new(){FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock empty=new(){FontSize=20,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock sizeLabel=new(){FontSize=13,VerticalAlignment=VerticalAlignment.Center,Margin=new(6,0,6,0)};
    readonly Button back,play,previous,next,smaller,larger;
    readonly List<(FrameworkElement Host,TextBlock Original,TextBlock? Translation)> lyricRows=[];
    string[]? originals,translations;
    LyricsDocument? document;
    DesktopLyricFontProfile? applied;
    string? appliedTheme;
    bool translationVisible;
    int activeIndex=int.MinValue,scrollRequest;
    DateTime manualUntil=DateTime.MinValue;
    bool closed;
    internal int ActiveIndex=>activeIndex;
    internal IReadOnlyList<TextBlock> OriginalBlocks=>lyricRows.Select(x=>x.Original).ToArray();
    internal IReadOnlyList<TextBlock> TranslationBlocks=>lyricRows.Select(x=>x.Translation).OfType<TextBlock>().ToArray();
    internal ScrollViewer LyricScroll=>scroll;
    internal Button SmallerButton=>smaller;
    internal Button LargerButton=>larger;
    internal Button ReturnButton=>back;
    internal bool IsInstrumentalBlank=>document?.Instrumental==true&&lyricRows.Count==0&&empty.Visibility==Visibility.Collapsed;
    internal ImmersiveLyricsWindow(PlaybackCoordinator coordinator,Action refresh)
    {
        this.coordinator=coordinator;this.refresh=refresh;
        Title=UiText.T("沉浸歌词");WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        Width=1000;Height=760;MinWidth=520;MinHeight=360;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        WindowState=WindowState.Maximized;ShowInTaskbar=true;Icon=ApplicationIcon.CreateWindowIcon();
        FontFamily=new(UiTypography.Sans);ThemeManager.Bind(this,BackgroundProperty,"WindowBrush");ThemeManager.Bind(this,ForegroundProperty,"TextBrush");
        var layout=new Grid{Margin=new(28,18,28,18)};
        layout.RowDefinitions.Add(new(){Height=GridLength.Auto});layout.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        Content=layout;
        var header=new DockPanel{LastChildFill=true,Margin=new(0,0,0,12)};layout.Children.Add(header);
        var exit=new Button{Content=UiText.T("退出沉浸歌词"),ToolTip=UiText.T("退出沉浸歌词")+" · Esc",Padding=new(12,7,12,7),Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(exit,Dock.Right);header.Children.Add(exit);exit.Click+=(_,_)=>Close();
        var heading=new StackPanel();heading.Children.Add(title);heading.Children.Add(artist);header.Children.Add(heading);
        ThemeManager.BindDisplay(title);ThemeManager.Bind(artist,TextBlock.ForegroundProperty,"MutedBrush");
        var body=new Grid();Grid.SetRow(body,1);layout.Children.Add(body);
        body.Children.Add(scroll);scroll.Content=rows;body.Children.Add(empty);
        var fade=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
        fade.GradientStops.Add(new(Colors.Transparent,0));
        fade.GradientStops.Add(new(Colors.Black,.08));fade.GradientStops.Add(new(Colors.Black,.92));
        fade.GradientStops.Add(new(Colors.Transparent,1));fade.Freeze();scroll.OpacityMask=fade;
        ThemeManager.Bind(empty,TextBlock.ForegroundProperty,"MutedBrush");
        back=new Button{Content=UiText.T("回到当前歌词 ↓"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Visibility=Visibility.Collapsed,Margin=new(0,0,0,8)};
        body.Children.Add(back);back.Click+=(_,_)=>{manualUntil=DateTime.MinValue;back.Visibility=Visibility.Collapsed;CenterActive();};
        scroll.PreviewMouseWheel+=(_,_)=>ManualBrowse();
        scroll.PreviewMouseDown+=(_,e)=>{if(e.OriginalSource is DependencyObject d && ScrollControl(d))ManualBrowse();};
        scroll.PreviewKeyDown+=(_,e)=>{if(e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)ManualBrowse();};
        scroll.ScrollChanged+=(_,e)=>{if(e.ViewportHeightChange!=0)UpdateCenterPadding();};
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,12,0,0)};Grid.SetRow(footer,2);layout.Children.Add(footer);
        Button Button(string label,Action action)
        {
            var b=new Button{Content=label,Padding=new(12,7,12,7),Margin=new(4,0,4,0),MinWidth=44};footer.Children.Add(b);b.Click+=(_,_)=>action();return b;
        }
        previous=Button(UiText.T("上一首"),()=>_=Control("previous"));
        play=Button(UiText.T("播放"),()=>_=Control(coordinator.Snapshot?.Status==PlayState.Playing?"pause":"play"));
        next=Button(UiText.T("下一首"),()=>_=Control("next"));
        smaller=Button("A−",()=>AdjustSize(-2));smaller.ToolTip=UiText.T("减小沉浸歌词字号");
        footer.Children.Add(sizeLabel);larger=Button("A+",()=>AdjustSize(2));larger.ToolTip=UiText.T("增大沉浸歌词字号");
        AutomationProperties.SetName(smaller,smaller.ToolTip.ToString());AutomationProperties.SetName(larger,larger.ToolTip.ToString());
        LocalPlaybackShortcut.Attach(this,()=>_=Control(coordinator.Snapshot?.Status==PlayState.Playing?"pause":"play"));
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
        Loaded+=(_,_)=>{UpdateCenterPadding();CenterActive();scroll.Focus();};
        Closed+=(_,_)=>{closed=true;++scrollRequest;};
    }
    static bool ScrollControl(DependencyObject d)
    {
        for(var p=d;p is not null;p=p is Visual?VisualTreeHelper.GetParent(p):LogicalTreeHelper.GetParent(p))
            if(p is System.Windows.Controls.Primitives.ScrollBar)return true;
        return false;
    }
    void ManualBrowse(){if(document?.IsSynced!=true||activeIndex<0)return;manualUntil=DateTime.UtcNow.AddSeconds(6);back.Visibility=Visibility.Visible;}
    async Task Control(string action)
    {
        if(closed || coordinator.Snapshot is not { } expected)return;
        try{if(!await coordinator.Source.ControlAsync(action,expected:expected)&&!closed)LocalizedMessageBox.Show(this,UiText.T("播放器未接受此操作。"));}
        catch(Exception){if(!closed)LocalizedMessageBox.Show(this,UiText.T("播放器未接受此操作。"));}
    }
    internal void AdjustSize(double delta)
    {
        var settings=coordinator.Settings;var theme=AppThemes.Find(settings.UiTheme).Id;
        var before=DesktopLyricTypography.Get(settings,theme,true);
        var size=Math.Clamp((before.Size??48)+delta,18,96);
        if(size==(before.Size??48))return;
        DesktopLyricTypography.Set(settings,theme,true,before with{Size=size});
        coordinator.SaveDesktopLyricTypography();refresh();
    }
    internal void Sync(LyricsDocument? doc,string[] original,string[] translated,bool showChinese,int index,bool force=false)
    {
        if(closed)return;
        var settings=coordinator.Settings;string theme=AppThemes.Find(settings.UiTheme).Id;
        var profile=DesktopLyricTypography.Get(settings,theme,true);
        var snapshot=coordinator.Snapshot;
        string name=snapshot?.Track.Title??coordinator.ActiveTrack?.Title??UiText.T("沉浸歌词");
        string details=coordinator.ActiveTrack is {} track?string.Join(" · ",new[]{track.Artist,track.Album}.Where(v=>!string.IsNullOrWhiteSpace(v))):"";
        if(title.Text!=name)title.Text=name;if(artist.Text!=details)artist.Text=details;
        string playText=UiText.T(snapshot?.Status==PlayState.Playing?"暂停":"播放");
        if(!Equals(play.Content,playText))play.Content=playText;
        play.IsEnabled=snapshot is not null && (snapshot.Status==PlayState.Playing?snapshot.CanPause:snapshot.CanPlay);
        previous.IsEnabled=snapshot?.CanPrevious==true;next.IsEnabled=snapshot?.CanNext==true;
        double size=profile.Size??48;sizeLabel.Text=size.ToString("0.##");
        smaller.IsEnabled=size>18;larger.IsEnabled=size<96;
        bool same=ReferenceEquals(document,doc)&&ReferenceEquals(originals,original)&&ReferenceEquals(translations,translated)&&translationVisible==showChinese;
        bool rebuild=!same||applied!=profile||appliedTheme!=theme;
        if(rebuild)
        {
            double oldOffset=scroll.VerticalOffset;
            document=doc;originals=original;translations=translated;translationVisible=showChinese;
            applied=profile;appliedTheme=theme;activeIndex=int.MinValue;
            if(!same){manualUntil=DateTime.MinValue;back.Visibility=Visibility.Collapsed;}
            lyricRows.Clear();rows.Children.Clear();
            bool instrumental=doc?.Instrumental==true;
            bool missing=doc is null||string.IsNullOrWhiteSpace(doc.Raw);
            empty.Text=UiText.T("等待歌词");empty.Visibility=!instrumental&&missing?Visibility.Visible:Visibility.Collapsed;
            scroll.Visibility=instrumental?Visibility.Collapsed:Visibility.Visible;
            if(!instrumental&&!missing)
            {
                for(int i=0;i<original.Length;i++)
                {
                    var line=new TextBlock{Text=string.IsNullOrWhiteSpace(original[i])?" ":original[i],FontSize=size,
                        TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,LineHeight=size*1.32};
                    DesktopLyricFontRendering.Apply(line,profile,theme);
                    TextBlock? translation=null;
                    var pair=new StackPanel{Margin=new(0,0,0,Math.Max(14,size*.36))};pair.Children.Add(line);
                    if(showChinese&&doc!.IsSynced&&i<translated.Length&&!string.IsNullOrWhiteSpace(translated[i]))
                    {
                        double ts=Math.Max(12,size*.56);
                        translation=new TextBlock{Text=translated[i],FontSize=ts,LineHeight=ts*1.45,TextWrapping=TextWrapping.Wrap,
                            TextAlignment=TextAlignment.Center,Margin=new(0,5,0,0)};
                        DesktopLyricFontRendering.Apply(translation,profile,theme,translated:true);pair.Children.Add(translation);
                    }
                    rows.Children.Add(pair);lyricRows.Add((pair,line,translation));
                }
            }
            UpdateCenterPadding();
            if(same&&DateTime.UtcNow<manualUntil)scroll.ScrollToVerticalOffset(oldOffset);
            else if(!same&&index<0)scroll.ScrollToTop();
        }
        int wanted=doc?.IsSynced==true&&index>=0&&index<lyricRows.Count?index:-1;
        if(rebuild||force||wanted!=activeIndex)
        {
            int old=activeIndex;activeIndex=wanted;
            void Style(int i)
            {
                var row=lyricRows[i];bool active=wanted==i;
                ThemeManager.Bind(row.Original,TextBlock.ForegroundProperty,active||wanted<0?"TextBrush":"MutedBrush");
                row.Original.Opacity=active||wanted<0?1:ThemeManager.Current.IsDark?.66:.79;
                if(row.Translation is {} tr){ThemeManager.Bind(tr,TextBlock.ForegroundProperty,active||wanted<0?"TextBrush":"MutedBrush");tr.Opacity=active||wanted<0?1:.80;}
            }
            if(rebuild||force||old<0||wanted<0){for(int i=0;i<lyricRows.Count;i++)Style(i);}
            else {if(old<lyricRows.Count)Style(old);if(wanted!=old)Style(wanted);}
            if(wanted>=0&&DateTime.UtcNow>=manualUntil)CenterActive();
        }
        if(back.Visibility==Visibility.Visible && DateTime.UtcNow>=manualUntil)
        {back.Visibility=Visibility.Collapsed;CenterActive();}
    }
    void UpdateCenterPadding()
    {
        if(closed||!double.IsFinite(scroll.ViewportHeight)||scroll.ViewportHeight<=0)return;
        double padding=document?.IsSynced==true?Math.Max(22,scroll.ViewportHeight/2-25):16;
        if(Math.Abs(rows.Margin.Top-padding)>1){rows.Margin=new(0,padding,0,padding);if(activeIndex>=0&&DateTime.UtcNow>=manualUntil)CenterActive();}
    }
    void CenterActive()
    {
        if(closed||activeIndex<0||activeIndex>=lyricRows.Count)return;
        int request=++scrollRequest;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            if(closed||request!=scrollRequest||activeIndex<0||activeIndex>=lyricRows.Count||!IsVisible||DateTime.UtcNow<manualUntil)return;
            var row=lyricRows[activeIndex].Host;
            if(row.ActualHeight<=0||scroll.ViewportHeight<=0)return;
            var origin=row.TranslatePoint(new(0,0),scroll);
            scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset+origin.Y+row.ActualHeight/2-scroll.ViewportHeight/2,0,scroll.ScrollableHeight));
        });
    }
}
