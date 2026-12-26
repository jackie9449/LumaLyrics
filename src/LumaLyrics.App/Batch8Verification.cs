using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyBatch8Async(string directory,Dictionary<string,object?> checks)
    {
        var track=new Track("Own B8 track","Own artist","Own album",24000);
        const string raw="[00:01]A quiet light by the window\n[00:04]Clouds drift through the morning\n[00:08]A small path leads to the hill\n[00:12]We watch the sky turn blue\n[00:16]A quiet afternoon begins";
        const string zh="[00:01]窗边的微光\n[00:04]清晨云朵缓缓飘过\n[00:08]小路通向山坡\n[00:12]我们看着天空变蓝\n[00:16]安静的午后开始";
        string oldTheme=settings.UiTheme,oldScript=settings.ChineseScript;
        bool oldTranslation=settings.ShowChineseTranslation;double oldOffset=settings.GlobalOffsetMs;
        var oldMain=settings.DesktopMainLyricFonts;var oldImmersive=settings.DesktopImmersiveFonts;
        var oldAppearance=OverlayAppearance.From(settings);
        var oldWidth=Width;var oldHeight=Height;var oldState=WindowState;
        SettingsWindow? panelWindow=null;
        ImmersiveLyricsWindow? window=null;
        async Task Settle(){await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(90);UpdateLayout();window?.UpdateLayout();}
        void Load(Track t,string text,bool plain=false)
        {
            coordinator.SetTranslationVerificationSnapshot(null,0);coordinator.Import(t,text,"Own typography fixture",plain);coordinator.SetTranslationVerificationSnapshot(t,5000);
        }
        try
        {
            WindowState=WindowState.Normal;Width=1220;Height=820;ShowLyricsPage();settings.GlobalOffsetMs=0;
            SelectUiTheme("liquid",false);coordinator.SetChineseScript("original");coordinator.SetTranslationVisibility(true);
            var mainProfile=new DesktopLyricFontProfile{Family=LyricFontLanguages.Get("en").Fallback,FontLanguage="en",Weight="Bold",Size=28};
            var immersionProfile=mainProfile with{Weight="Normal",Size=52};
            DesktopLyricTypography.Set(settings,"liquid",false,mainProfile);
            DesktopLyricTypography.Set(settings,"liquid",true,immersionProfile);
            Load(track,raw);coordinator.ImportChineseTranslation(zh);coordinator.SaveDesktopLyricTypography();await Settle();
            var doc=coordinator.Document;var binding=coordinator.Binding;
            ImmersiveLyricsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window=immersiveWindow;
            await Settle();
            checks["batch8.openBorderlessIndependent"]=window is {IsVisible:true,WindowStyle:WindowStyle.None,WindowState:WindowState.Maximized} && !ReferenceEquals(window,this);
            if(window is null)throw new InvalidOperationException("Immersive window not instantiated.");
            checks["batch8.reusesSingleWindow"]=ReferenceEquals(window,OpenImmersiveLyrics());
            checks["batch8.activeGroupAndChinese"]=window.ActiveIndex==1&&window.OriginalBlocks.Count==5&&window.OriginalBlocks[1].Text=="Clouds drift through the morning"&&window.TranslationBlocks[1].Text=="清晨云朵缓缓飘过";
            checks["batch8.independentTypography"]=lyricBlocks[0].FontWeight==FontWeights.Bold&&window.OriginalBlocks[0].FontWeight==FontWeights.Normal&&window.OriginalBlocks[0].FontSize==52&&Math.Abs(lyricBlocks[0].FontSize-Math.Clamp(28*playbackTextScale,18,96))<.1;
            checks["batch8.sameRenderer"]=lyricBlocks[0].FontFamily.Source==window.OriginalBlocks[0].FontFamily.Source;
            checks["batch8.originalAndBindingPreserved"]=ReferenceEquals(doc,coordinator.Document)&&binding==coordinator.Binding&&coordinator.Document?.Raw==raw;
            window.LargerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            checks["batch8.increaseChangesActualAndPersists"]=window.OriginalBlocks[0].FontSize==54&&store.Load().DesktopImmersiveFonts["liquid"].Size==54&&store.Load().DesktopMainLyricFonts["liquid"].Size==28;
            window.SmallerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            checks["batch8.decreaseChangesActual"]=window.OriginalBlocks[0].FontSize==52;
            coordinator.SetTranslationVerificationSnapshot(track,13000);Tick();await Settle();
            checks["batch8.activeFollowsTimeline"]=window.ActiveIndex==3 && window.LyricScroll.VerticalOffset>0;
            coordinator.SetTranslationVisibility(false);await Settle();
            checks["batch8.translationToggleShared"]=window.TranslationBlocks.Count==0 && translationBlocks.All(b=>b.Visibility==Visibility.Collapsed);
            coordinator.SetTranslationVisibility(true);await Settle();
            VisualVerification.Save(window,Path.Combine(directory,"batch8-immersive-maximized.png"));
            foreach(var t in AppThemes.All)
            {
                SelectUiTheme(t.Id,false);
                window.WindowState=WindowState.Normal;window.Width=820;window.Height=640;await Settle();
                checks["batch8.themeProfile."+t.Id]=window.OriginalBlocks.Count==5&&window.OriginalBlocks[0].FontSize==(t.Id=="liquid"?52:48)&&window.OriginalBlocks.All(b=>b.ActualWidth<=window.LyricScroll.ViewportWidth+1);
                VisualVerification.Save(window,Path.Combine(directory,$"batch8-immersive-{t.Id}.png"));
            }
            SelectUiTheme("liquid",false);await Settle();
            checks["batch8.themeRoundtrip"]=window.OriginalBlocks[0].FontSize==52&&lyricBlocks[0].FontWeight==FontWeights.Bold;
            window.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),Environment.TickCount,System.Windows.Input.Key.Escape){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            window=null;await Settle();
            checks["batch8.closePreservesMainAndOverlay"]=immersiveWindow is null&&ReferenceEquals(doc,coordinator.Document)&&coordinator.Binding==binding&&OverlayAppearance.From(settings)==oldAppearance;
            // Use actual settings editor, copy snapshot from main liquid to immersive paper.
            panelWindow=new SettingsWindow(coordinator,id=>SelectUiTheme(id,false)){Owner=this,Width=820,Height=640};
            panelWindow.Show();panelWindow.SelectApplicationTab();await Settle();
            var panel=Descendants<DesktopLyricFontPanel>(panelWindow).Single();
            panel.SelectTheme("paper");panel.SurfacePicker.SelectedValue="immersive";
            panel.CopyPicker.SelectedIndex=0;panel.CopySelected();await Settle();
            checks["batch8.copySelectionReadable"]=panel.CopyPicker.SelectedItem?.ToString()==UiText.T("主窗口歌词")+" · "+UiText.T(AppThemes.Find("liquid").Name);
            var copied=DesktopLyricTypography.Get(settings,"paper",true);
            checks["batch8.copyIndependentSettings"]=copied==mainProfile.Normalize()&&DesktopLyricTypography.Get(settings,"liquid",false)==mainProfile.Normalize();
            DesktopLyricTypography.Set(settings,"liquid",false,mainProfile with{Size=32});coordinator.SaveDesktopLyricTypography();
            checks["batch8.copiedValueDetached"]=DesktopLyricTypography.Get(settings,"paper",true)==copied;
            panel.SizeField.Text="62";
            Descendants<Button>(panel).Single(b=>Equals(b.Content,UiText.T("保存字号"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
            checks["batch8.settingsSizeIndependent"]=DesktopLyricTypography.Get(settings,"paper",true).Size==62&&DesktopLyricTypography.Get(settings,"liquid",false).Size==32&&DesktopLyricTypography.Get(settings,"liquid",true).Size==52;
            panel.BringIntoView();await Settle();VisualVerification.Save(panelWindow,Path.Combine(directory,"batch8-typography-settings.png"));
            panel.Preview.BringIntoView();await Settle();VisualVerification.Save(panelWindow,Path.Combine(directory,"batch8-typography-settings-copy.png"));
            // Copy the active overlay's exact language mapping, then change the overlay source back.
            var overlayFont=oldAppearance with{Font=LyricFontLanguages.Get("en").Fallback,FontLanguage="en",
                LanguageFonts=new LanguageFontPreferences().Set("ja",LyricFontLanguages.Get("ja").Fallback),Weight="Bold",FontSize=58};
            overlayFont.Apply(settings);
            panel.SelectTheme("liquid");panel.SurfacePicker.SelectedValue="immersive";
            int overlayIndex=OverlayThemes.All.ToList().FindIndex(t=>t.Name==overlayFont.Preset);
            panel.CopyPicker.SelectedIndex=AppThemes.All.Count*2+overlayIndex;
            Descendants<Button>(panel).Single(b=>Equals(b.Content,UiText.T("复制字体设置"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var overlayCopy=DesktopLyricTypography.Get(settings,"liquid",true);
            oldAppearance.Apply(settings);
            checks["batch8.overlayCopyDetached"]=overlayCopy==DesktopLyricFontProfile.FromOverlay(overlayFont)&&DesktopLyricTypography.Get(settings,"liquid",true)==overlayCopy&&OverlayAppearance.From(settings)==oldAppearance;
            panelWindow.Close();panelWindow=null;
            window=OpenImmersiveLyrics();await Settle();
            string copiedFamily=window.OriginalBlocks[0].FontFamily.Source;double copiedSize=window.OriginalBlocks[0].FontSize;
            var copiedWeight=window.OriginalBlocks[0].FontWeight;
            DesktopLyricTypography.Set(settings,"liquid",true,DesktopLyricFontProfile.FromOverlay(overlayFont));coordinator.SaveDesktopLyricTypography();await Settle();
            checks["batch8.copiedOverlayEqualsManualRender"]=window.OriginalBlocks[0].FontFamily.Source==copiedFamily&&window.OriginalBlocks[0].FontSize==copiedSize&&copiedSize==58&&window.OriginalBlocks[0].FontWeight==copiedWeight&&copiedWeight==FontWeights.Bold;
            window.Close();window=null;
            var plain=track with{Title="Own B8 static"};Load(plain,"Own static first\nOwn static second",true);
            window=OpenImmersiveLyrics();await Settle();
            checks["batch8.staticReadable"]=window.ActiveIndex==-1&&window.OriginalBlocks.Count==2&&window.OriginalBlocks.All(b=>b.Opacity==1);
            coordinator.SelectCandidate(plain,new(70001,plain,null,null,true));await Settle();
            checks["batch8.instrumentalBlank"]=window.IsInstrumentalBlank;
            Load(track,raw);await Settle();
            checks["batch8.vocalRestored"]=window.OriginalBlocks.Count==5&&window.ActiveIndex==1;
            // Size bounds: actual render and saved settings are clamped, never disabled in the valid range.
            DesktopLyricTypography.Set(settings,"liquid",true,immersionProfile with{Size=96});coordinator.SaveDesktopLyricTypography();await Settle();
            checks["batch8.upperLimit"]=!window.LargerButton.IsEnabled&&window.OriginalBlocks[0].FontSize==96;
            DesktopLyricTypography.Set(settings,"liquid",true,immersionProfile with{Size=18});coordinator.SaveDesktopLyricTypography();await Settle();
            checks["batch8.lowerLimit"]=!window.SmallerButton.IsEnabled&&window.OriginalBlocks[0].FontSize==18;
        }
        finally
        {
            panelWindow?.Close();window?.Close();coordinator.SetTranslationVerificationSnapshot(null,0);
            settings.DesktopMainLyricFonts=oldMain;settings.DesktopImmersiveFonts=oldImmersive;
            settings.GlobalOffsetMs=oldOffset;coordinator.SetChineseScript(oldScript);coordinator.SetTranslationVisibility(oldTranslation);
            SelectUiTheme(oldTheme,false);coordinator.SaveDesktopLyricTypography();WindowState=WindowState.Normal;Width=oldWidth;Height=oldHeight;WindowState=oldState;
        }
    }
}
