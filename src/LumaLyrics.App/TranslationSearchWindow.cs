using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using static LumaLyrics.Infrastructure.AlbumSourceApplyMode;

namespace LumaLyrics.App;

internal static class AlbumSourceUi
{
    static string Name(AlbumLyricSource source)=>UiText.T(AlbumSourceInfo.DisplayName(source));

    internal static string Summary(AlbumSourcePreference item) =>
        (item.LyricsSource,item.TranslationSource) switch
        {
            ({} a,{} b) when a==b=>UiText.F($"原词与译文：{Name(a)}"),
            ({} a,{} b)=>UiText.F($"原词：{Name(a)} · 译文：{Name(b)}"),
            ({} a,null)=>UiText.F($"原词：{Name(a)}"),
            (null,{} b)=>UiText.F($"译文：{Name(b)}"),
            _=>""
        };

    internal static ComboBox Filter(Panel panel,string[] sources)
    {
        panel.Children.Add(new TextBlock{Text=UiText.T("来源筛选"),Margin=new(0,6,0,4)});
        var filter=new ComboBox();
        filter.Items.Add(new ComboBoxItem{Content=UiText.T("全部来源")});
        foreach(var key in sources)
            filter.Items.Add(new ComboBoxItem{Tag=key,Content=Name(Enum.Parse<AlbumLyricSource>(key,true))});
        filter.SelectedIndex=0;
        panel.Children.Add(filter);
        return filter;
    }

    internal static async Task Clear(PlaybackCoordinator coordinator,string key,Button button)
    {
        button.IsEnabled=false;
        try{await coordinator.ClearAlbumSourcePreferenceAsync(key);}
        catch(OperationCanceledException){}
        catch(Exception e){if(button.IsLoaded)MessageBox.Show(Window.GetWindow(button),UiText.Status(e.Message));}
        finally{button.IsEnabled=true;}
    }

    internal static Grid Row(PlaybackCoordinator coordinator,AlbumSourcePreference item,bool includeAlbum)
    {
        var grid=new Grid{Margin=new(0,6,0,0)};
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var summary=(includeAlbum?$"{item.Album} · {item.Artist} · ":"")+Summary(item);
        grid.Children.Add(new TextBlock{Text=summary,ToolTip=summary,TextTrimming=TextTrimming.CharacterEllipsis,
            VerticalAlignment=VerticalAlignment.Center,FontSize=12});
        var clear=new Button{Content=UiText.T("清除"),Padding=new(8,3,8,3),Margin=new(6,0,0,0),FontSize=11};
        Grid.SetColumn(clear,1);
        clear.Click+=async (_,_)=>await Clear(coordinator,item.AlbumKey,clear);
        grid.Children.Add(clear);
        return grid;
    }

    internal static Action Attach(Window owner,Panel panel,PlaybackCoordinator coordinator,Func<Track?> target)
    {
        var host=new Border();
        panel.Children.Add(host);
        AlbumSourcePreference? shown=null;
        void Refresh()
        {
            if(!owner.Dispatcher.CheckAccess()){owner.Dispatcher.BeginInvoke(Refresh);return;}
            if(!owner.IsLoaded)return;
            coordinator.TryGetAlbumSourcePreference(target(),out var item);
            if(item==shown)return;
            shown=item;
            host.Child=item==null?null:Row(coordinator,item,false);
        }
        owner.Loaded+=(_,_)=>{coordinator.Updated+=Refresh;Refresh();};
        owner.Closed+=(_,_)=>coordinator.Updated-=Refresh;
        return Refresh;
    }

    internal static AlbumSourceApplyMode? Confirm(Window owner,Track track,AlbumSourceApplyMode single,bool both,
        PlaybackCoordinator? coordinator=null)
    {
        var dialog=new Window{Owner=owner,Title=UiText.T("应用到整张专辑")};
        var body=DialogUi.Panel(dialog,dialog.Title,UiText.T("请选择要如何将所选来源应用到整张专辑。"));
        var activeAlbum=coordinator?.AlbumApply.ActiveOrPendingAlbumName;
        var activeRunning=coordinator?.AlbumApply.IsActiveJobRunning==true;
        dialog.MinHeight=240;
        dialog.Height=activeAlbum==null?310:370;
        var card=DialogUi.Card(body,track.Album);
        if(activeAlbum!=null)
        {
            var warning=new TextBlock
            {
                Text=activeRunning
                    ? UiText.F($"已有正在运行的整专辑任务：{activeAlbum}。启动新任务将停止并替换它。")
                    : UiText.F($"已有待续跑的整专辑任务：{activeAlbum}。启动新任务将替换它。"),
                TextWrapping=TextWrapping.Wrap,
                Margin=new(0,0,0,10),
                FontSize=12
            };
            ThemeManager.Bind(warning,TextBlock.ForegroundProperty,"AccentBrush");
            card.Children.Add(warning);
        }
        var row=DialogUi.ActionRow(card);
        AlbumSourceApplyMode? result=null;
        void Select(AlbumSourceApplyMode mode)
        {
            if(activeAlbum!=null)
            {
                var confirmText=activeRunning
                    ? UiText.F($"当前已有整专辑任务「{activeAlbum}」正在运行，确定停止并替换为新任务吗？")
                    : UiText.F($"当前已有待续跑的整专辑任务「{activeAlbum}」，确定放弃并替换为新任务吗？");
                if(LocalizedMessageBox.Show(dialog,confirmText,UiText.T("覆盖整专辑任务"),
                    MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)
                    return;
            }
            result=mode;
            dialog.DialogResult=true;
        }
        DialogUi.ActionButton(row,UiText.T(single==LyricsOnly?"仅应用原词":"仅应用译文"),()=>Select(single));
        if(both)DialogUi.ActionButton(row,UiText.T("应用原词与译文"),()=>Select(LyricsAndTranslation));
        DialogUi.ActionButton(row,UiText.T("关闭"),dialog.Close);
        dialog.ShowDialog();
        return result;
    }
}

internal sealed class TranslationSearchWindow : Window
{
    readonly PlaybackCoordinator coordinator;
    readonly Track track;
    readonly LibraryPreparationTarget? target;
    readonly StackPanel body;
    readonly TextBox query,preview;
    readonly ComboBox filter;
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock previewCoverage=new(){VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12};
    readonly CheckBox onlyMissingCheck=new(){Content=UiText.T("仅看缺译"),VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,8,0),IsEnabled=false};
    readonly Button nextMissingButton=new(){Content=UiText.T("下一缺段"),Padding=new(8,3,8,3),Margin=new(0),FontSize=11,IsEnabled=false};
    readonly List<(int Start,int Length)> missingSpans=[];
    readonly ListBox same=new(),different=new();
    readonly Button use,album;
    readonly CancellationTokenSource lifetime=new();
    CancellationTokenSource? request;
    ManualTranslationSearch? search;
    object? selection;
    int missingCursor=-1;
    bool saving,closed;

    internal TranslationSearchWindow(PlaybackCoordinator coordinator,Track track,LibraryPreparationTarget? target=null)
    {
        this.coordinator=coordinator;
        this.track=track;
        this.target=target;
        Title=UiText.T("手动搜译文");
        body=DialogUi.Panel(this,Title,UiText.T("选择并应用中文译文来源，也可切换对应原词版本或应用到整张专辑。"));
        Width=740;
        Height=Math.Min(840,SystemParameters.WorkArea.Height);
        var top=DialogUi.Card(body,UiText.F($"绑定目标：{track.Title} · {track.Artist}\n{track.Album}"));
        AlbumSourceUi.Attach(this,top,coordinator,()=>track);
        var fields=new Grid();
        fields.ColumnDefinitions.Add(new());
        fields.ColumnDefinitions.Add(new(){Width=new(158)});
        fields.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        top.Children.Add(fields);
        StackPanel Field(int column)
        {
            var field=new StackPanel{Margin=new(0,0,6,0)};
            Grid.SetColumn(field,column);
            fields.Children.Add(field);
            return field;
        }
        query=DialogUi.Field(Field(0),UiText.T("关键词"),track.Title);
        filter=AlbumSourceUi.Filter(Field(1),["NetEase","Amll","QqMusic","Kugou"]);
        var actions=Field(2);
        actions.VerticalAlignment=VerticalAlignment.Bottom;
        DialogUi.ActionButton(actions,UiText.T("搜索"),async()=>await SearchAsync()).Margin=new(0);
        top.Children.Add(status);
        var results=DialogUi.Card(body);
        void Section(ListBox list,string title,ListBox other)
        {
            DialogUi.AddCardHeading(results,UiText.T(title));
            list.MaxHeight=130;
            list.MinHeight=32;
            list.Margin=new(0,0,0,8);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            results.Children.Add(list);
            list.SelectionChanged+=(_,_)=>{
                if(list.SelectedItem is not ListBoxItem item)return;
                other.SelectedIndex=-1;
                selection=item.Tag;
                PreviewSelection();
            };
        }
        Section(same,"与当前原词对应",different);
        Section(different,"原词版本不同 · 可同时切换",same);
        DialogUi.AddCardHeading(results,UiText.T("预览"));
        var previewToolbar=new DockPanel{Margin=new(0,0,0,6)};
        DockPanel.SetDock(nextMissingButton,Dock.Right);
        DockPanel.SetDock(onlyMissingCheck,Dock.Right);
        previewToolbar.Children.Add(nextMissingButton);
        previewToolbar.Children.Add(onlyMissingCheck);
        ThemeManager.Bind(previewCoverage,TextBlock.ForegroundProperty,"MutedBrush");
        previewToolbar.Children.Add(previewCoverage);
        results.Children.Add(previewToolbar);
        preview=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Height=190,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        results.Children.Add(preview);
        var row=DialogUi.ActionRow(body);
        use=DialogUi.ActionButton(row,UiText.T("使用所选译文"),async()=>await SaveAsync(false),true);
        album=DialogUi.ActionButton(row,UiText.T("应用到整张专辑…"),async()=>await SaveAsync(true));
        DialogUi.ActionButton(row,UiText.T("关闭"),Close);
        use.IsEnabled=album.IsEnabled=false;
        onlyMissingCheck.Checked+=(_,_)=>RenderPreview();
        onlyMissingCheck.Unchecked+=(_,_)=>RenderPreview();
        nextMissingButton.Click+=(_,_)=>JumpToNextMissing();
        query.KeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await SearchAsync();}};
        filter.SelectionChanged+=async (_,_)=>await SearchAsync();
        Loaded+=async (_,_)=>await SearchAsync();
        Closed+=(_,_)=>{closed=true;lifetime.Cancel();lifetime.Dispose();};
    }

    async Task SearchAsync()
    {
        if(closed || saving)return;
        request?.Cancel();
        using var current=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        request=current;
        search=null;
        selection=null;
        same.Items.Clear();
        different.Items.Clear();
        preview.Clear();
        missingSpans.Clear();
        missingCursor=-1;
        previewCoverage.Text="";
        onlyMissingCheck.IsChecked=false;
        onlyMissingCheck.IsEnabled=false;
        nextMissingButton.IsEnabled=false;
        use.IsEnabled=album.IsEnabled=false;
        status.Text=UiText.T("搜索中…");
        try
        {
            var source=(filter.SelectedItem as ComboBoxItem)?.Tag as string;
            var result=await coordinator.SearchManualTranslationsAsync(track,query.Text.Trim()==track.Title?null:query.Text,
                source==null?null:Enum.Parse<CommunityTranslationSource>(source),current.Token,target);
            if(current.IsCancellationRequested)return;
            search=result;
            void Add(ListBox list,object value,CommunityTranslationSource provider,Track song,string? reason)
            {
                var label=UiText.T(AlbumSourceInfo.DisplayName(AlbumSourceInfo.FromCommunitySource(provider)));
                var text=$"{label} · {song.Title} · {song.Artist} · {song.Album}";
                if(reason!=null)text+="\n"+UiText.Status(reason);
                list.Items.Add(new ListBoxItem{Tag=value,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap}});
            }
            foreach(var c in result.Results.Candidates)Add(same,c,c.Source,c.Track,null);
            foreach(var c in result.Targets.Keys)Add(different,c,c.Source,c.Track,result.BlockReason(c));
            status.Text="";
            if(same.HasItems)same.SelectedIndex=0;
            else if(different.HasItems)different.SelectedIndex=0;
            else status.Text=UiText.T("未找到匹配的译文候选。");
        }
        catch(OperationCanceledException){}
        catch(Exception e){if(!current.IsCancellationRequested)status.Text=UiText.Status(e.Message);}
        finally{if(request==current)request=null;}
    }

    void PreviewSelection()
    {
        missingCursor=-1;
        RenderPreview();
        if(search==null || selection==null)return;
        var pair=selection as CommunityPairedTranslationCandidate;
        var reason=pair==null?null:search.BlockReason(pair);
        use.IsEnabled=reason==null;
        album.IsEnabled=!string.IsNullOrWhiteSpace(track.Album) && (pair==null || search.BlockReason(pair,true)==null);
    }

    void RenderPreview()
    {
        missingSpans.Clear();
        if(search==null || selection==null)
        {
            preview.Clear();
            previewCoverage.Text="";
            onlyMissingCheck.IsEnabled=false;
            nextMissingButton.IsEnabled=false;
            return;
        }
        var candidate=selection as CommunityTranslationCandidate;
        var pair=selection as CommunityPairedTranslationCandidate;
        var document=pair?.OriginalDocument??search.Original;
        var translation=pair?.Translation??candidate!.Translation;
        var summary=TranslationPreviewBuilder.Build(document,translation);
        previewCoverage.Text=summary.TotalTranslatableLines==0
            ? UiText.T("当前无需要翻译的行")
            : summary.MissingLines>0
                ? UiText.F($"覆盖率 {summary.Coverage:P0}（{summary.TranslatedLines}/{summary.TotalTranslatableLines} 行 · 缺译 {summary.MissingLines} 行）")
                : UiText.F($"覆盖率 {summary.Coverage:P0}（{summary.TranslatedLines}/{summary.TotalTranslatableLines} 行 · 无缺译）");
        onlyMissingCheck.IsEnabled=summary.MissingLines>0;
        nextMissingButton.IsEnabled=summary.MissingLines>0;
        if(summary.MissingLines==0 && onlyMissingCheck.IsChecked==true)
            onlyMissingCheck.IsChecked=false;

        var builder=new System.Text.StringBuilder();
        void AppendLine(string text)
        {
            if(builder.Length>0)builder.Append('\n');
            builder.Append(text);
        }

        if(candidate?.IsPlatformMachine==true || translation.PlatformMachine)AppendLine(UiText.T("平台机翻"));
        if(candidate is {MatchedLineCount:{} matched,TotalLineCount:{} total})
            AppendLine(UiText.F($"局部对齐：{matched}/{total}"));
        if(pair!=null)AppendLine(UiText.F($"局部对齐：{pair.MatchedAnchorCount}/{pair.LocalLineCount}"));
        if((pair??candidate?.Paired)?.HasSignificantTruncation==true)AppendLine(UiText.T("显著缺段"));
        var reason=pair==null?null:search.BlockReason(pair);
        if(reason!=null)AppendLine(UiText.Status(reason));
        if(candidate!=null && search.BlockReasonForSameOriginal(candidate) is {} blocked)
        {
            if(candidate.Paired==null)AppendLine(UiText.Status(blocked));
            else if(search.BlockReason(candidate.Paired,true) is {} pairedReason)AppendLine(UiText.Status(pairedReason));
        }

        var onlyMissing=onlyMissingCheck.IsChecked==true;
        var missingTag=$"[{UiText.T("缺译")}]";
        var rows=onlyMissing
            ? summary.Rows.Where(r=>r.Kind==TranslationPreviewRowKind.Missing)
            : summary.Rows;
        foreach(var row in rows)
        {
            var stamp=$"[{TranslationPreviewBuilder.FormatTimestamp(row.StartMs)}]";
            if(row.Kind==TranslationPreviewRowKind.Missing)
            {
                if(builder.Length>0)builder.Append('\n');
                builder.Append($"{stamp} {row.OriginalText}  ");
                var tagStart=builder.Length;
                builder.Append(missingTag);
                missingSpans.Add((tagStart,missingTag.Length));
            }
            else if(row.Kind==TranslationPreviewRowKind.Translated)
            {
                AppendLine($"{stamp} {row.OriginalText}");
                AppendLine($"    {row.TranslatedText}");
            }
            else
            {
                AppendLine($"{stamp} {row.OriginalText}");
            }
        }
        preview.Text=builder.ToString();
        if(missingSpans.Count==0)missingCursor=-1;
        else if(missingCursor>=missingSpans.Count)missingCursor=0;
    }

    void JumpToNextMissing()
    {
        if(missingSpans.Count==0)
        {
            status.Text=UiText.T("当前没有缺译行。");
            return;
        }
        missingCursor=(missingCursor+1)%missingSpans.Count;
        var (start,length)=missingSpans[missingCursor];
        preview.Focus();
        preview.Select(start,length);
        var lineIndex=preview.GetLineIndexFromCharacterIndex(start);
        if(lineIndex>=0)preview.ScrollToLine(lineIndex);
    }

    async Task SaveAsync(bool wholeAlbum)
    {
        if(saving || closed || search is not {} result || selection==null)return;
        var candidate=selection as CommunityTranslationCandidate;
        var pair=selection as CommunityPairedTranslationCandidate;
        saving=true;
        try
        {
            var token=lifetime.Token;
            if(wholeAlbum)
            {
                var canLock=candidate!=null && result.BlockReasonForSameOriginal(candidate)==null;
                var alternate=pair??candidate?.Paired;
                var mode=AlbumSourceUi.Confirm(this,track,TranslationOnly,canLock ||
                    alternate!=null && result.BlockReason(alternate,true)==null,coordinator);
                if(mode==null || closed)return;
                body.IsEnabled=false;
                if(target!=null)await Task.Run(()=>LibrarySongActions.Check(coordinator.DataRoot,target),token);
                else if(coordinator.ActiveTrack!=track || coordinator.Binding?.Id!=result.Binding.Id)
                    throw new InvalidDataException(UiText.T("当前原词已变化，请重新搜索。"));
                if(pair!=null || mode==LyricsAndTranslation && !canLock)
                    await coordinator.ApplyManualPairedTranslationToAlbumAsync(result,alternate!,mode.Value,token);
                else await coordinator.ApplyManualTranslationToAlbumAsync(result,candidate!,mode==LyricsAndTranslation,token);
            }
            else
            {
                body.IsEnabled=false;
                if(pair!=null)await coordinator.ApplyManualPairedTranslationAsync(result,pair,token,target);
                else await coordinator.ApplyManualTranslationAsync(result,candidate!,token,target);
            }
            if(!closed)DialogResult=true;
        }
        catch(OperationCanceledException){}
        catch(Exception e)
        {
            status.Text=wholeAlbum?UiText.F($"无法启动整专辑应用：{UiText.Status(e.Message)}"):
                e is InvalidDataException?UiText.T("译文保存失败：当前原词或修订已变化，请重新搜索。"):UiText.Status(e.Message);
            status.BringIntoView();
        }
        finally{saving=false;body.IsEnabled=true;}
    }
}
