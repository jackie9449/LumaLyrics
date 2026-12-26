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
            async Task<bool> FitsWhenScrolledTo(FrameworkElement control)
            {
                control.BringIntoView();
                await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ContextIdle);
                Rect bounds=control.TransformToAncestor(scroll).TransformBounds(new Rect(control.RenderSize));
                return control.IsVisible && bounds.Left>=-1 && bounds.Top>=-1 && bounds.Right<=scroll.ActualWidth+1 && bounds.Bottom<=scroll.ActualHeight+1;
            }
            var page=(DiagnosticsWindow)embeddedPage!;
            var toggle=Descendants<CheckBox>(scroll).Single(box=>Equals(box.Content,UiText.T("记录详细调试日志（排查问题时开启）")));
            var copy=buttons.Single(button=>Equals(button.Content,UiText.T("复制诊断摘要")));
            checks[$"embedded.{theme.Id}.diagnosticControlBounds"]=await FitsWhenScrolledTo(toggle) && await FitsWhenScrolledTo(copy);
            bool originalVerbose=settings.VerboseDiagnostics;
            toggle.IsChecked=true;
            string fileName=Path.GetFileName(store.Logger.CurrentLogPath);
            checks[$"embedded.{theme.Id}.verboseOn"]=settings.VerboseDiagnostics && store.Logger.VerboseEnabled &&
                Descendants<TextBlock>(scroll).Any(label=>label.Text==UiText.F($"详细日志已开启 · {fileName}"));
            toggle.IsChecked=false;
            checks[$"embedded.{theme.Id}.verboseOff"]=!settings.VerboseDiagnostics && !store.Logger.VerboseEnabled &&
                Descendants<TextBlock>(scroll).Any(label=>label.Text==UiText.F($"详细日志已关闭 · {fileName}"));
            toggle.IsChecked=originalVerbose;

            string? summary=null;
            page.CopyText=value=>summary=value;
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            checks[$"embedded.{theme.Id}.diagnosticCopy"]=summary is not null && summary.Contains(marker) &&
                summary.Contains("<DataDir>") && !summary.Contains(store.Root,StringComparison.OrdinalIgnoreCase) &&
                Descendants<TextBlock>(scroll).Any(label=>label.IsVisible && label.Text==UiText.T("已复制脱敏诊断摘要"));
            page.CopyText=_=>throw new System.Runtime.InteropServices.COMException();
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var failure=Descendants<TextBlock>(scroll).Single(label=>label.Text==UiText.T("剪贴板暂不可用，请重试。"));
            checks[$"embedded.{theme.Id}.clipboardFailure"]=await FitsWhenScrolledTo(failure);
            checks[$"embedded.{theme.Id}.logBounds"]=await FitsWhenScrolledTo(issues);
            var filtered=page.FilteredLogs??throw new InvalidOperationException("Missing diagnostic log search");
            string query=$"Synthetic filtered {theme.Id}";
            store.Logger.Info("Verification",query+" info");
            store.Logger.Warn("Verification",query+" path=X:\\private test folder\\personal.log");
            store.Logger.Warn("Verification",query+" final safe line");
            filtered.MinimumLevel.SelectedIndex=(int)AppLogLevel.Warn+1;
            filtered.Keyword.Text=query;
            checks[$"embedded.{theme.Id}.filteredDirty"]=!filtered.CopyButton.IsEnabled && !filtered.ExportButton.IsEnabled;
            filtered.SearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string visible=filtered.Preview.Text;
            checks[$"embedded.{theme.Id}.filteredSearch"]=visible.Contains("final safe line") &&
                visible.Contains("[redacted]") && !visible.Contains("private test folder") && !visible.Contains(" info") &&
                filtered.CopyButton.IsEnabled && filtered.ExportButton.IsEnabled;
            string? copied=null,exported=null;
            page.CopyText=value=>copied=value;
            filtered.SaveText=value=>{exported=value;return true;};
            filtered.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            filtered.ExportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            checks[$"embedded.{theme.Id}.filteredExport"]=copied==visible && exported==visible;
            checks[$"embedded.{theme.Id}.filteredBounds"]=await FitsWhenScrolledTo(filtered.FileSelector) &&
                await FitsWhenScrolledTo(filtered.Keyword) && await FitsWhenScrolledTo(filtered.Preview) &&
                await FitsWhenScrolledTo(filtered.ExportButton);
            VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,$"embedded-filtered-log-{theme.Id}.png"),true);
            VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,$"embedded-log-{theme.Id}.png"),true);
            ShowLyricsPage();
            checks[$"embedded.{theme.Id}.return"]=LyricsPage.IsVisible && embeddedPageHost.Content is null;
        }
    }
}
