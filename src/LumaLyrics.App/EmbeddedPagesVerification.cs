using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyEmbeddedPagesAsync(string directory,Dictionary<string,object?> checks)
    {
        foreach(var theme in AppThemes.All)
        {
            SelectUiTheme(theme.Id,false);
            SettingsClicked(this,new());
            var preferences=settingsWindow!;
            await Task.Delay(100);UpdateLayout();
            checks[$"embedded.{theme.Id}.settings"]=embeddedPageHost.IsVisible && !preferences.IsVisible && !LyricsPage.IsVisible;
            preferences.SelectOverlayTab();await Task.Delay(100);UpdateLayout();
            checks[$"embedded.{theme.Id}.appearance"]=preferences.OverlayEditor?.IsVisible==true;
            preferences.SelectLibraryTab();
            UpdateLayout();
            // The overview subscribes in Loaded, after the inner tab template is attached.
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            checks[$"embedded.{theme.Id}.library"]=preferences.Library.IsVisible && preferences.Library.IsSubscribed;
            VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,$"embedded-settings-{theme.Id}.png"),true);
            DiagnosticsClicked(this,new());await Task.Delay(100);UpdateLayout();
            checks[$"embedded.{theme.Id}.diagnostics"]=embeddedPage is DiagnosticsWindow && !embeddedPage.IsVisible && settingsWindow is null && !preferences.Library.IsSubscribed;
            VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,$"embedded-diagnostics-{theme.Id}.png"),true);
            var issues=Descendants<TextBox>(embeddedPageHost).Single(box=>AutomationProperties.GetLabeledBy(box) is TextBlock label && label.Text==UiText.T("最近错误与告警"));
            var buttons=Descendants<Button>(embeddedPageHost).ToArray();
            var recent=store.Logger.RecentIssues();
            checks[$"embedded.{theme.Id}.logView"]=issues.IsReadOnly && buttons.Any(b=>Equals(b.Content,UiText.T("打开日志目录"))) &&
                issues.Text==(recent.Count==0?UiText.T("暂无错误或告警"):string.Join(Environment.NewLine,recent.Reverse()));
            string marker=$"Synthetic diagnostics refresh {theme.Id}";
            store.Logger.Warn("Verification",marker);
            buttons.Single(b=>Equals(b.Content,UiText.T("刷新诊断"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            checks[$"embedded.{theme.Id}.logRefresh"]=issues.Text.Contains(marker,StringComparison.Ordinal);
            var scroll=embeddedPageHost.Content as ScrollViewer ?? throw new InvalidOperationException("Missing diagnostics scroll viewer");
            issues.BringIntoView();await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ContextIdle);
            Rect bounds=issues.TransformToAncestor(scroll).TransformBounds(new Rect(issues.RenderSize));
            checks[$"embedded.{theme.Id}.logBounds"]=bounds.Left>=-1 && bounds.Top>=-1 && bounds.Right<=scroll.ActualWidth+1 && bounds.Bottom<=scroll.ActualHeight+1;
            VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,$"embedded-log-{theme.Id}.png"),true);
            ShowLyricsPage();
            checks[$"embedded.{theme.Id}.return"]=LyricsPage.IsVisible && embeddedPageHost.Content is null;
        }
    }
}
