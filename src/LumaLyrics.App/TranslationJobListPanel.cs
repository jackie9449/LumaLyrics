using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Microsoft.Win32;
namespace LumaLyrics.App;

public sealed class TranslationJobListPanel:UserControl,IDisposable
{
    readonly PlaybackCoordinator coordinator;
    readonly WorkspaceSongList songs=new(){SelectionMode=SelectionMode.Extended,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly TextBox search=new(){MinWidth=100};
    readonly ComboBox filter=new(){ItemsSource=new[]{UiText.T("全部"),UiText.T("缺动态原词"),UiText.T("缺中文译文"),UiText.T("部分译文"),UiText.T("原词已更新"),UiText.T("有中文译文"),UiText.T("仅有静态歌词")},SelectedIndex=0,MinWidth=120};
    readonly Popup precisePopup=new(){Placement=PlacementMode.Bottom,StaysOpen=true,AllowsTransparency=true};
    readonly Button preciseButton=new(){MinWidth=83,Margin=new(6,0,0,0),Padding=new(8,4,8,4)};
    readonly StackPanel preciseContent=new(){Width=210};
    readonly ComboBox originalFilter=Choice("全部原词状态","缺原词","原词待确认","手动静态原词","动态原词","纯音乐","静态歌词"),
        chineseFilter=Choice("全部译文状态","需动态原词","无需中文","缺中文译文","部分译文","中文完整","原词已更新"),
        coverFilter=Choice("全部封面状态","封面缺失","封面可用","封面高清","封面不可读"),
        retryFilter=Choice("全部冷却状态","冷却中","无冷却");
    static ComboBox Choice(params string[] keys)=>new(){ItemsSource=keys.Select(UiText.T).ToArray(),SelectedIndex=0,MinWidth=100,Margin=new(0,0,6,4)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap},detail=new(){TextWrapping=TextWrapping.Wrap};
    readonly CheckBox prefer,artwork;readonly HashSet<LibrarySongKey> selection=new(LibrarySongKey.Comparer);
    readonly System.Windows.Threading.DispatcherTimer searchDelay=new(){Interval=TimeSpan.FromMilliseconds(160)};
    readonly System.Windows.Threading.DispatcherTimer retryClock=new(){Interval=TimeSpan.FromSeconds(30)};
    readonly CancellationTokenSource stop=new();CancellationTokenSource? reading;long version;bool loading,disposed;
    LibraryManagedSong[] rows=[];LibraryWorkspaceSearchIndex? searchIndex;string? entry,lastRevision;bool lastBusy,manualLookupOpen;
    long lastResultsRevision;
    internal ListBox SongList=>songs;
    internal ComboBox QuickFilter=>filter;
    internal ComboBox OriginalFilter=>originalFilter;
    internal ComboBox ChineseFilter=>chineseFilter;
    internal ComboBox CoverFilter=>coverFilter;
    internal ComboBox RetryFilter=>retryFilter;
    internal Popup PrecisePopup=>precisePopup;
    internal Button PreciseButton=>preciseButton;
    internal StackPanel PreciseContent=>preciseContent;
    internal IReadOnlyList<LibraryManagedSong> SelectedSongs=>rows.Where(r=>selection.Contains(Key(r))).ToArray();
    internal CheckBox PreferExisting=>prefer;
    internal Func<int,bool> ConfirmRegeneration {get;set;}
    internal string StatusText=>status.Text;
    static LibrarySongKey Key(LibraryManagedSong row)=>row.Key;
    public TranslationJobListPanel(PlaybackCoordinator coordinator)
    {
        this.coordinator=coordinator;ConfirmRegeneration=count=>MessageBox.Show(Window.GetWindow(this),UiText.F($"将为所选 {count} 首重新生成本地翻译任务。现有译文继续使用，新译文通过校验后才替换，旧版保留。"),UiText.T("重新生成翻译任务"),MessageBoxButton.OKCancel)==MessageBoxResult.OK;songs.SetResourceReference(StyleProperty,typeof(ListBox));var root=new Grid();Content=root;
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){MinHeight=48});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new StackPanel();root.Children.Add(header);var heading=LibraryWorkspaceUi.Heading(UiText.T("歌曲与译文"),UiText.T("选择歌曲，一次准备原词、现有中文和本地翻译任务。"));header.Children.Add(heading);
        var actions=new WrapPanel{Margin=new(0,0,0,4)};header.Children.Add(actions);songs.ItemTemplate=LibraryWorkspaceUi.SongTemplate();
        ConfigureSongMenu();
        var menu=new ContextMenu();menu.SetResourceReference(StyleProperty,"LibraryActionMenu");menu.ItemContainerStyle=(Style)FindResource("LibraryActionMenuItem");ThemeManager.Bind(menu,Control.BackgroundProperty,"ControlBrush");ThemeManager.Bind(menu,Control.ForegroundProperty,"TextBrush");
        var options=new StackPanel();prefer=DialogUi.Check(options,UiText.T("优先查找现有来源译文"),true);artwork=DialogUi.Check(options,UiText.T("同时补封面"),false);menu.Items.Add(new MenuItem{Header=options,StaysOpenOnClick=true});
        void Action(string label,Action action){var item=new MenuItem{Header=label};item.Click+=(_,_)=>action();menu.Items.Add(item);}
        LibraryWorkspaceUi.Button(actions,UiText.T("准备所选原词与译文"),()=>_=Prepare(false,true),true);
        LibraryWorkspaceUi.Button(actions,UiText.T("直接生成本地任务"),()=>_=Prepare(false,false,false));
        var more=LibraryWorkspaceUi.Button(actions,UiText.T("更多操作…"),()=>{menu.IsOpen=true;});more.ContextMenu=menu;menu.PlacementTarget=more;
        Action(UiText.T("仅查现有中文"),()=>_=Prepare(false,true,false,false));
        Action(UiText.T("生成基础中文机翻"),()=>{try{coordinator.TranslateSelectedOffline(SelectedSongs);SetStatus(UiText.T("已启动离线机翻，可在总览查看进度或暂停。"));}catch(Exception e){SetStatus(UiText.Status(e.Message));}});
        Action(UiText.T("重新生成翻译任务…"),()=>_=Prepare(true,false,false));
        Action(UiText.T("暂停准备"),coordinator.PauseWorkspace);
        Action(UiText.T("打开批量入口 MD"),()=>Open(entry));
        Action(UiText.T("复制任务路径"),()=>{if(entry is not null)Clipboard.SetText(entry);});
        Action(UiText.T("刷新 / 接收结果"),()=>_=RefreshLibrary());
        Action(UiText.T("导入所选歌曲中文 LRC…"),()=>_=Import());
        Action(UiText.T("恢复所选歌曲上一版"),()=>_=Restore());
        Action(UiText.T("采用所选歌曲部分稿…"),()=>_=Approve());
        Action(UiText.T("取消所选歌曲任务"),()=>_=CancelSelected());
        var filterStack=new StackPanel{Margin=new(0,0,0,4)};Grid.SetRow(filterStack,1);root.Children.Add(filterStack);
        var filters=new DockPanel{Margin=new(0,0,0,4)};filterStack.Children.Add(filters);
        preciseButton.Content=UiText.T("精细筛选");preciseButton.Click+=(_,_)=>precisePopup.IsOpen=!precisePopup.IsOpen;
        AutomationProperties.SetName(preciseButton,UiText.T("精细筛选"));
        DockPanel.SetDock(preciseButton,Dock.Right);filters.Children.Add(preciseButton);
        DockPanel.SetDock(filter,Dock.Right);filter.Margin=new(8,0,0,0);filters.Children.Add(filter);var searchHost=new Grid();searchHost.Children.Add(search);var searchHint=LibraryWorkspaceUi.Text(UiText.T("搜索歌名、歌手或专辑"),11);searchHint.Margin=new(14,0,12,0);searchHint.TextWrapping=TextWrapping.NoWrap;searchHint.TextTrimming=TextTrimming.CharacterEllipsis;searchHint.VerticalAlignment=VerticalAlignment.Center;searchHint.IsHitTestVisible=false;searchHost.Children.Add(searchHint);SearchHint.Attach(search,searchHint);filters.Children.Add(searchHost);AutomationProperties.SetName(search,UiText.T("搜索资料库与歌词"));
        precisePopup.PlacementTarget=preciseButton;
        var filterCard=LibraryWorkspaceUi.Card(preciseContent,12);filterCard.Margin=new(0);
        precisePopup.Child=filterCard;filterStack.Children.Add(precisePopup);
        preciseContent.Children.Add(LibraryWorkspaceUi.Text(UiText.T("精细筛选"),14,false));
        foreach(var (selector,label) in new[]{(originalFilter,"全部原词状态"),(chineseFilter,"全部译文状态"),(coverFilter,"全部封面状态"),(retryFilter,"全部冷却状态")})
        {
            AutomationProperties.SetName(selector,UiText.T(label));preciseContent.Children.Add(selector);
            selector.SelectionChanged+=(_,_)=>{searchDelay.Stop();ApplyFilter();RefreshPreciseLabel();};
        }
        var preciseTools=new WrapPanel();preciseContent.Children.Add(preciseTools);
        LibraryWorkspaceUi.Button(preciseTools,UiText.T("重置"),()=>{originalFilter.SelectedIndex=chineseFilter.SelectedIndex=coverFilter.SelectedIndex=retryFilter.SelectedIndex=0;});
        LibraryWorkspaceUi.Button(preciseTools,UiText.T("关闭"),()=>precisePopup.IsOpen=false);
        preciseContent.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){precisePopup.IsOpen=false;e.Handled=true;}};
        search.TextChanged+=(_,_)=>{searchDelay.Stop();searchDelay.Start();};searchDelay.Tick+=(_,_)=>{searchDelay.Stop();ApplyFilter();};filter.SelectionChanged+=(_,_)=>{searchDelay.Stop();ApplyFilter();};
        VirtualizingPanel.SetIsVirtualizing(songs,true);VirtualizingPanel.SetVirtualizationMode(songs,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(songs,true);ScrollViewer.SetHorizontalScrollBarVisibility(songs,ScrollBarVisibility.Disabled);AutomationProperties.SetName(songs,UiText.T("统一资料库歌曲选择"));Grid.SetRow(songs,2);root.Children.Add(songs);var empty=LibraryWorkspaceUi.Text(UiText.T("正在读取歌曲清单…"),13);empty.HorizontalAlignment=HorizontalAlignment.Center;empty.VerticalAlignment=VerticalAlignment.Center;empty.Margin=new(16);Grid.SetRow(empty,2);root.Children.Add(empty);songs.ItemContainerGenerator.ItemsChanged+=(_,_)=>empty.Visibility=songs.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        songs.SelectionChanged+=(_,e)=>{if(loading)return;foreach(LibraryManagedSong row in e.RemovedItems)selection.Remove(Key(row));foreach(LibraryManagedSong row in e.AddedItems)selection.Add(Key(row));UpdateDetail();};
        var details=new StackPanel{Margin=new(0,10,0,0)};Grid.SetRow(details,3);root.Children.Add(details);detail.FontWeight=FontWeights.Normal;detail.FontSize=11;detail.LineHeight=17;details.Children.Add(detail);
        var tools=new WrapPanel();details.Children.Add(tools);
        LibraryWorkspaceUi.Button(tools,UiText.T("全选当前筛选"),()=>{foreach(var r in songs.Items.Cast<LibraryManagedSong>())selection.Add(Key(r));ApplyFilter();});
        LibraryWorkspaceUi.Button(tools,UiText.T("清空选择"),()=>{selection.Clear();ApplyFilter();});
        var statusScroll=new ScrollViewer{Content=status,MaxHeight=64,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(statusScroll,4);status.FontWeight=FontWeights.Normal;status.FontSize=11;status.LineHeight=17;status.Margin=new(0,4,0,0);root.Children.Add(statusScroll);ThemeManager.Bind(status,TextBlock.ForegroundProperty,"MutedBrush");ThemeManager.Bind(detail,TextBlock.ForegroundProperty,"MutedBrush");
        SizeChanged+=(_,_)=>{statusScroll.MaxHeight=ActualHeight<340?32:64;detail.Visibility=ActualHeight<300?Visibility.Collapsed:Visibility.Visible;heading.Visibility=ActualHeight<340?Visibility.Collapsed:Visibility.Visible;};
        retryClock.Tick+=(_,_)=>{if(retryFilter.SelectedIndex>0)ApplyFilter();else if(selection.Count==1)UpdateDetail();};
        Loaded+=(_,_)=>{if(disposed)return;coordinator.Updated+=Updated;retryClock.Start();_=Reload(true);};Unloaded+=(_,_)=>{coordinator.Updated-=Updated;searchDelay.Stop();retryClock.Stop();precisePopup.IsOpen=false;if(!disposed)reading?.Cancel();};
    }
    void RefreshPreciseLabel()
    {
        int count=new[]{originalFilter,chineseFilter,coverFilter,retryFilter}.Count(f=>f.SelectedIndex>0);
        preciseButton.Content=count==0?UiText.T("精细筛选"):UiText.F($"精细筛选 ({count})");
    }
    static void Open(string? path){if(path is not null&&File.Exists(path))Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
    void ConfigureSongMenu()
    {
        var menu=new ContextMenu();
        menu.SetResourceReference(StyleProperty,"LibraryActionMenu");
        menu.ItemContainerStyle=(Style)FindResource("LibraryActionMenuItem");
        ThemeManager.Bind(menu,Control.BackgroundProperty,"ControlBrush");
        ThemeManager.Bind(menu,Control.ForegroundProperty,"TextBrush");
        var searchLyrics=new MenuItem{Header=UiText.T("手动查词…")};
        var searchTranslation=new MenuItem{Header=UiText.T("手动搜译文…")};
        var timeLyrics=new MenuItem{Header=UiText.T("制作动态歌词…")};
        var markInstrumental=new MenuItem{Header=UiText.T("标记为纯音乐"),Tag="MarkInstrumental"};
        var resetRetry=new MenuItem{Header=UiText.T("解除本曲查询冷却"),Tag="ResetSongRetry"};
        menu.Items.Add(searchLyrics);
        menu.Items.Add(searchTranslation);
        menu.Items.Add(timeLyrics);
        menu.Items.Add(markInstrumental);menu.Items.Add(resetRetry);
        LibraryPreparationTarget? target=null;
        LibraryPreparationTarget[] instrumentalTargets=[];
        menu.Opened+=(_,_)=>
        {
            var song=menu.PlacementTarget is ListBoxItem item?songs.ItemContainerGenerator.ItemFromContainer(item) as LibraryManagedSong:null;
            target=song?.Target;
            resetRetry.IsEnabled=song?.Status.IsCoolingDown==true && !manualLookupOpen && !coordinator.WorkspaceBusy;
            searchTranslation.IsEnabled=searchLyrics.IsEnabled=target is not null && !manualLookupOpen;
            timeLyrics.IsEnabled=searchLyrics.IsEnabled && (song!.Status.Original==LibraryOriginalState.Missing || song.Status.HasOnlyStaticLyrics);
            bool batchMode=song is not null && selection.Count>1 && selection.Contains(Key(song));
            if(batchMode)
            {
                instrumentalTargets=SelectedSongs.Where(r=>r.Status.Original!=LibraryOriginalState.Instrumental).Select(r=>r.Target).ToArray();
                markInstrumental.Header=instrumentalTargets.Length>0?UiText.F($"将所选 {instrumentalTargets.Length} 首标记为纯音乐"):UiText.T("标记为纯音乐");
                markInstrumental.IsEnabled=!manualLookupOpen && instrumentalTargets.Length>0;
            }
            else
            {
                instrumentalTargets=song is not null && song.Status.Original!=LibraryOriginalState.Instrumental?[song.Target]:[];
                markInstrumental.Header=UiText.T("标记为纯音乐");
                markInstrumental.IsEnabled=!manualLookupOpen && instrumentalTargets.Length==1;
            }
        };
        resetRetry.Click+=async (_,_) =>
        {
            if(target is not {} captured || manualLookupOpen || disposed)return;
            menu.IsOpen=false;manualLookupOpen=true;
            try
            {
                bool changed=await coordinator.ResetSongRetryAsync(captured,stop.Token);
                if(!disposed && IsLoaded){await Reload(true);SetStatus(changed?"已解除本曲查询冷却。":"本曲没有可解除的查询冷却。");}
            }
            catch(OperationCanceledException){}
            catch(Exception e){if(!disposed && IsLoaded)SetStatus(e.Message);}
            finally{manualLookupOpen=false;}
        };
        searchLyrics.Click+=async (_,_)=>await OpenSongToolAsync(false);
        searchTranslation.Click+=async (_,_)=>await OpenSongToolAsync(false,true);
        timeLyrics.Click+=async (_,_)=>await OpenSongToolAsync(true);
        markInstrumental.Click+=async (_,_)=>
        {
            if(instrumentalTargets.Length==0 || manualLookupOpen || disposed || Window.GetWindow(this) is not {} owner)return;
            var captured=instrumentalTargets;
            menu.IsOpen=false;
            try
            {
                manualLookupOpen=true;
                await coordinator.ConfirmLibraryManualTargetsAsync(captured,stop.Token);
                if(disposed || !IsLoaded)return;
                coordinator.MarkLibraryInstrumentalBatch(captured);
                await Reload(true);
            }
            catch(OperationCanceledException){}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                if(!disposed && IsLoaded)MessageBox.Show(owner,UiText.Status(e.Message),UiText.T("标记为纯音乐"));
            }
            finally{manualLookupOpen=false;}
        };
        async Task OpenSongToolAsync(bool timing,bool translation=false)
        {
            if(target is not {} captured || manualLookupOpen || disposed || Window.GetWindow(this) is not {} owner)return;
            menu.IsOpen=false;
            manualLookupOpen=true;
            try
            {
                await coordinator.ConfirmLibraryManualTargetAsync(captured,stop.Token);
                if(disposed || !IsLoaded)return;
                Window dialog=timing
                    ?new LyricTimingWindow(coordinator,captured,coordinator.ReadStaticTimingSource(captured))
                    :translation?new TranslationSearchWindow(coordinator,captured.Track,captured)
                    :new CandidateWindow(coordinator,captured);
                dialog.Owner=owner;
                if(dialog.ShowDialog()==true && !disposed)await Reload(true);
            }
            catch(OperationCanceledException){}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                if(!disposed && IsLoaded)MessageBox.Show(owner,UiText.Status(e.Message),UiText.T(timing?"制作动态歌词":translation?"手动搜译文":"手动查词"));
            }
            finally{manualLookupOpen=false;}
        }
        var style=new Style(typeof(ListBoxItem),TryFindResource(typeof(ListBoxItem)) as Style);
        style.Setters.Add(new Setter(ContextMenuProperty,menu));
        songs.ItemContainerStyle=style;
        songs.PreviewMouseRightButtonDown+=(_,e)=>
        {
            if(e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(songs,origin) is ListBoxItem)
                e.Handled=true; // Keep ListBoxItem from changing the batch selection on right-button down.
        };
    }
    void Updated()
    {
        SetStatus(coordinator.WorkspaceMessage);
        bool busy=coordinator.WorkspaceBusy;
        string stamp=coordinator.TranslationJobMessage+coordinator.OfflineMessage+coordinator.LibraryStatus+coordinator.ArtworkStatus+coordinator.Settings.LibraryPath;
        bool refreshed=lastResultsRevision!=coordinator.WorkspaceResultsRevision;
        if(refreshed || !busy && (lastBusy || lastRevision!=stamp))_=Reload(refreshed);
        lastResultsRevision=coordinator.WorkspaceResultsRevision;
        lastBusy=busy;
        lastRevision=stamp;
    }
    internal async Task Reload(bool refresh=false)
    {
        if(disposed)return;reading?.Cancel();reading?.Dispose();reading=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);var token=reading.Token;long request=++version;string? source=coordinator.Settings.LibraryPath;
        try{var snapshot=await coordinator.ReadWorkspaceAsync(token,refresh);if(token.IsCancellationRequested||request!=version||source!=coordinator.Settings.LibraryPath)return;var latest=coordinator.WorkspaceBusy?entry:await Task.Run(()=>TranslationBatchExchange.LatestEntry(coordinator.DataRoot),token);if(disposed||token.IsCancellationRequested||request!=version||source!=coordinator.Settings.LibraryPath)return;var nextRows=snapshot.Songs.Select(WithPendingLookup).ToArray();
            var nextIndex=await Task.Run(()=>new LibraryWorkspaceSearchIndex(nextRows,token),token);
            if(disposed||token.IsCancellationRequested||request!=version||source!=coordinator.Settings.LibraryPath)return;
            rows=nextRows;searchIndex=nextIndex;selection.IntersectWith(rows.Select(Key));entry=latest;ApplyFilter();SetStatus(coordinator.WorkspaceMessage+(string.IsNullOrWhiteSpace(snapshot.Message)?"":"\n"+snapshot.Message));}
        catch(OperationCanceledException){}catch(Exception e){if(!disposed&&request==version)status.Text=UiText.T("读取暂不可用，保留上次清单：")+UiText.Status(e.Message);}
    }
    LibraryManagedSong WithPendingLookup(LibraryManagedSong song)
        =>coordinator.WorkspacePendingLookup.Contains(Key(song)) && song.Status.Original is LibraryOriginalState.Missing or LibraryOriginalState.Unconfirmed or LibraryOriginalState.Static
            ?song with{Status=song.Status with{Reason="精确查询未采用，等待补查。"}}:song;
    void SetStatus(string text){string localized=UiText.Status(text);status.Text=localized.Split('\n')[0];status.ToolTip=localized;}
    void ApplyFilter()
    {
        if(songs is null)return;
        var query=new LibraryWorkspaceFilter(search.Text,filter.SelectedIndex,
            originalFilter.SelectedIndex>0?(LibraryOriginalState)(originalFilter.SelectedIndex-1):null,
            chineseFilter.SelectedIndex>0?(LibraryChineseState)(chineseFilter.SelectedIndex-1):null,
            coverFilter.SelectedIndex>0?(LibraryCoverState)(coverFilter.SelectedIndex-1):null,
            retryFilter.SelectedIndex>0?retryFilter.SelectedIndex==1:null);
        var shown=(searchIndex??=new(rows)).Find(query);
        loading=true;try{if(!songs.Items.Cast<LibraryManagedSong>().SequenceEqual(shown,ReferenceEqualityComparer.Instance))songs.ItemsSource=shown;var picked=shown.Where(r=>selection.Contains(Key(r))).ToArray();if(songs.SelectedItems.Count!=picked.Length||songs.SelectedItems.Cast<LibraryManagedSong>().Any(r=>!selection.Contains(Key(r))))songs.ApplySelection(picked);}finally{loading=false;}UpdateDetail();
    }
    void UpdateDetail(){var picked=rows.Where(r=>selection.Contains(Key(r))).ToArray();detail.Text=UiText.F($"已选 {picked.Length} 首 · 当前可见 {songs.Items.Count} 首 · 共 {rows.Length} 首")+(picked.Length==1?$"\n{picked[0].Track.Title} · {UiText.Status(picked[0].Status.OriginalLabel)} · {UiText.Status(picked[0].Status.ChineseLabel)}"+(string.IsNullOrWhiteSpace(picked[0].Status.Reason)?"":"\n"+UiText.Status(picked[0].Status.Reason))+(picked[0].Status.IsCoolingDown? "\n"+UiText.F($"查询冷却至 {picked[0].Status.RetryUtc!.Value.LocalDateTime:g}"):""):"");}
    internal void SelectKeys(IEnumerable<LibrarySongKey> keys){selection.Clear();foreach(var key in keys)selection.Add(key);ApplyFilter();}
    async Task Prepare(bool replace,bool lookup,bool originals=true,bool export=true)
    {
        var picked=rows.Where(r=>selection.Contains(Key(r))).ToArray();if(picked.Length==0){status.Text=UiText.T("请先选择歌曲。");return;}
        if(replace&&!ConfirmRegeneration(picked.Length))return;
        try{await coordinator.PrepareWorkspaceAsync(picked,replace,lookup&&prefer.IsChecked==true,originals,export,originals&&artwork.IsChecked==true);if(!disposed)await Reload(true);}catch(Exception e){status.Text=UiText.Status(e.Message);}
    }
    async Task RefreshLibrary()
    {
        try{status.Text=UiText.T("正在刷新资料库…");await coordinator.SynchronizeWorkspaceAsync(stop.Token);if(disposed)return;coordinator.RefreshTranslationJobs();await Reload(true);}
        catch(OperationCanceledException){}catch(Exception e){if(!disposed)status.Text=UiText.T("刷新未完成，保留已有清单：")+UiText.Status(e.Message);}
    }
    LibraryManagedSong? Single(){var picked=rows.Where(r=>selection.Contains(Key(r))).ToArray();if(picked.Length!=1){status.Text=UiText.T("此操作请选择一首歌曲。");return null;}return picked[0];}
    async Task WithTarget(Func<LibraryManagedSong,Task> action){try{var row=Single();if(row is not null){await action(row);coordinator.RefreshTranslationJobs();await Reload();}}catch(Exception e){status.Text=UiText.Status(e.Message);}}
    Task Import()=>WithTarget(async row=>
    {
        var dialog=new OpenFileDialog{Filter=UiText.T("中文歌词|*.lrc")};if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        if(new FileInfo(dialog.FileName).Length>2*1024*1024)throw new InvalidDataException(UiText.T("中文歌词不能超过 2 MB。"));string raw=await File.ReadAllTextAsync(dialog.FileName,new System.Text.UTF8Encoding(false,true),stop.Token);
        await Task.Run(()=>coordinator.ImportLibraryTranslation(row.Target,raw),stop.Token);
    });
    Task Restore()=>WithTarget(async row=>
    {
        var old=await Task.Run(()=>{using var tr=new TranslationRepository(coordinator.DataRoot,true);LibrarySongActions.Check(coordinator.DataRoot,row.Target);return tr.ReadHistory(row.Track,row.Status.SourceHash??"").FirstOrDefault()??throw new InvalidDataException(UiText.T("没有旧版本。"));},stop.Token);
        if(!await coordinator.RestoreLibraryTranslationHistoryAsync(row.Target,old.Revision,stop.Token))throw new InvalidDataException(UiText.T("资料已变化，未恢复。"));
    });
    Task Approve()=>WithTarget(async row=>
    {
        var job=await Task.Run(()=>TranslationJobExchange.ReadJobs(coordinator.DataRoot).FirstOrDefault(j=>j.Ticket.Request.Target.LibrarySource==row.Key.Source&&j.Ticket.Request.Target.PersistentId==row.Key.PersistentId&&j.Receipt.State==TranslationJobState.PartialReady)??throw new InvalidDataException(UiText.T("没有待采用的部分稿。")),stop.Token);
        if(disposed||MessageBox.Show(Window.GetWindow(this),UiText.T("采用部分稿？旧译文保留在历史中。"),UiText.T("部分稿"),MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        await coordinator.ApproveLibraryPartialTranslationAsync(row.Target,job.Ticket.Request.JobId,stop.Token);
    });
    async Task CancelSelected()
    {
        var keys=SelectedSongs.Select(r=>r.Key).ToHashSet(LibrarySongKey.Comparer);
        try{await Task.Run(()=>{foreach(var job in TranslationJobExchange.ReadJobs(coordinator.DataRoot).Where(j=>keys.Contains(new(j.Ticket.Request.Target.LibrarySource??"",j.Ticket.Request.Target.PersistentId??"")))){stop.Token.ThrowIfCancellationRequested();TranslationJobExchange.Cancel(coordinator.DataRoot,job.Ticket.Request.JobId);}},stop.Token);if(!disposed)coordinator.RefreshTranslationJobs();}catch(Exception e){if(!disposed)status.Text=UiText.Status(e.Message);}
    }
    public void Dispose(){if(disposed)return;disposed=true;coordinator.Updated-=Updated;searchDelay.Stop();retryClock.Stop();precisePopup.IsOpen=false;stop.Cancel();reading?.Cancel();reading?.Dispose();reading=null;stop.Dispose();}
}

internal sealed class WorkspaceSongList:ListBox
{
    internal void ApplySelection(LibraryManagedSong[] selected)=>SetSelectedItems(selected);
}
