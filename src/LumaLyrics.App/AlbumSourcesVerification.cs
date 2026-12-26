using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

public partial class MainWindow
{
    sealed class AlbumFixture : HttpMessageHandler,ITranslationProvider,ILyricsProvider
    {
        internal static readonly Track Song=new("Own song","Own artist","Own album",10000);
        internal static readonly Track RetrySong1=new("Retry one","Retry artist","Retry album",10000);
        internal static readonly Track RetrySong2=new("Retry two","Retry artist","Retry album",10000);
        internal const string Raw="[00:01]We sail home\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
        internal const string Other="[00:01]We sail away\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
        const string Chinese="[00:01]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:08]星光为我们引路";
        internal static readonly string RichRaw=string.Join("\n",Enumerable.Range(1,14)
            .Select(i=>$"[00:{i*600/1000:00}.{i*600%1000:000}]Verse line {i} across the quiet bay"));
        static readonly string RichChinese=string.Join("\n",Enumerable.Range(1,14)
            .Select(i=>i is 2 or 4?$"[00:{i*600/1000:00}.{i*600%1000:000}]":$"[00:{i*600/1000:00}.{i*600%1000:000}]第{i}句穿过宁静海湾"));
        internal readonly ConcurrentQueue<string> Calls=new();
        internal volatile bool ImmediateCatalog;
        internal volatile bool FailRetrySong2;
        internal volatile bool ReturnRichPreview;
        internal TaskCompletionSource CatalogEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource CatalogCancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ResetCatalogGate()
        {
            CatalogEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
            CatalogCancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track query,CancellationToken token)
        {
            Calls.Enqueue("NetEase");
            if(FailRetrySong2 && query.Title==RetrySong2.Title)
                throw new HttpRequestException("transient retry fixture");
            if(ReturnRichPreview)
                return Task.FromResult<IReadOnlyList<TranslationCandidate>>([
                    new(99,query,RichRaw,RichChinese,"https://example.org/rich"){CatalogAlbumId=99}]);
            if(query.Title is "Retry one" or "Retry two")
                return Task.FromResult<IReadOnlyList<TranslationCandidate>>([
                    new(query.Title=="Retry one"?71:72,query,Raw,Chinese,"https://example.org/retry"){CatalogAlbumId=77}]);
            return Task.FromResult<IReadOnlyList<TranslationCandidate>>([
                new(42,Song,Raw,Chinese,"https://example.org/own"){CatalogAlbumId=55},
                new(43,Song,Other,Chinese,"https://example.org/other"){CatalogAlbumId=55}]);
        }

        Task<IReadOnlyList<LyricsCandidate>> ILyricsProvider.LookupAsync(Track query,CancellationToken token) =>
            Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var host=request.RequestUri!.Host;
            if(host.EndsWith(".apple.com",StringComparison.Ordinal))
            {
                if(ImmediateCatalog)
                    return new(HttpStatusCode.OK){Content=new StringContent("""{"resultCount":0,"results":[]}""")};
                CatalogEntered.TrySetResult();
                try{await Task.Delay(Timeout.Infinite,token);}
                finally{CatalogCancelled.TrySetResult();}
            }
            Calls.Enqueue(host);
            var json=host switch
            {
                "api.amll.dev"=>"""{"status":200,"data":{"items":[]}}""",
                "c.y.qq.com"=>"""{"code":0,"data":{"song":{"list":[]}}}""",
                "mobiles.kugou.com"=>"""{"status":1,"data":{"info":[]}}""",
                _=>throw new InvalidOperationException(host)
            };
            return new(HttpStatusCode.OK){Content=new StringContent(json)};
        }
    }

    AlbumFixture? albumFixture;
    CommunityTranslationLookup? fixtureSources;
    AppleAlbumCatalog? fixtureCatalog;
    static readonly string[] OriginalProviders=["NetEase","QqMusic","LRCLIB","Amll","unsupported"];

    PlaybackCoordinator CreateAlbumVerificationCoordinator()
    {
        albumFixture=new();
        fixtureSources=new(albumFixture,albumFixture);
        fixtureCatalog=new(albumFixture);
        var choices=OriginalProviders.Select((key,i)=>new LyricsCandidate(42+i,AlbumFixture.Song,AlbumFixture.Raw,null,false,"{}")
            {ProviderName=key}).ToArray();
        var provider=new ManualLyricsFixtureProvider(choices[0])
            {Handler=(_,_)=>Task.FromResult<IReadOnlyList<LyricsCandidate>>(choices)};
        var albumProvider=new ResilientLyricsProvider(albumFixture,albumFixture,preferNetEase:true,community:fixtureSources);
        return new(Dispatcher,store,settings,provider,community:fixtureSources,appleCatalog:fixtureCatalog,albumProvider:albumProvider);
    }

    static async Task AlbumWait(Func<bool> condition,string stage)
    {
        var end=Environment.TickCount64+8000;
        while(!condition())
        {
            if(Environment.TickCount64>=end)throw new TimeoutException(stage);
            await Task.Delay(20);
        }
    }

    static Button AlbumButton(DependencyObject root,string text)=>
        Descendants<Button>(root).Single(b=>Equals(b.Content,UiText.T(text)));
    static void AlbumClick(Button button)
    {
        if(!button.IsEnabled)throw new InvalidOperationException($"Disabled: {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    async Task VerifyAlbumSourcesAsync(string directory,Dictionary<string,object?> checks)
    {
        var track=AlbumFixture.Song;
        settings.LibraryPath="own-album";
        settings.OnlineLookup=false;
        settings.AutoPrefetchLibrary=false;
        settings.ShowChineseTranslation=false;
        settings.ReduceMotion=true;
        AppMotion.Configure(true);
        using var lyrics=new LyricsRepository(Path.Combine(store.Root,"lyrics.db"));
        using var translations=new TranslationRepository(store.Root);
        lyrics.SyncLibrary(new("own-album",1,[new("one",track)],"own"));
        coordinator.Import(track,AlbumFixture.Raw,"own",false);
        coordinator.SetTranslationVerificationSnapshot(track,1000);
        settings.OnlineLookup=true;
        try
        {
            await VerifyAlbumCandidatesAsync(checks);
            var seed=await coordinator.SearchManualTranslationsAsync(track,null,CommunityTranslationSource.NetEase,default);
            var same=seed.Results.Candidates.Single(c=>c.SameOriginalSource!=null);
            // Keep the runner at its foreground barrier while WPF measures all layouts.
            using(coordinator.EnterForegroundLookup())
            {
                await coordinator.ApplyManualTranslationToAlbumAsync(seed,same,true);
                await AlbumWait(()=>AlbumPreferenceBar.IsVisible && AlbumApplyProgressBar.IsVisible,"album bars");
                var active=translations.FindActive(track,seed.Original)!;
                checks["album.seed"]=translations.IsAlbumAppliedTranslation(track,seed.Original,active.Revision)
                    && coordinator.AlbumApply.CanStop && AlbumPreferenceText.Text==UiText.F($"原词与译文：{UiText.T("网易云音乐")}");
                await VerifyAlbumLayoutAsync(checks);
            }
            await albumFixture!.CatalogEntered.Task.WaitAsync(TimeSpan.FromSeconds(6));
            AlbumClick(AlbumApplyProgressAction);
            await coordinator.AlbumApply.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            await AlbumWait(()=>Equals(AlbumApplyProgressAction.Content,UiText.T("关闭")),"stop");
            checks["album.stop"]=albumFixture.CatalogCancelled.Task.IsCompleted && coordinator.AlbumApply.CanDismiss;
            AlbumClick(AlbumApplyProgressAction);
            await AlbumWait(()=>!AlbumApplyProgressBar.IsVisible && AlbumPreferenceBar.IsVisible,"dismiss");
            checks["album.dismiss"]=coordinator.AlbumApply.Progress==null && AlbumPreferenceBar.IsVisible;

            await VerifyTranslationDialogAsync(()=>AlbumClick(ManualTranslationSearchButton),false,checks);
            var manual=translations.FindActive(track,seed.Original)!;
            checks["translation.same"]=manual.Record.Manual && lyrics.FindReadOnly(track)?.Raw==AlbumFixture.Raw
                && !translations.IsAlbumAppliedTranslation(track,seed.Original,manual.Revision);
            using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {DataSource=Path.Combine(store.Root,"translations.db"),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly}.ToString()))
            {
                db.Open();
                using var command=db.CreateCommand();
                command.CommandText="SELECT count(*) FROM AlbumAppliedTranslations";
                checks["translation.markerRemoved"]=Convert.ToInt32(command.ExecuteScalar())==0;
            }
            for(int i=1;i<=22;i++)translations.UpsertPreference(track with{Album=$"Own extra album {i}",Title=$"Song {i}"},
                null,AlbumLyricSource.Amll,AlbumLyricSource.QqMusic,true,true);
            // The album seed itself marks attempts. Check individual protection in fresh generations.
            var fresh=translations.UpsertPreference(track,null,AlbumLyricSource.NetEase,AlbumLyricSource.NetEase,true,true);
            var pairedHash=seed.Targets.Keys.Single().Translation.SourceHash;
            checks["translation.unprotectedBeforePair"]=!translations.HasAttempt(fresh,track,null)
                && !translations.HasAttempt(fresh,track,pairedHash);
            await VerifyAlbumLibraryAsync(checks,translations);
            var binding=lyrics.FindReadOnly(track)!;
            var switched=translations.FindActive(track,new LrcParser().Parse(AlbumFixture.Other))!;
            var preference=translations.FindForTrack(track)!;
            checks["translation.pair"]=binding.Manual && binding.Raw==AlbumFixture.Other && switched.Record.Manual
                && switched.Record.Translation.Lines.First().Text=="我们驶向家乡" && coordinator.Document?.Raw==binding.Raw;
            checks["translation.overrides"]=preference==fresh && switched.Record.Translation.SourceHash==pairedHash
                && translations.HasAttempt(preference,track,null)
                && translations.HasAttempt(preference,track,switched.Record.Translation.SourceHash) && !coordinator.HasPendingOverrideProtection;
            await VerifyAlbumProtectionAsync(checks);
            await VerifyAlbumRetryAndResumeAsync(directory,checks,lyrics,translations);
            await VerifyAlbumOverwriteConfirmAsync(checks);
            await VerifyCandidateExpectationGuardAsync(checks,lyrics);
            await VerifyRichTranslationPreviewAsync(directory,checks);
        }
        finally
        {
            coordinator.AlbumApply.Stop();
            await coordinator.AlbumApply.Completion;
            fixtureCatalog?.Dispose();
            fixtureSources?.Dispose();
        }
    }

    async Task VerifyAlbumCandidatesAsync(Dictionary<string,object?> checks)
    {
        var dialog=new CandidateWindow(coordinator){Owner=this};
        dialog.Show();
        try
        {
            var list=Descendants<ListBox>(dialog).Single();
            var filter=Descendants<ComboBox>(dialog).Single();
            var apply=AlbumButton(dialog,"应用到整张专辑…");
            checks["candidate.structure"]=Descendants<TextBox>(dialog).Count(t=>t.IsReadOnly)==1
                && AlbumButton(dialog,"手动填写歌名 / 歌手搜索").IsVisible && !apply.IsEnabled && filter.Items.Count==5;
            for(int i=1;i<=4;i++)
            {
                var source=OriginalProviders[i-1];
                filter.SelectedIndex=i;
                await AlbumWait(()=>list.Items.Count==1,source);
                list.SelectedIndex=0;
                checks["candidate."+source]=((LyricsCandidate)list.SelectedItem).ProviderName==source && apply.IsEnabled;
                _=Dispatcher.BeginInvoke(()=>{
                    var prompt=Application.Current.Windows.OfType<Window>().Single(w=>w.Owner==dialog);
                    var labels=Descendants<Button>(prompt).Select(b=>b.Content).ToArray();
                    checks["candidate.mode."+source]=labels.Contains(UiText.T("仅应用原词"))
                        && labels.Contains(UiText.T("应用原词与译文"))==(source!="LRCLIB");
                    prompt.Close();
                });
                AlbumClick(apply);
            }
            filter.SelectedIndex=0;
            await AlbumWait(()=>list.Items.Count==5,"all providers");
            list.SelectedIndex=4;
            checks["candidate.all"]=list.Items.Cast<LyricsCandidate>().Select(c=>c.ProviderName).SequenceEqual(OriginalProviders) && !apply.IsEnabled;
        }
        finally{dialog.Close();}
    }

    async Task VerifyAlbumLayoutAsync(Dictionary<string,object?> checks)
    {
        var original=UiText.Language;
        Height=820;
        foreach(var language in new[]{"zh-Hans","zh-Hant","en","ja"})
        {
            UiText.SetLanguage(language);
            foreach(var key in new[]{"手动搜译文","手动搜译文…","来源筛选","全部来源","网易云音乐","QQ 音乐","LRCLIB",
                "AMLL TTML","酷狗音乐","搜索","搜索中…","与当前原词对应","原词版本不同 · 可同时切换","使用所选译文",
                "应用到整张专辑…","仅应用原词","应用原词与译文","仅应用译文","专辑来源偏好","展开其余 {0} 项","关闭",
                "平台机翻","显著缺段","局部对齐：{0}/{1}","关键词","预览",
                "重试失败","继续","放弃","整专辑应用：{0} ({1}/{2} · 暂时失败 {3})","整专辑应用已停止：{0} ({1}/{2})",
                "整专辑应用完成：{0} · {1}","成功 {0}","受保护跳过 {0}","未找到 {0}","暂时失败 {0}",
                "检测到未完成的整专辑任务：{0}（{1}）","检测到未完成的整专辑任务：{0}",
                "上次整专辑任务已超过 24 小时并过期：{0}",
                "已有正在运行的整专辑任务：{0}。启动新任务将停止并替换它。",
                "已有待续跑的整专辑任务：{0}。启动新任务将替换它。",
                "覆盖整专辑任务",
                "当前已有整专辑任务「{0}」正在运行，确定停止并替换为新任务吗？",
                "当前已有待续跑的整专辑任务「{0}」，确定放弃并替换为新任务吗？",
                "仅看缺译","下一缺段","缺译",
                "覆盖率 {0:P0}（{1}/{2} 行 · 缺译 {3} 行）","覆盖率 {0:P0}（{1}/{2} 行 · 无缺译）",
                "当前无需要翻译的行","当前没有缺译行。"})UiText.T(key);
            ManualTranslationSearchButton.Content=UiText.T("搜译文");
            AlbumPreferenceAction.Content=UiText.T("清除");
            RefreshAlbumControls();
            foreach(var theme in AppThemes.All)
            {
                SelectUiTheme(theme.Id,false);
                foreach(var width in new[]{1220,980,820})
                {
                    Width=width;
                    await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                    UpdateLayout();
                    var key=$"album.{language}.{theme.Id}.{width}";
                    bool Inside(FrameworkElement element)
                    {
                        var rect=element.TransformToAncestor(LyricContent).TransformBounds(new Rect(element.RenderSize));
                        return element.IsVisible && rect.Width>0 && rect.Height>0 && rect.Left>=-.5 && rect.Top>=-.5
                            && rect.Right<=LyricContent.ActualWidth+.5 && rect.Bottom<=LyricContent.ActualHeight+.5;
                    }
                    checks[key+".fit"]=new FrameworkElement[]{AlbumPreferenceBar,AlbumApplyProgressBar,ManualTranslationSearchButton,
                        AlbumPreferenceAction,AlbumApplyProgressAction,AlbumFraction,AlbumPreferenceText,AlbumApplyProgressText,LyricsScroll}
                        .All(Inside) && coordinator.AlbumApply.CanStop && Math.Abs(ActualWidth-width)<1 && LabelsFit(LyricsPage);
                    AuditButtonBounds(LyricsPage,checks,key);
                }
            }
            checks["album.missing."+language]=UiText.MissingKeys.ToArray();
            checks["album.localized."+language]=UiText.MissingKeys.Count==0;
        }
        UiText.SetLanguage(original);
        ManualTranslationSearchButton.Content=UiText.T("搜译文");
        AlbumPreferenceAction.Content=UiText.T("清除");
        RefreshAlbumControls();
    }

    async Task VerifyTranslationDialogAsync(Action open,bool paired,Dictionary<string,object?> checks)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _=Dispatcher.BeginInvoke(async()=>{
            TranslationSearchWindow? dialog=null;
            try
            {
                await AlbumWait(()=>Application.Current.Windows.OfType<TranslationSearchWindow>().Any(w=>w.IsVisible),"translation entry");
                dialog=Application.Current.Windows.OfType<TranslationSearchWindow>().Single();
                var lists=Descendants<ListBox>(dialog).ToArray();
                var filter=Descendants<ComboBox>(dialog).Single();
                var preview=Descendants<TextBox>(dialog).Single(t=>t.IsReadOnly);
                bool LoadedBoth()=>lists.All(l=>l.HasItems);
                await AlbumWait(LoadedBoth,"translation candidates");
                var titles=Descendants<TextBlock>(dialog).Select(t=>t.Text).ToArray();
                checks["translation.sections."+paired]=lists.Length==2 && titles.Contains(UiText.T("与当前原词对应"))
                    && titles.Contains(UiText.T("原词版本不同 · 可同时切换")) && filter.Items.Count==5;
                if(!paired)
                {
                    var calls=albumFixture!.Calls;
                    string[] expected=["NetEase","api.amll.dev","c.y.qq.com","mobiles.kugou.com"];
                    for(int i=0;i<expected.Length;i++)
                    {
                        calls.Clear();
                        filter.SelectedIndex=i+1;
                        await AlbumWait(()=>!calls.IsEmpty && (i==0?LoadedBoth():
                            Descendants<TextBlock>(dialog).Any(t=>t.Text==UiText.T("未找到匹配的译文候选。"))),expected[i]);
                        checks["translation.filter."+expected[i]]=calls.All(h=>h==expected[i]) && (i==0 || lists.All(l=>!l.HasItems));
                    }
                    calls.Clear();
                    filter.SelectedIndex=0;
                    await AlbumWait(LoadedBoth,"all translations");
                    checks["translation.all"]=calls.ToHashSet().SetEquals(expected);
                }
                lists[paired?1:0].SelectedIndex=0;
                checks["translation.preview."+paired]=preview.Text.Contains(paired?"We sail away":"We sail home")
                    && preview.Text.Contains("我们驶向家乡") && preview.Text.Contains("The stars will guide us") && preview.Text.Contains("星光为我们引路");
                AlbumClick(AlbumButton(dialog,"使用所选译文"));
                await AlbumWait(()=>!dialog.IsVisible,"translation commit");
                checks["translation.saved."+paired]=dialog.DialogResult==true;
                done.SetResult();
            }
            catch(Exception e){dialog?.Close();done.SetException(e);}
        });
        open();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(40));
    }

    async Task VerifyAlbumLibraryAsync(Dictionary<string,object?> checks,TranslationRepository repo)
    {
        var preferences=new SettingsWindow(coordinator,id=>SelectUiTheme(id,false)){Owner=this,Width=820,Height=820};
        try
        {
            preferences.Show();
            preferences.SelectLibrarySongs();
            var workspace=preferences.Library;
            var panel=workspace.Songs;
            await panel.Reload(true);
            var list=panel.SongList;
            await AlbumWait(()=>list.Items.Count==1,"library list");
            preferences.UpdateLayout();
            checks["library.structure"]=workspace.Navigation.Items.Count==4 && Descendants<ComboBox>(panel).Count()==1 && panel.PreciseButton.IsVisible
                && Descendants<TextBox>(panel).Count()==1;
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var menu=row.ContextMenu!;
            var press=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right)
                {RoutedEvent=Mouse.PreviewMouseDownEvent};
            row.RaiseEvent(press);
            menu.PlacementTarget=row;
            menu.IsOpen=true;
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var command=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,UiText.T("手动搜译文…")));
            checks["library.menu"]=press.Handled && command.IsEnabled && menu.Items.IndexOf(command)==1;
            await VerifyTranslationDialogAsync(()=>command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),true,checks);
            workspace.Select(0);
            var library=workspace.Overview;
            Button[] Clears()=>Descendants<Button>(library).Where(b=>Equals(b.Content,UiText.T("清除"))).ToArray();
            await AlbumWait(()=>Clears().Length==20,"preference rows");
            var more=Descendants<Expander>(library).Single(e=>Equals(e.Header,UiText.F($"展开其余 {3} 项")));
            checks["library.collapsed"]=!more.IsExpanded && repo.GetAllPreferences().Count==23;
            more.IsExpanded=true;
            preferences.UpdateLayout();
            checks["library.expanded"]=Clears().Length==23 && Descendants<Button>(more).Count(b=>b.IsVisible)==3;
            checks["library.bounds"]=Math.Abs(preferences.ActualWidth-820)<1 && Descendants<Button>(library).All(b=>{
                var bounds=b.TransformToAncestor(library).TransformBounds(new Rect(b.RenderSize));
                return bounds.Left>=0 && bounds.Right<=library.ActualWidth+.5;
            });
            var clear=Clears().First(b=>Descendants<TextBlock>((Grid)b.Parent).Any(t=>t.Text.StartsWith("Own extra album ")));
            var before=repo.GetAllPreferences();
            AlbumClick(clear);
            await AlbumWait(()=>!clear.IsLoaded,"clear preference");
            var after=repo.GetAllPreferences();
            checks["library.clear"]=after.Count==22 && before.Except(after).Count()==1 && repo.FindForTrack(AlbumFixture.Song)!=null;
        }
        finally{preferences.Close();}
    }

    async Task VerifyAlbumProtectionAsync(Dictionary<string,object?> checks)
    {
        var isolated=new SettingsStore(Path.Combine(store.Root,"blocked"));
        Directory.CreateDirectory(isolated.Root);
        var queue=Path.Combine(isolated.Root,"pending-individual-overrides.json");
        File.WriteAllText(queue,"[broken");
        var track=AlbumFixture.Song;
        using var repo=new TranslationRepository(isolated.Root);
        var pref=repo.UpsertPreference(track,null,AlbumLyricSource.NetEase,AlbumLyricSource.NetEase,true,true);
        var candidate=new TranslationCandidate(42,track,AlbumFixture.Raw,"","https://example.org/own"){CatalogAlbumId=55};
        await using var subject=new PlaybackCoordinator(Dispatcher,isolated,new(){OnlineLookup=true,AutoPrefetchLibrary=false},
            new ManualLyricsFixtureProvider(candidate.OriginalCandidate),community:fixtureSources,appleCatalog:fixtureCatalog);
        bool blocked=false,exported=false,refused=false;
        try{await subject.ApplyManualLyricsToAlbumAsync(track,candidate.OriginalCandidate,AlbumSourceApplyMode.LyricsOnly);}
        catch(InvalidDataException e){blocked=e.Message=="单曲覆盖记录尚未同步。";}
        try{await subject.RunWithBackupLockAsync(_=>Task.FromResult(exported=true),default);}
        catch(InvalidDataException){refused=true;}
        checks["album.protected"]=blocked && subject.HasPendingOverrideProtection && repo.FindForTrack(track)==pref
            && subject.AlbumApply.Progress==null && File.ReadAllText(queue)=="[broken";
        checks["album.backupBlocked"]=refused && !exported;
    }

    async Task VerifyAlbumRetryAndResumeAsync(string directory,Dictionary<string,object?> checks,
        LyricsRepository lyrics,TranslationRepository translations)
    {
        var jobPath=Path.Combine(store.Root,"album-apply-job.json");
        var retry1=AlbumFixture.RetrySong1;
        var retry2=AlbumFixture.RetrySong2;
        lyrics.SyncLibrary(new("own-album",2,[new("r1",retry1),new("r2",retry2)],"own"));
        albumFixture!.ImmediateCatalog=true;
        albumFixture.FailRetrySong2=true;
        var seedCandidate=new TranslationCandidate(71,retry1,AlbumFixture.Raw,"","https://example.org/retry"){CatalogAlbumId=77}.OriginalCandidate;
        await coordinator.ApplyManualLyricsToAlbumAsync(retry1,seedCandidate,AlbumSourceApplyMode.LyricsOnly);
        await AlbumWait(()=>!coordinator.AlbumApply.CanStop && coordinator.AlbumApply.Progress?.Running==false,"retry initial fail");
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        UpdateLayout();
        var failed=coordinator.AlbumApply.Progress!;
        checks["album.retry.failedCounts"]=failed.Total==2 && failed.Completed==1 && failed.Failed==1 && failed.NotFound==0
            && File.Exists(jobPath) && coordinator.AlbumApply.CanRetry;
        checks["album.retry.uiVisible"]=AlbumApplyProgressBar.IsVisible && AlbumApplyRetryAction.IsVisible
            && AlbumApplyProgressText.Text.Contains(UiText.F($"暂时失败 {1}"));
        Width=1220;await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();
        VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,"album-retry-bar.png"),true);
        Width=820;await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();
        checks["album.retry.narrowLabelsFit"]=LabelsFit(LyricsPage);
        AuditButtonBounds(LyricsPage,checks,"album.retry.narrow");
        VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,"album-retry-bar-820.png"),true);
        Width=1220;

        albumFixture.FailRetrySong2=false;
        AlbumClick(AlbumApplyRetryAction);
        await AlbumWait(()=>!coordinator.AlbumApply.CanStop && coordinator.AlbumApply.Progress?.Failed==0,"retry success");
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        UpdateLayout();
        var recovered=coordinator.AlbumApply.Progress!;
        checks["album.retry.recovered"]=recovered.Total==2 && recovered.Completed==2 && recovered.Updated==1
            && recovered.Failed==0 && recovered.NotFound==0 && !File.Exists(jobPath) && !AlbumApplyRetryAction.IsVisible
            && AlbumApplyProgressText.Text.Contains(UiText.F($"成功 {1}"));
        AlbumClick(AlbumApplyProgressAction);
        await AlbumWait(()=>!AlbumApplyProgressBar.IsVisible,"retry dismiss");

        var pref=translations.FindForTrack(retry1)!;
        var storeJobs=new AlbumApplyJobStore(store.Root);
        var validJob=new PersistedAlbumApplyJob(retry1,pref.AlbumKey,pref.PreferenceId,
            pref.LyricsGeneration,pref.TranslationGeneration,AlbumSourceApplyMode.LyricsOnly,false,
            DateTimeOffset.UtcNow.AddHours(-1),Guid.NewGuid());
        storeJobs.Save(validJob);
        coordinator.AlbumApply.CheckPendingResume();
        await AlbumWait(()=>AlbumResumeBar.IsVisible,"resume prompt visible");
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();
        checks["album.resume.promptVisible"]=AlbumResumeContinueAction.IsVisible && AlbumResumeContinueAction.IsEnabled
            && Equals(AlbumResumeDiscardAction.Content,UiText.T("放弃"))
            && AlbumResumeText.Text.Contains(pref.Album);
        VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,"album-resume-bar.png"),true);
        Width=820;await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();
        checks["album.resume.narrowLabelsFit"]=LabelsFit(LyricsPage);
        AuditButtonBounds(LyricsPage,checks,"album.resume.narrow");
        VisualVerification.Save((FrameworkElement)Content,Path.Combine(directory,"album-resume-bar-820.png"),true);
        Width=1220;
        AlbumClick(AlbumResumeDiscardAction);
        await AlbumWait(()=>!AlbumResumeBar.IsVisible,"resume discard");
        checks["album.resume.discarded"]=!File.Exists(jobPath) && coordinator.AlbumApply.PendingResume==null;

        storeJobs.Save(validJob with { JobInstanceId=Guid.NewGuid() });
        coordinator.AlbumApply.CheckPendingResume();
        await AlbumWait(()=>AlbumResumeBar.IsVisible,"resume confirm visible");
        AlbumClick(AlbumResumeContinueAction);
        await AlbumWait(()=>!AlbumResumeBar.IsVisible && coordinator.AlbumApply.Progress?.Running==false
            && coordinator.AlbumApply.Progress.Completed==2,"resume continued");
        checks["album.resume.continued"]=!File.Exists(jobPath) && coordinator.AlbumApply.PendingResume==null;
        if(AlbumApplyProgressBar.IsVisible)AlbumClick(AlbumApplyProgressAction);

        storeJobs.Save(validJob with { JobInstanceId=Guid.NewGuid(), CreatedUtc=DateTimeOffset.UtcNow.AddHours(-25) });
        coordinator.AlbumApply.CheckPendingResume();
        await AlbumWait(()=>AlbumResumeBar.IsVisible,"resume expired visible");
        checks["album.resume.expired"]=!AlbumResumeContinueAction.IsVisible && !File.Exists(jobPath)
            && Equals(AlbumResumeDiscardAction.Content,UiText.T("关闭"))
            && AlbumResumeText.Text.Contains(UiText.F($"上次整专辑任务已超过 24 小时并过期：{pref.Album}"));
        AlbumClick(AlbumResumeDiscardAction);
        await AlbumWait(()=>!AlbumResumeBar.IsVisible,"resume expired dismissed");
    }

    async Task VerifyAlbumOverwriteConfirmAsync(Dictionary<string,object?> checks)
    {
        albumFixture!.ImmediateCatalog=false;
        albumFixture.ResetCatalogGate();
        var track=AlbumFixture.Song;
        var seed=new TranslationCandidate(42,track,AlbumFixture.Raw,"","https://example.org/own"){CatalogAlbumId=55}.OriginalCandidate;
        await coordinator.ApplyManualLyricsToAlbumAsync(track,seed,AlbumSourceApplyMode.LyricsOnly);
        await albumFixture.CatalogEntered.Task.WaitAsync(TimeSpan.FromSeconds(6));

        async Task<AlbumSourceApplyMode?> OpenAndAnswer(string buttonLabel)
        {
            AlbumSourceApplyMode? chosen=null;
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _=Dispatcher.BeginInvoke(async()=>{
                try
                {
                    await AlbumWait(()=>Application.Current.Windows.OfType<Window>()
                        .Any(w=>w.Owner==this && w.Title==UiText.T("应用到整张专辑")),"overwrite confirm window");
                    var confirm=Application.Current.Windows.OfType<Window>()
                        .Single(w=>w.Owner==this && w.Title==UiText.T("应用到整张专辑"));
                    _=Dispatcher.BeginInvoke(async()=>{
                        await AlbumWait(()=>Application.Current.Windows.OfType<Window>()
                            .Any(w=>w.Owner==confirm && w.Title==UiText.T("覆盖整专辑任务")),"overwrite messagebox");
                        var box=Application.Current.Windows.OfType<Window>()
                            .Single(w=>w.Owner==confirm && w.Title==UiText.T("覆盖整专辑任务"));
                        AlbumClick(AlbumButton(box,buttonLabel));
                    });
                    AlbumClick(AlbumButton(confirm,"仅应用原词"));
                    await AlbumWait(()=>!Application.Current.Windows.OfType<Window>()
                        .Any(w=>w.Owner==confirm && w.Title==UiText.T("覆盖整专辑任务")),"overwrite messagebox closed");
                    if(confirm.IsVisible)confirm.Close();
                    done.SetResult();
                }
                catch(Exception e){done.SetException(e);}
            });
            chosen=AlbumSourceUi.Confirm(this,track with { Album="New album" },AlbumSourceApplyMode.LyricsOnly,true,coordinator);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return chosen;
        }

        var cancelled=await OpenAndAnswer("取消");
        checks["album.overwrite.cancelKeepsJob"]=cancelled==null && coordinator.AlbumApply.CanStop;
        var confirmed=await OpenAndAnswer("确定");
        checks["album.overwrite.confirmAllowsReplace"]=confirmed==AlbumSourceApplyMode.LyricsOnly;
        coordinator.AlbumApply.Stop();
        await coordinator.AlbumApply.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await AlbumWait(()=>Equals(AlbumApplyProgressAction.Content,UiText.T("关闭")),"overwrite cleanup");
        AlbumClick(AlbumApplyProgressAction);
        albumFixture.ImmediateCatalog=true;
    }

    async Task VerifyCandidateExpectationGuardAsync(Dictionary<string,object?> checks,LyricsRepository lyrics)
    {
        var track=AlbumFixture.Song;
        coordinator.Import(track,AlbumFixture.Raw,"guard-initial",false);
        coordinator.SetTranslationVerificationSnapshot(track,1000);
        var dialog=new CandidateWindow(coordinator){Owner=this};
        dialog.Show();
        try
        {
            var list=Descendants<ListBox>(dialog).Single();
            var filter=Descendants<ComboBox>(dialog).Single();
            filter.SelectedIndex=1;
            await AlbumWait(()=>list.Items.Count==1,"guard candidate");
            list.SelectedIndex=0;
            lyrics.Save(track,AlbumFixture.Other,"concurrent-writer",true);
            _=Dispatcher.BeginInvoke(async()=>{
                await AlbumWait(()=>Application.Current.Windows.OfType<Window>()
                    .Any(w=>w.Owner==dialog && w.Title==UiText.T("应用到整张专辑")),"guard prompt");
                var prompt=Application.Current.Windows.OfType<Window>()
                    .Single(w=>w.Owner==dialog && w.Title==UiText.T("应用到整张专辑"));
                AlbumClick(AlbumButton(prompt,"仅应用原词"));
            });
            AlbumClick(AlbumButton(dialog,"应用到整张专辑…"));
            await AlbumWait(()=>Descendants<TextBlock>(dialog)
                .Any(t=>t.Text.Contains(UiText.T("原词或译文已变化，无法应用到整张专辑。"))),"guard rejection");
            checks["candidate.expectationGuard"]=dialog.IsVisible && lyrics.FindReadOnly(track)?.Raw==AlbumFixture.Other;
        }
        finally{dialog.Close();}
    }

    async Task VerifyRichTranslationPreviewAsync(string directory,Dictionary<string,object?> checks)
    {
        var track=AlbumFixture.Song;
        coordinator.Import(track,AlbumFixture.RichRaw,"rich-preview",false);
        coordinator.SetTranslationVerificationSnapshot(track,1000);
        albumFixture!.ReturnRichPreview=true;
        try
        {
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _=Dispatcher.BeginInvoke(async()=>{
                TranslationSearchWindow? dialog=null;
                try
                {
                    await AlbumWait(()=>Application.Current.Windows.OfType<TranslationSearchWindow>().Any(w=>w.IsVisible),"rich dialog");
                    dialog=Application.Current.Windows.OfType<TranslationSearchWindow>().Single();
                    var lists=Descendants<ListBox>(dialog).ToArray();
                    var preview=Descendants<TextBox>(dialog).Single(t=>t.IsReadOnly);
                    var onlyMissing=Descendants<CheckBox>(dialog).Single();
                    var nextMissing=AlbumButton(dialog,"下一缺段");
                    await AlbumWait(()=>lists[0].HasItems,"rich candidates");
                    lists[0].SelectedIndex=0;
                    await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                    dialog.UpdateLayout();
                    var missingTag=$"[{UiText.T("缺译")}]";
                    checks["translation.rich.fullUnclipped"]=preview.Text.Contains("Verse line 1 ")
                        && preview.Text.Contains("Verse line 14 ")
                        && preview.Text.Contains("第1句穿过宁静海湾")
                        && preview.Text.Contains("第14句穿过宁静海湾")
                        && preview.Text.Split(missingTag).Length-1==2;
                    checks["translation.rich.coverageShown"]=Descendants<TextBlock>(dialog)
                        .Any(t=>t.Text==UiText.F($"覆盖率 {12.0/14.0:P0}（{12}/{14} 行 · 缺译 {2} 行）"));
                    VisualVerification.Save(dialog,Path.Combine(directory,"translation-preview-full.png"));

                    AlbumClick(nextMissing);
                    var firstStart=preview.SelectionStart;
                    var firstSelected=preview.SelectedText;
                    AlbumClick(nextMissing);
                    var secondStart=preview.SelectionStart;
                    var secondSelected=preview.SelectedText;
                    AlbumClick(nextMissing);
                    checks["translation.rich.nextMissingCycles"]=firstSelected==missingTag && secondSelected==missingTag
                        && secondStart>firstStart && preview.SelectionStart==firstStart;

                    onlyMissing.IsChecked=true;
                    await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                    dialog.UpdateLayout();
                    checks["translation.rich.onlyMissingFilter"]=preview.Text.Contains("Verse line 2 ")
                        && preview.Text.Contains("Verse line 4 ")
                        && !preview.Text.Contains("第1句穿过宁静海湾")
                        && !preview.Text.Contains("第14句穿过宁静海湾");
                    VisualVerification.Save(dialog,Path.Combine(directory,"translation-preview-missing-only.png"));
                    dialog.Close();
                    done.SetResult();
                }
                catch(Exception e){dialog?.Close();done.SetException(e);}
            });
            AlbumClick(ManualTranslationSearchButton);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally{albumFixture.ReturnRichPreview=false;}
    }
}
