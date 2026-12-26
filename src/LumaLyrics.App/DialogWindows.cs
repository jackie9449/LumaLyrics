using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Microsoft.Win32;
namespace LumaLyrics.App;

internal static class DialogUi
{
    public static DataTemplate WrappingLabel()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding());text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);return new DataTemplate{VisualTree=text};
    }
    public static StackPanel Panel(Window window,string heading,string hint,bool embedded=false)
    {
        window.Width=650;window.Height=650;window.MinWidth=480;window.MinHeight=400;window.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ThemeManager.Bind(window,Window.BackgroundProperty,"WindowBrush");ThemeManager.Bind(window,Window.ForegroundProperty,"TextBrush");window.FontFamily=new(UiTypography.Sans);
        var p=new StackPanel{Margin=new(26)};var title=new TextBlock{Text=heading,Margin=new(0,0,0,12),TextWrapping=TextWrapping.Wrap};title.SetResourceReference(FrameworkElement.StyleProperty,"AppDialogHeadline");p.Children.Add(title);
        var hintLabel=new TextBlock{Text=hint,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,18)};ThemeManager.Bind(hintLabel,TextBlock.ForegroundProperty,"MutedBrush");p.Children.Add(hintLabel);
        var scroll=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(embedded)window.Content=scroll;else ApplicationWindowFrame.SetContent(window,scroll);return p;
    }
    public static TextBox Field(Panel p,string label,string value="") {p.Children.Add(new TextBlock{Text=label,Margin=new(0,8,0,4)});var box=new TextBox{Text=value};p.Children.Add(box);return box;}
    public static Button Button(Panel p,string label,Action clicked) {var b=new Button{Content=label,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,12,8,0)};b.Click+=(_,_)=>clicked();p.Children.Add(b);return b;}
    public static StackPanel Card(Panel parent, string? heading = null, string? description = null)
    {
        var body = new StackPanel();
        var border = new Border
        {
            Child = body, BorderThickness = new(1), Padding = new(18, 16, 18, 16), Margin = new(0, 0, 0, 14)
        };
        ThemeManager.Bind(border, Border.BackgroundProperty, "PanelBrush");
        ThemeManager.Bind(border, Border.BorderBrushProperty, "BorderBrush");
        ThemeManager.Bind(border, Border.CornerRadiusProperty, "CardRadius");
        parent.Children.Add(border);
        if (!string.IsNullOrEmpty(heading))
            AddCardHeading(body, heading, !string.IsNullOrEmpty(description));
        if (!string.IsNullOrEmpty(description))
        {
            var hint = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
            ThemeManager.Bind(hint, TextBlock.ForegroundProperty, "MutedBrush");
            body.Children.Add(hint);
        }
        return body;
    }

    public static TextBlock AddCardHeading(Panel card, string text, bool hasDescription = false)
    {
        var heading = new TextBlock
        {
            Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, hasDescription ? 4 : 10)
        };
        ThemeManager.Bind(heading, TextBlock.FontFamilyProperty, "DisplayFont");
        card.Children.Add(heading);
        return heading;
    }

    public static WrapPanel ActionRow(Panel parent)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
        parent.Children.Add(row);
        return row;
    }

    public static Button ActionButton(Panel row, string label, Action clicked, bool primary = false)
    {
        var button = Button(row, label, clicked);
        button.Margin = new(0, 0, 8, 8);
        if (primary)
            button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        return button;
    }

    public static ComboBox Choice(Panel p,string label,string[] values,string selected) {p.Children.Add(new TextBlock{Text=label,Margin=new(0,8,0,0)});var b=new ComboBox{ItemsSource=values,SelectedItem=selected};p.Children.Add(b);return b;}
    public static CheckBox Check(Panel p,string label,bool value) {var b=new CheckBox{Content=label,ContentTemplate=WrappingLabel(),HorizontalContentAlignment=HorizontalAlignment.Stretch,IsChecked=value};p.Children.Add(b);return b;}
    public static Track? ManualTrack(Window owner)
    {
        var d=new Window{Title=UiText.T("手动选歌"),Owner=owner};var p=Panel(d,UiText.T("手动选歌"),UiText.T("没有媒体会话时，可以查找或导入歌词进行静态浏览。"));
        var title=Field(p,UiText.T("歌名"));var artist=Field(p,UiText.T("歌手"));var album=Field(p,UiText.T("专辑（可留空）"));var duration=Field(p,UiText.T("时长，秒（可留空）"));Track? result=null;
        Button(p,UiText.T("确定"),()=>{if(string.IsNullOrWhiteSpace(title.Text)){MessageBox.Show(d,UiText.T("请填写歌名。"));return;}double? ms=double.TryParse(duration.Text,out var v)&&v>0?v*1000:null;result=new(title.Text.Trim(),artist.Text.Trim(),album.Text.Trim(),ms);d.DialogResult=true;});
        d.ShowDialog();return result;
    }
}
public sealed class ImportWindow : Window
{
    readonly PlaybackCoordinator coordinator;readonly Track? target;
    readonly TextBox content;readonly TextBlock preview;readonly CheckBox plain;readonly ComboBox encoding;
    string? file;
    public ImportWindow(PlaybackCoordinator coordinator,string? path)
    {
        this.coordinator=coordinator;Title=UiText.T("浮光歌词 · 导入");
        var p=DialogUi.Panel(this,UiText.T("导入歌词"),UiText.T("预览后保存到浮光歌词本地库。原始文件不会被修改。"));
        var fileCard = DialogUi.Card(p, UiText.T("文件与编码"));
        target = coordinator.ActiveTrack;
        var targetLabel = new TextBlock { Text = target is null ? UiText.T("未连接歌曲，确认时可以手动填写") : UiText.F($"绑定目标：{target.Title} · {target.Artist}"), TextWrapping = TextWrapping.Wrap };
        fileCard.Children.Add(targetLabel);
        DialogUi.ActionButton(DialogUi.ActionRow(fileCard),UiText.T("选择 LRC / TXT 文件"),()=>{var d=new OpenFileDialog{Filter=UiText.T("歌词文件|*.lrc;*.txt"),CheckFileExists=true};if(d.ShowDialog(this)==true)Read(d.FileName);});
        encoding=DialogUi.Choice(fileCard,UiText.T("文件编码（乱码时切换）"),["UTF-8 / BOM","GB18030","Big5"],"UTF-8 / BOM");
        plain=DialogUi.Check(fileCard,UiText.T("作为静态 TXT 显示"),false);

        var lyricsCard = DialogUi.Card(p, UiText.T("歌词内容与解析预览"));
        content=new TextBox{AcceptsReturn=true,AcceptsTab=true,Height=220,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap,MaxLength=2*1024*1024};
        lyricsCard.Children.Add(content);
        preview = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
        ThemeManager.Bind(preview, TextBlock.ForegroundProperty, "MutedBrush");
        lyricsCard.Children.Add(preview);
        var actions = DialogUi.ActionRow(p);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        DialogUi.ActionButton(actions, UiText.T("确认导入并绑定"), Confirm, primary: true);
        content.TextChanged+=(_,_)=>Preview();plain.Checked+=(_,_)=>Preview();plain.Unchecked+=(_,_)=>Preview();encoding.SelectionChanged+=(_,_)=>{if(file is not null)Read(file);};
        if(path is not null)Read(path);
    }
    void Read(string path)
    {
        try
        {
            if(!new[]{".lrc",".txt"}.Contains(Path.GetExtension(path).ToLowerInvariant()))throw new InvalidDataException(UiText.T("请选择 .lrc 或 .txt 文件。"));
            if(new FileInfo(path).Length>2*1024*1024)throw new InvalidDataException(UiText.T("文件不能大于 2 MB。"));
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var enc=encoding.SelectedIndex switch{1=>Encoding.GetEncoding("GB18030",EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback),2=>Encoding.GetEncoding("big5",EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback),_=>new UTF8Encoding(false,true)};
            file=path; using var reader=new StreamReader(path,enc,true);content.Text=reader.ReadToEnd();plain.IsChecked=Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase);Preview();
        }
        catch(Exception ex) when(ex is IOException or DecoderFallbackException or InvalidDataException){content.Clear();MessageBox.Show(this,ex is DecoderFallbackException?UiText.T("UTF-8 解码失败，请选择 GB18030 或 Big5 后重试。"):UiText.Status(ex.Message),UiText.T("歌词导入"));}
    }
    void Preview()
    {
        try {var doc=new LrcParser().Parse(content.Text,plain.IsChecked==true);preview.Text=UiText.F($"{(doc.IsSynced?UiText.T("同步 LRC"):UiText.T("静态歌词"))} · {doc.Groups.Count} 个时间点 · 文件偏移 {doc.FileOffsetMs/1000:+0.0;-0.0;0.0} 秒（正值延后）\n")+string.Join("\n",doc.Warnings.Take(8).Select(UiText.Status));}
        catch(Exception ex){preview.Text=UiText.Status(ex.Message);}
    }
    void Confirm()
    {
        if(string.IsNullOrWhiteSpace(content.Text)){MessageBox.Show(this,UiText.T("请粘贴歌词或选择文件。"));return;}
        var t=target ?? DialogUi.ManualTrack(this);if(t is null)return;
        if(coordinator.Snapshot is not null && coordinator.ActiveTrack?.Fingerprint!=t.Fingerprint) {MessageBox.Show(this,UiText.T("播放歌曲已改变，请重新打开导入窗口确认目标。"));return;}
        try{coordinator.Import(t,content.Text,file is null?"手动粘贴":"本地导入",plain.IsChecked==true);DialogResult=true;}catch(Exception ex){MessageBox.Show(this,UiText.Status(ex.Message));}
    }
}
public sealed class CandidateWindow : Window
{
    readonly PlaybackCoordinator coordinator;Track? target,searchQuery;readonly PlaybackSnapshot? playbackTarget;
    readonly LibraryPreparationTarget? libraryTarget;
    AlbumOriginalExpectation? albumExpectation;
    readonly ComboBox filter;readonly Button album;
    readonly ListBox list;readonly TextBox preview;readonly TextBlock status,targetLabel;readonly Button choose;
    readonly CancellationTokenSource searchLifetime=new();CancellationTokenSource? activeSearch;long searchVersion;bool searching,closed;
    public CandidateWindow(PlaybackCoordinator coordinator)
        : this(coordinator,owner=>LyricsSearchWindow.Prompt(owner,((CandidateWindow)owner).searchQuery),(owner,message)=>MessageBox.Show(owner,message)) { }
    internal CandidateWindow(PlaybackCoordinator coordinator,LibraryPreparationTarget libraryTarget)
        : this(coordinator,owner=>LyricsSearchWindow.Prompt(owner,((CandidateWindow)owner).searchQuery),(owner,message)=>MessageBox.Show(owner,message),libraryTarget) { }
    internal CandidateWindow(PlaybackCoordinator coordinator,Func<Window,Track?> manualTrack,Action<Window,string> notify,LibraryPreparationTarget? libraryTarget=null)
    {
        this.coordinator=coordinator;this.libraryTarget=libraryTarget;
        target=libraryTarget?.Track??coordinator.ActiveTrack;searchQuery=target;playbackTarget=coordinator.Snapshot;
        albumExpectation=target is null?null:coordinator.CaptureAlbumOriginalExpectation(target);
        Title=UiText.T(libraryTarget is null?"浮光歌词 · 更换歌词":"手动查词");
        var p=DialogUi.Panel(this,UiText.T("选择适合这首歌的版本"),UiText.T("手动搜索只改变搜索条件，所选歌词直接应用到绑定目标。确认后锁定绑定，自动查询不会覆盖你的选择。"));
        var searchCard = DialogUi.Card(p, UiText.T("绑定目标与搜索"));
        targetLabel=new TextBlock{Text=TargetText(),TextWrapping=TextWrapping.Wrap};searchCard.Children.Add(targetLabel);
        var refreshPreference=AlbumSourceUi.Attach(this,searchCard,coordinator,()=>target);
        filter=AlbumSourceUi.Filter(searchCard,["NetEase","QqMusic","LRCLIB","Amll"]);
        filter.SelectionChanged+=async (_,_)=>{if(searchQuery is {} query)await SearchAsync(query);};
        status=new TextBlock{TextWrapping=TextWrapping.Wrap};
        ThemeManager.Bind(status, TextBlock.ForegroundProperty, "MutedBrush");
        searchCard.Children.Add(status);
        var searchActions = DialogUi.ActionRow(searchCard);
        DialogUi.ActionButton(searchActions,UiText.T("手动填写歌名 / 歌手搜索"),async()=>
        {
            if(!coordinator.Settings.OnlineLookup){notify(this,UiText.T("请先在设置中开启联网查词。"));return;}
            var query=manualTrack(this);if(query is null || closed)return;
            searchQuery=query;
            // Provider metadata is editable; the live song's binding identity is not.
            if(libraryTarget is null && playbackTarget is null)
            {
                target=query;
                albumExpectation=coordinator.CaptureAlbumOriginalExpectation(target);
            }
            targetLabel.Text=TargetText();refreshPreference();
            await SearchAsync(query);
        });
        if(libraryTarget is null)DialogUi.ActionButton(searchActions,UiText.T("恢复自动匹配"),async()=>
        {
            if(closed || !ConfirmTarget())return;
            var version=++searchVersion;searching=true;ShowCandidates([],UiText.T("正在恢复自动匹配…"));
            await coordinator.RestoreAutoAsync();
            if(closed || version!=searchVersion)return;
            albumExpectation=target is null?null:coordinator.CaptureAlbumOriginalExpectation(target);
            searching=false;ShowCandidates(coordinator.Candidates,coordinator.LyricsStatus);
        });

        var resultsCard = DialogUi.Card(p, UiText.T("候选歌词与预览"));
        list=new ListBox{Height=200};
        var candidateText=new FrameworkElementFactory(typeof(TextBlock));candidateText.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);candidateText.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(){Converter=new CandidateTextConverter()});list.ItemTemplate=new DataTemplate{VisualTree=candidateText};
        resultsCard.Children.Add(list);
        preview=new TextBox{IsReadOnly=true,Height=130,Margin=new(0,10,0,0),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        resultsCard.Children.Add(preview);
        bool ConfirmTarget()
        {
            if(TargetIsCurrent())return true;
            notify(this,UiText.T("播放歌曲或媒体连接已改变，请重新打开更换歌词窗口确认绑定目标。"));return false;
        }
        var actions = DialogUi.ActionRow(p);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        choose=DialogUi.ActionButton(actions,UiText.T("使用所选歌词"),()=>
        {
            if(closed || searching || target is null || list.SelectedItem is not LyricsCandidate c)return;
            if(libraryTarget is {} member)
            {
                try{coordinator.SelectLibraryCandidate(member,c);}
                catch(Exception e) when(e is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
                {status.Text=UiText.Status(e.Message);return;}
            }
            else
            {
                if(!ConfirmTarget())return;
                coordinator.SelectCandidate(target,c);
            }
            DialogResult=true;
        }, primary: true);
        album=DialogUi.ActionButton(actions,UiText.T("应用到整张专辑…"),async()=>
        {
            if(closed || searching || target is not {} track || list.SelectedItem is not LyricsCandidate c ||
                !AlbumSourceInfo.TryFromLyricsCandidate(c,out var source))return;
            var mode=AlbumSourceUi.Confirm(this,track,AlbumSourceApplyMode.LyricsOnly,AlbumSourceInfo.SupportsTranslation(source),coordinator);
            if(mode==null || closed || libraryTarget==null && !ConfirmTarget())return;
            p.IsEnabled=false;
            try
            {
                var token=searchLifetime.Token;
                if(libraryTarget!=null)await coordinator.ConfirmLibraryManualTargetAsync(libraryTarget,token);
                await coordinator.ApplyManualLyricsToAlbumAsync(track,c,mode.Value,token,expected:albumExpectation);
                if(!closed)DialogResult=true;
            }
            catch(OperationCanceledException){}
            catch(Exception e){status.Text=UiText.F($"无法启动整专辑应用：{UiText.Status(e.Message)}");}
            finally{p.IsEnabled=true;}
        });
        list.SelectionChanged+=(_,_)=>
        {
            choose.IsEnabled=!searching && list.SelectedItem is LyricsCandidate;
            album.IsEnabled=choose.IsEnabled && !string.IsNullOrWhiteSpace(target?.Album) &&
                list.SelectedItem is LyricsCandidate selected && AlbumSourceInfo.TryFromLyricsCandidate(selected,out _);
            if(list.SelectedItem is LyricsCandidate c){var score=target is null?null:MatchRules.Score(target,c);var decision=target is null?null:AutomaticLyricsMatcher.Decide(target,c,list.ItemsSource as IReadOnlyList<LyricsCandidate>);preview.Text=UiText.F($"歌曲信息匹配度 {score?.Score:P0} · {UiText.Status(score?.Reason)}\n")+(decision is null?"":decision.Accepted?UiText.F($"自动检查通过：{UiText.Status(decision.Reason)}\n\n"):UiText.F($"自动未采用：{UiText.Status(decision.Reason)}\n\n"))+string.Join("\n",c.Content.Split('\n').Take(10));}
            else preview.Clear();
        };
        Closed+=(_,_)=>{closed=true;searchVersion++;searchLifetime.Cancel();searchLifetime.Dispose();};
        if(libraryTarget is null)ShowCandidates(coordinator.Candidates,coordinator.LyricsStatus);
        else
        {
            ShowCandidates([],"");
            Loaded+=async (_,_)=>await SearchAsync(libraryTarget.Track);
        }
    }
    async Task SearchAsync(Track query)
    {
        if(closed)return;
        activeSearch?.Cancel();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(searchLifetime.Token);
        activeSearch=request;
        var version=++searchVersion;searching=true;
        ShowCandidates([],"正在搜索…");
        try
        {
            var source=(filter.SelectedItem as ComboBoxItem)?.Tag as string;
            var result=libraryTarget is not null
                ?await coordinator.SearchLibraryCandidatesAsync(query,target,source,request.Token)
                :(await coordinator.LookupManualAsync(query,target,source,request.Token)??[],coordinator.LyricsStatus);
            if(closed || version!=searchVersion)return;
            searching=false;ShowCandidates(result.Item1,result.Item2);
        }
        finally{if(activeSearch==request)activeSearch=null;}
    }
    string TargetText()=>target is null?UiText.T("尚无绑定目标"):UiText.F($"绑定目标：{target.Title} · {target.Artist}\n{target.Album}");
    bool TargetIsCurrent()
    {
        if(playbackTarget is null)return coordinator.Snapshot is null && coordinator.Source.Latest is null;
        bool Same(PlaybackSnapshot current)=>current.SessionId==playbackTarget.SessionId && current.Generation==playbackTarget.Generation
            && current.Revision==playbackTarget.Revision && current.Track.Fingerprint==playbackTarget.Track.Fingerprint;
        return coordinator.Snapshot is { } current && Same(current) && (coordinator.Source.Latest is not { } latest || Same(latest));
    }
    void ShowCandidates(IReadOnlyList<LyricsCandidate> candidates,string message)
    {
        list.ItemsSource=candidates;list.SelectedItem=null;preview.Clear();album.IsEnabled=choose.IsEnabled=false;status.Text=UiText.Status(message);
    }
    sealed class CandidateTextConverter:System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)
        {
            if(value is not LyricsCandidate candidate)return "";
            string kind=candidate.Instrumental?UiText.T("纯音乐"):candidate.SyncedLyrics is not null?UiText.T("同步歌词"):UiText.T("静态歌词");
            return $"{candidate.Track.Title} · {candidate.Track.Artist}\n{candidate.Track.Album} · {candidate.Track.DurationMs/1000:0}s · {kind} · {candidate.SourceLabel}";
        }
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
    }
}
public sealed class DiagnosticsWindow : Window
{
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;
    internal DiagnosticLogPanel? FilteredLogs { get; private set; }

    public DiagnosticsWindow(PlaybackCoordinator c,SettingsStore store,string? hotkeyError,bool embedded=false)
    {
        Title=UiText.T("浮光歌词 · 诊断");var p=DialogUi.Panel(this,UiText.T("连接与诊断"),UiText.T("查看媒体时钟、歌词时间轴和本机连接状态。"),embedded);
        var mediaCard = DialogUi.Card(p, UiText.T("运行状态与媒体连接"));
        var text = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 196, FontFamily = new("Consolas, Microsoft YaHei UI"),
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        mediaCard.Children.Add(text);
        var issues = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 128, FontFamily = new("Consolas, Microsoft YaHei UI"), TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var logStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ThemeManager.Bind(logStatus, TextBlock.ForegroundProperty, "MutedBrush");
        void Refresh()
        {
            var s=c.Snapshot;text.Text=UiText.F($"系统：{Environment.OSVersion}\n来源：{s?.SessionId ?? UiText.T("等待可用播放器")}\n会话代次：{s?.Generation} / 曲目修订：{s?.Revision}\n原始位置：{s?.PositionMs} ms\n时间轴更新：{s?.TimelineUtc:O}\n插值位置：{c.Position:F0} ms\n快照年龄：{(s is null?0:System.Diagnostics.Stopwatch.GetElapsedTime(s.MonotonicTicks).TotalMilliseconds):F0} ms\n歌词偏移（文件 / 歌曲 / 全局）：{c.Document?.FileOffsetMs} / {c.Binding?.OffsetMs} / {c.Settings.GlobalOffsetMs} ms\n质量：{c.Quality}\nSeek：{s?.CanSeek}\n快捷键：{UiText.Status(hotkeyError ?? UiText.T("已注册"))}\n数据目录：{store.Root}\n歌词状态：{UiText.Status(c.LyricsStatus)}");
            var recent = store.Logger.RecentIssues();
            issues.Text = recent.Count == 0 ? UiText.T("暂无错误或告警") : string.Join(Environment.NewLine, recent.Reverse());
            FilteredLogs?.RefreshFiles();
            string fileName = Path.GetFileName(store.Logger.CurrentLogPath);
            logStatus.Text = store.Logger.VerboseEnabled
                ? UiText.F($"详细日志已开启 · {fileName}")
                : UiText.F($"详细日志已关闭 · {fileName}");
        }
        Refresh();
        mediaCard.Children.Add(new PlayerSessionsPanel(c));
        var mediaActions = DialogUi.ActionRow(mediaCard);
        DialogUi.ActionButton(mediaActions,UiText.T("刷新诊断"),Refresh);

        var logCard = DialogUi.Card(p, UiText.T("日志与排障"));
        var verbose = DialogUi.Check(logCard, UiText.T("记录详细调试日志（排查问题时开启）"), c.Settings.VerboseDiagnostics);
        verbose.Margin = new(0,0,0,4);
        void SetVerbose(bool enabled)
        {
            c.SetVerboseDiagnostics(enabled);
            Refresh();
        }
        verbose.Checked += (_, _) => SetVerbose(true);
        verbose.Unchecked += (_, _) => SetVerbose(false);
        logCard.Children.Add(logStatus);

        var copyStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var logActions = DialogUi.ActionRow(logCard);
        DialogUi.ActionButton(logActions, UiText.T("复制诊断摘要"), () =>
        {
            var snapshot = c.Snapshot;
            var fields = new Dictionary<string,string?>
            {
                ["PlaybackState"] = snapshot?.Status.ToString() ?? "Disconnected",
                ["CanSeek"] = snapshot?.CanSeek.ToString(),
                ["PositionQuality"] = c.Quality.ToString(),
                ["LyricsStatus"] = c.Document switch
                {
                    { Instrumental: true } => "Instrumental",
                    { IsSynced: true } => "Timed",
                    not null => "Static",
                    null when c.LyricsStatus == "正在查找歌词…" => "Searching",
                    _ => "Unavailable"
                },
                ["DataDir"] = store.Root
            };
            string summary = store.Logger.BuildSanitizedSummary(MainWindow.AppVersion, AutomaticLyricsMatcher.PolicyVersion, fields);
            try
            {
                CopyText(summary);
                copyStatus.Text = UiText.T("已复制脱敏诊断摘要");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                copyStatus.Text = UiText.T("剪贴板暂不可用，请重试。");
            }
            copyStatus.Visibility = Visibility.Visible;
        });
        DialogUi.ActionButton(logActions,UiText.T("打开日志目录"),()=>
        {
            try
            {
                var directory = Directory.CreateDirectory(store.Logger.LogDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe")
                    { UseShellExecute = true, ArgumentList = { directory.FullName } })?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                store.Logger.Warn("Diagnostics","Could not open the log directory",ex);
                Refresh();
            }
        });
        DialogUi.ActionButton(logActions,UiText.T("打开本地数据目录"),()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",store.Root){UseShellExecute=true}));
        logCard.Children.Add(copyStatus);

        var issuesCard = DialogUi.Card(p);
        var heading = DialogUi.AddCardHeading(issuesCard, UiText.T("最近错误与告警"));
        System.Windows.Automation.AutomationProperties.SetLabeledBy(issues, heading);
        issuesCard.Children.Add(issues);
        var filteredCard = DialogUi.Card(p,UiText.T("日志搜索与脱敏导出"));
        FilteredLogs = new DiagnosticLogPanel(store.Logger,value=>CopyText(value));
        filteredCard.Children.Add(FilteredLogs);
    }
}
public sealed class LibraryWindow : Window
{
    internal LibraryPanel Library {get;}
    public LibraryWindow(PlaybackCoordinator c)
    {
        // Compatibility host for existing isolated captures. User entries open Settings.
        Title=UiText.T("浮光歌词 · 资料库");Width=720;Height=760;MinWidth=480;MinHeight=400;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Library=new(c);ApplicationWindowFrame.SetContent(this,new ScrollViewer{Content=Library,Margin=new(26),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Closed+=(_,_)=>Library.Dispose();
    }
}
