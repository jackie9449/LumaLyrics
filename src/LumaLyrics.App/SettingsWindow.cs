using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using LumaLyrics.Infrastructure;
using Microsoft.Win32;
namespace LumaLyrics.App;

public sealed class SettingsWindow : Window
{
    readonly TabControl tabs=new();
    readonly Dictionary<string,RadioButton> themeChoices=[];
    readonly ContentControl overlayHost=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    AppearanceEditor? overlayEditor;
    bool closingSettings;
    internal AppearanceEditor? OverlayEditor=>overlayEditor;
    readonly AppSettings settings;
    internal PersonalLibraryPanel PersonalLibrary {get;}
    internal ChineseTranslationPanel ChineseTranslations {get;}
    internal LibraryWorkspacePanel Library {get;}

    public SettingsWindow(PlaybackCoordinator coordinator,Action<string> changeApplicationTheme,bool embedded=false)
    {
        settings=coordinator.Settings;
        Title=UiText.T("浮光歌词 · 设置");Width=1120;Height=940;MinWidth=640;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new(UiTypography.Sans);
        ThemeManager.Bind(this,BackgroundProperty,"WindowBrush");ThemeManager.Bind(this,ForegroundProperty,"TextBrush");
        var root=new Grid{Margin=new(24,18,24,22)};
        if(embedded)Content=root;else ApplicationWindowFrame.SetContent(this,root);
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new());root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        Grid.SetRow(tabs,1);root.Children.Add(tabs);
        tabs.Padding=new(0,18,0,0);

        var appPanel=new StackPanel();
        appPanel.Children.Add(new InterfaceLanguagePanel(coordinator));
        var appTitle=new TextBlock{Text=UiText.T("应用界面"),Margin=new(0,0,0,8)};appTitle.SetResourceReference(StyleProperty,"AppSectionTitle");appPanel.Children.Add(appTitle);
        appPanel.Children.Add(Text(UiText.T("为主窗口和应用设置挑选一种氛围。选择后立即保存。"),12));
        appPanel.Children.Add(Text(UiText.T("不同的材质、装帧与排版。两种玻璃随封面取色，其余风格保持自己的配色。"),12));
        appPanel.Children.Add(Text(UiText.T("悬浮歌词拥有自己的外观，不会随这里的选择改变。"),12));
        var gallery=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new(-6,6,-6,0)};appPanel.Children.Add(gallery);
        gallery.SizeChanged+=(_,e)=>{int columns=e.NewSize.Width>=590?2:1;if(gallery.Columns!=columns)gallery.Columns=columns;};
        var desktopFonts=new DesktopLyricFontPanel(coordinator);
        foreach(var theme in AppThemes.All)
        {
            var card=new StackPanel();card.Children.Add(new ThemePreview(theme){Height=106,IsHitTestVisible=false});
            var copy=new DockPanel{Margin=new(2,10,2,0)};
            var name=new TextBlock{Text=UiText.T(theme.Name),FontSize=16,FontWeight=FontWeights.SemiBold};copy.Children.Add(name);
            var english=new TextBlock{Text=theme.EnglishName,FontSize=8,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};ThemeManager.Bind(english,TextBlock.ForegroundProperty,"MutedBrush");copy.Children.Add(english);card.Children.Add(copy);
            var caption=Text(UiText.T(theme.Caption),11);caption.Margin=new(2,6,2,1);caption.TextWrapping=TextWrapping.Wrap;card.Children.Add(caption);
            var option=new RadioButton{Content=card,Tag=theme.Id,GroupName="ApplicationTheme",HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new(6),Padding=new(12),IsChecked=AppThemes.Find(settings.UiTheme).Id==theme.Id};
            option.SetResourceReference(StyleProperty,"ThemeChoice");AutomationProperties.SetName(option,UiText.F($"{UiText.T(theme.Name)}应用主题"));
            option.Checked+=(_,_)=>{changeApplicationTheme(theme.Id);desktopFonts.SelectTheme(theme.Id);};
            themeChoices.Add(theme.Id,option);gallery.Children.Add(option);
        }
        appPanel.Children.Add(desktopFonts);
        tabs.Items.Add(Tab(UiText.T("应用界面"),appPanel));

        tabs.Items.Add(Tab(UiText.T("悬浮歌词"),overlayHost));
        ((ScrollViewer)((TabItem)tabs.Items[1]).Content).SizeChanged+=(_,_)=>SizeAppearanceEditor();
        ((ScrollViewer)((TabItem)tabs.Items[1]).Content).ScrollChanged+=(_,e)=>{if(e.ViewportHeightChange!=0)SizeAppearanceEditor();};
        tabs.SelectionChanged+=(_,e)=>{
            if(!ReferenceEquals(e.Source,tabs))return;
            if(tabs.SelectedIndex==1)BeginAppearanceEditing();
            else overlayEditor?.Close();
        };
        Closing+=(_,_)=>{closingSettings=true;overlayEditor?.Close();};

        var general=new StackPanel();
        general.Children.Add(new PlayerSessionsPanel(coordinator));
        general.Children.Add(Text(UiText.T("常规选项修改后，点击下方“保存常规设置”。"),12));
        var nativeOriginal=DialogUi.Check(general,UiText.T("优先获取 Apple Music 已加载的原语言歌词（本机只读）"),settings.AppleMusicOriginalLyrics);
        general.Children.Add(Text(UiText.T("先在 Apple Music 展开当前歌曲的动态歌词，再重新查词。只接收可核对的时间轴；后台不会打开原生窗口或歌词面板。已有可靠缓存与手动绑定优先保留。"),12));
        var nativeStatus=Text(UiText.Status(coordinator.AppleOriginalStatus),12);general.Children.Add(nativeStatus);
        void RefreshNativeStatus()=>nativeStatus.Text=UiText.Status(coordinator.AppleOriginalStatus);
        coordinator.Updated+=RefreshNativeStatus;Closed+=(_,_)=>coordinator.Updated-=RefreshNativeStatus;
        DialogUi.Button(general,UiText.T("重新查找当前歌曲原词"),async()=>await coordinator.LookupAsync(true));
        var online=DialogUi.Check(general,UiText.T("联网查词（原词：LRCLIB / 网易云；译文准备：网易云公开接口）"),settings.OnlineLookup);
        var prefetch=DialogUi.Check(general,UiText.T("后台预缓存 Apple Music 全部资料库（自动断点继续）"),settings.AutoPrefetchLibrary);
        var close=DialogUi.Check(general,UiText.T("关闭主窗口后继续在托盘运行"),settings.CloseToTray);
        var reduce=DialogUi.Check(general,UiText.T("减少界面动画（含歌词切换）"),settings.ReduceMotion);
        var fade=DialogUi.Check(general,UiText.T("暂停 10 秒后淡出悬浮歌词"),settings.FadeOnPause);
        general.Children.Add(new OverlayMonitorPanel(()=>Owner as MainWindow));
        var blankHideLabel=Text(UiText.T("短暂器乐段隐藏阈值"),12);blankHideLabel.Margin=new(0,4,0,4);general.Children.Add(blankHideLabel);
        var blankHide=new ComboBox{SelectedValuePath="Tag",Margin=new(0,0,0,8),MinWidth=160,HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetName(blankHide,UiText.T("短暂器乐段隐藏阈值"));
        foreach(int seconds in OverlayBlankHidePolicy.Presets)
            blankHide.Items.Add(new ComboBoxItem{Tag=seconds,Content=seconds==0?UiText.T("不隐藏"):UiText.T($"{seconds} 秒")});
        blankHide.SelectedValue=OverlayBlankHidePolicy.NormalizeSeconds(settings.OverlayBlankHideSeconds);
        if(blankHide.SelectedIndex<0)blankHide.SelectedValue=10;
        general.Children.Add(blankHide);
        var offset=DialogUi.Field(general,UiText.T("全局歌词偏移（毫秒；正数延后，负数提前）"),settings.GlobalOffsetMs.ToString());
        bool originalStartup=StartupEnabled();
        var startup=DialogUi.Check(general,UiText.T("登录 Windows 时启动（默认关闭）"),originalStartup);
        DialogUi.Button(general,UiText.T("清理查词响应缓存（保留全部个人资料）"),()=>{coordinator.ClearCache();MessageBox.Show(Owner ?? this,UiText.T("查词响应缓存已清理。个人歌词、封面、绑定与校准均已保留。"));});
        var save=DialogUi.Button(general,UiText.T("保存常规设置"),()=>{
            if(!double.TryParse(offset.Text,out var off)||!double.IsFinite(off)||Math.Abs(off)>3600000){MessageBox.Show(Owner ?? this,UiText.T("请检查歌词偏移数值。"));return;}
            // Only write the startup preference when the user actually changed it.
            try{if((startup.IsChecked==true)!=originalStartup)SetStartup(startup.IsChecked==true);}
            catch(Exception ex){MessageBox.Show(Owner ?? this,UiText.T("开机启动保存失败：")+UiText.Status(ex.Message));return;}
            settings.AppleMusicOriginalLyrics=nativeOriginal.IsChecked==true;settings.OnlineLookup=online.IsChecked==true;settings.AutoPrefetchLibrary=prefetch.IsChecked==true;
            settings.CloseToTray=close.IsChecked==true;settings.ReduceMotion=reduce.IsChecked==true;settings.FadeOnPause=fade.IsChecked==true;
            settings.OverlayBlankHideSeconds=blankHide.SelectedValue is int selectedBlank?OverlayBlankHidePolicy.NormalizeSeconds(selectedBlank):10;
            settings.GlobalOffsetMs=off;
            AppMotion.Configure(settings.ReduceMotion);coordinator.SettingsChanged();coordinator.SaveSettings();Close();
        });
        save.SetResourceReference(StyleProperty,"PrimaryButton");tabs.Items.Add(Tab(UiText.T("常规"),general));
        PersonalLibrary=new(coordinator);tabs.Items.Add(Tab(UiText.T("个人资料"),PersonalLibrary));Closed+=(_,_)=>PersonalLibrary.Cancel();
        Library=new(coordinator);ChineseTranslations=Library.Display;tabs.Items.Add(new TabItem{Header=UiText.T("资料库与歌词"),Content=Library});Closed+=(_,_)=>Library.Dispose();
        tabs.Items.Add(Tab(UiText.T("快捷键"),new HotkeySettingsPanel(coordinator,()=>Owner as MainWindow)));
        var done=new Button{Content=UiText.T("完成"),MinWidth=88,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,20,0,0),IsCancel=true};
        done.Click+=(_,_)=>Close();Grid.SetRow(done,2);root.Children.Add(done);
        Loaded+=(_,_)=>{
            var area=SystemParameters.WorkArea;
            MinWidth=Math.Min(MinWidth,area.Width);MinHeight=Math.Min(MinHeight,area.Height);
            MaxWidth=area.Width;MaxHeight=area.Height;
        };
    }

    static Brush Brush(string value)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    static TextBlock Text(string text,double size,bool accent=false)
    {
        var label=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,7)};
        ThemeManager.Bind(label,TextBlock.ForegroundProperty,accent?"AccentBrush":"MutedBrush");return label;
    }
    static TabItem Tab(string heading,UIElement content)=>new(){Header=heading,Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new(0,0,12,4)}};
    internal void BeginAppearanceEditing()
    {
        if(overlayEditor is null)CreateAppearanceEditor();
        overlayEditor?.BeginEditing();
    }
    void CreateAppearanceEditor()
    {
        if(Owner is not MainWindow main || closingSettings)return;
        var editor=overlayEditor=main.CreateAppearanceEditor();overlayHost.Content=editor;
        editor.SizeChanged+=(_,_)=>SizeAppearanceEditor();SizeAppearanceEditor();
        editor.Completed+=()=>{
            if(!ReferenceEquals(editor,overlayEditor))return;
            overlayEditor=null;overlayHost.Content=null;
            if(!closingSettings && tabs.SelectedIndex==1)CreateAppearanceEditor();
        };
    }
    void SizeAppearanceEditor()
    {
        if(overlayEditor is null)return;
        var viewport=(ScrollViewer)((TabItem)tabs.Items[1]).Content;
        overlayHost.Height=Math.Max(overlayEditor.MinHeight,viewport.ViewportHeight>0?viewport.ViewportHeight:viewport.ActualHeight-4);
    }
    internal void SelectApplicationTheme(string id)=>themeChoices[AppThemes.Find(id).Id].IsChecked=true;
    internal void SelectApplicationTab()=>tabs.SelectedIndex=0;
    internal void SelectGeneralTab()=>tabs.SelectedIndex=2;
    internal void SelectShortcutsTab()=>tabs.SelectedIndex=5;
    internal void SelectOverlayTab()=>tabs.SelectedIndex=1;
    internal void SelectPersonalTab()=>tabs.SelectedIndex=3;
    internal void SelectTranslationTab(){tabs.SelectedIndex=4;Library.Select(3);}
    internal void SelectLibraryTab(){tabs.SelectedIndex=4;Library.Select(0);}
    internal void SelectLibrarySongs(){tabs.SelectedIndex=4;Library.Select(1);}
    internal void SelectLibraryTasks(){tabs.SelectedIndex=4;Library.Select(2);}
    static bool StartupEnabled(){using var key=Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");return key?.GetValue("LumaLyrics") is not null;}
    static void SetStartup(bool enabled){using var key=Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");if(enabled)key.SetValue("LumaLyrics","\""+System.IO.Path.Combine(AppContext.BaseDirectory,"LumaLyrics.exe")+"\"");else key.DeleteValue("LumaLyrics",false);}
}
