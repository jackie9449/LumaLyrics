using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

// A separate editor per surface/theme; only font fields are copied, never an overlay profile or live link.
internal sealed class DesktopLyricFontPanel:StackPanel
{
    readonly PlaybackCoordinator coordinator;
    readonly AppSettings settings;
    readonly ComboBox theme=new(){SelectedValuePath="Tag",Margin=new(0,0,0,8)},surface=new(){SelectedValuePath="Tag",Margin=new(0,0,0,8)},
        weight=new(){SelectedValuePath="Tag",Margin=new(0,0,0,8)},copySource=new(){DisplayMemberPath="Label",Margin=new(0,0,0,8)};
    readonly CheckBox custom=new(){Margin=new(0,4,0,8)};
    readonly TextBox size=new(){Margin=new(0,0,0,8)};
    readonly ContentControl languageHost=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly TextBlock preview=new(){Text="A quiet morning · 安静的清晨",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,12)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,8)};
    LanguageFontEditor? editor;
    bool syncing;
    string? previewLanguage;
    sealed record CopyChoice(string Surface,string Id,string Label){public override string ToString()=>Label;}
    string Theme=>theme.SelectedValue as string??AppThemes.Find(settings.UiTheme).Id;
    bool Immersive=>Equals(surface.SelectedValue,"immersive");
    DesktopLyricFontProfile Current=>DesktopLyricTypography.Get(settings,Theme,Immersive);
    internal ComboBox ThemePicker=>theme;
    internal ComboBox SurfacePicker=>surface;
    internal ComboBox WeightPicker=>weight;
    internal CheckBox CustomPicker=>custom;
    internal TextBox SizeField=>size;
    internal ComboBox CopyPicker=>copySource;
    internal TextBlock Preview=>preview;
    internal DesktopLyricFontPanel(PlaybackCoordinator coordinator)
    {
        this.coordinator=coordinator;settings=coordinator.Settings;
        Margin=new(0,16,0,0);
        Children.Add(LibraryWorkspaceUi.Heading(UiText.T("主窗口与沉浸歌词字体"),UiText.T("分别保存每套主题的字体；复制为独立设置，不会跟随来源变化。")));
        void Label(string text,Control control)
        {
            Children.Add(LibraryWorkspaceUi.Text(UiText.T(text),12));Children.Add(control);
            AutomationProperties.SetName(control,UiText.T(text));
        }
        foreach(var t in AppThemes.All)theme.Items.Add(new ComboBoxItem{Tag=t.Id,Content=UiText.T(t.Name)});
        surface.Items.Add(new ComboBoxItem{Tag="main",Content=UiText.T("主窗口歌词")});
        surface.Items.Add(new ComboBoxItem{Tag="immersive",Content=UiText.T("沉浸歌词")});
        Label("配置主题",theme);Label("配置歌词界面",surface);
        custom.Content=UiText.T("自定义语言字体");Children.Add(custom);Children.Add(languageHost);
        foreach(var (key,label) in new[]{("default","主题默认"),("Light","细体"),("Normal","常规"),("Medium","中等字重"),("SemiBold","半粗体"),("Bold","粗体"),("Black","特粗体")})
            weight.Items.Add(new ComboBoxItem{Tag=key,Content=UiText.T(label)});
        Label("字体字重",weight);
        Label("歌词字号（18–96，留空跟随主题）",size);
        var sizeActions=new WrapPanel();Children.Add(sizeActions);LibraryWorkspaceUi.Button(sizeActions,UiText.T("保存字号"),()=>SaveSize(),true);
        LibraryWorkspaceUi.Button(sizeActions,UiText.T("重置当前字体配置"),()=>Save(new(),true));
        size.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){SaveSize();e.Handled=true;}};
        var sourceChoices=new List<CopyChoice>();
        foreach(var t in AppThemes.All)
        {
            sourceChoices.Add(new("main",t.Id,UiText.T("主窗口歌词")+" · "+UiText.T(t.Name)));
            sourceChoices.Add(new("immersive",t.Id,UiText.T("沉浸歌词")+" · "+UiText.T(t.Name)));
        }
        foreach(var t in OverlayThemes.All)
            sourceChoices.Add(new("overlay",t.Name,UiText.T("悬浮歌词")+" · "+UiText.T(t.Name)));
        copySource.ItemsSource=sourceChoices;copySource.SelectedIndex=0;
        Label("从字体配置复制",copySource);
        LibraryWorkspaceUi.Button(this,UiText.T("复制字体设置"),()=>CopySelected());
        ThemeManager.Bind(preview,TextBlock.ForegroundProperty,"TextBrush");ThemeManager.Bind(status,TextBlock.ForegroundProperty,"MutedBrush");Children.Add(preview);Children.Add(status);
        theme.SelectedValue=AppThemes.Find(settings.UiTheme).Id;surface.SelectedValue="main";
        theme.SelectionChanged+=(_,_)=>{if(!syncing)Sync();};surface.SelectionChanged+=(_,_)=>{if(!syncing)Sync();};
        custom.Checked+=(_,_)=>{if(syncing)return;string tag=LyricFontLanguages.SystemLanguage;Save(Current with{Family=LyricFontLanguages.Get(tag).Fallback,FontLanguage=tag,ThemeFontId=null},true);};
        custom.Unchecked+=(_,_)=>{if(!syncing)Save(Current with{Family=null,FontLanguage=null,Languages=new(),ThemeFontId=null},true);};
        weight.SelectionChanged+=(_,_)=>{if(!syncing&&weight.SelectedValue is string w)Save(Current with{Weight=w=="default"?null:w},false);};
        Unloaded+=(_,_)=>editor?.EndPreview();Sync();
    }
    internal void SelectTheme(string id){theme.SelectedValue=AppThemes.Find(id).Id;}
    void EnsureEditor()
    {
        if(editor is not null)return;
        editor=new();languageHost.Content=editor;
        editor.Changed+=appearance=>{if(!syncing)Save(Current with{Family=appearance.Font,FontLanguage=appearance.FontLanguage,Languages=appearance.LanguageFonts,ThemeFontId=null},false);};
        editor.PreviewLanguageChanged+=language=>{if(!syncing){previewLanguage=language;ShowPreview(Current);}};
        editor.PreviewChanged+=appearance=>{if(!syncing)ShowPreview(appearance is null?Current:Current with{Family=appearance.Font,FontLanguage=appearance.FontLanguage,Languages=appearance.LanguageFonts});};
    }
    void Sync()
    {
        syncing=true;editor?.EndPreview();
        try
        {
            var profile=Current;previewLanguage=profile.Family is null?null:profile.FontLanguage;custom.IsChecked=profile.Family is not null;
            languageHost.Visibility=custom.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            if(custom.IsChecked==true){EnsureEditor();editor!.Sync(profile.FontAppearance(LyricFontLanguages.SystemLanguage));}
            weight.SelectedValue=profile.Weight??"default";size.Text=profile.Size?.ToString("0.##",CultureInfo.CurrentCulture)??"";
            status.Text=profile.Family is null&&profile.ThemeFontId is {} copied?UiText.F($"使用已复制的 {UiText.T(AppThemes.Find(copied).Name)} 主题默认字体。"):"";
            ShowPreview(profile);
        }
        finally{syncing=false;}
    }
    void ShowPreview(DesktopLyricFontProfile profile)
    {
        string? language=profile.Family is null?null:previewLanguage??profile.FontLanguage;
        preview.Text=language is null?"A quiet morning · 安静的清晨":LyricFontLanguages.Get(language).Sample;
        DesktopLyricFontRendering.Apply(preview,profile,Theme,languageOverride:language);preview.FontSize=Math.Clamp(profile.Size??(Immersive?48:34),18,96);
    }
    bool Save(DesktopLyricFontProfile profile,bool sync)
    {
        string t=Theme;bool immersive=Immersive;var before=Current;
        DesktopLyricTypography.Set(settings,t,immersive,profile);
        try{coordinator.SaveDesktopLyricTypography();}
        catch(Exception){DesktopLyricTypography.Set(settings,t,immersive,before);Sync();status.Text=UiText.T("未能保存字体设置，已恢复之前的配置。");return false;}
        if(sync)Sync();else ShowPreview(Current);
        return true;
    }
    void SaveSize()
    {
        string text=size.Text.Trim();
        if(text.Length==0){Save(Current with{Size=null},true);return;}
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out double number)||!double.IsFinite(number)||number<18||number>96)
        {status.Text=UiText.T("请输入 18–96 之间的字号。");return;}
        Save(Current with{Size=number},true);
    }
    internal void CopySelected()
    {
        if(copySource.SelectedItem is not CopyChoice source)return;
        DesktopLyricFontProfile profile;
        if(source.Surface=="overlay")
        {
            var current=OverlayAppearance.From(settings);
            var appearance=source.Id==current.Preset?current:settings.OverlayThemeProfiles?.GetValueOrDefault(source.Id)??current;
            profile=DesktopLyricFontProfile.FromOverlay(appearance);
        }
        else
        {
            bool mode=source.Surface=="immersive";
            var from=DesktopLyricTypography.Get(settings,source.Id,mode);
            profile=DesktopLyricTypography.Copy(from,source.Id,DesktopLyricFontRendering.DefaultWeight(from.ThemeFontId??source.Id),mode?48:34);
        }
        if(Save(profile,true))status.Text=UiText.T("字体配置已复制，之后可以单独修改。");
    }
}
