using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Microsoft.Win32;

namespace LumaLyrics.App;

// A bounded local-log viewer. The displayed snapshot is already redacted; both export actions
// use exactly that snapshot, not a new read of the raw file or an unsubmitted search.
internal sealed class DiagnosticLogPanel : StackPanel
{
    readonly AppLog log;
    readonly Action<string> copy;
    readonly ComboBox files=new(), levels=new();
    readonly TextBox keyword=new(){MaxLength=200};
    readonly TextBox preview=new()
    {
        IsReadOnly=true, AcceptsReturn=true, Height=220, FontFamily=new("Consolas, Microsoft YaHei UI"),
        TextWrapping=TextWrapping.Wrap, VerticalContentAlignment=VerticalAlignment.Top, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, IsUndoEnabled=false
    };
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,4)};
    readonly Button copyButton, exportButton;
    string? redactedSnapshot;
    bool updatingFiles;
    internal ComboBox FileSelector=>files;
    internal ComboBox MinimumLevel=>levels;
    internal TextBox Keyword=>keyword;
    internal TextBox Preview=>preview;
    internal TextBlock Status=>status;
    internal Button SearchButton {get;}
    internal Button CopyButton=>copyButton;
    internal Button ExportButton=>exportButton;
    internal Func<string,bool>? SaveText {get;set;}

    sealed record FileChoice(string? Name,string Label)
    {
        public override string ToString()=>Label;
    }

    public DiagnosticLogPanel(AppLog log,Action<string> copy)
    {
        this.log=log;this.copy=copy;
        Label(files,UiText.T("日志文件"));
        Label(levels,UiText.T("最低日志级别"));
        levels.ItemsSource=new[]{UiText.T("全部级别"),"DEBUG","INFO","WARN","ERROR"};
        levels.SelectedIndex=0;
        Label(keyword,UiText.T("日志关键词"));
        var actions=DialogUi.ActionRow(this);
        SearchButton=DialogUi.ActionButton(actions,UiText.T("搜索日志"),Search,true);
        DialogUi.ActionButton(actions,UiText.T("刷新日志文件"),RefreshFiles);
        ThemeManager.Bind(status,TextBlock.ForegroundProperty,"MutedBrush");
        Children.Add(status);
        AutomationProperties.SetName(preview,UiText.T("脱敏日志预览"));
        Children.Add(preview);
        var exportActions=DialogUi.ActionRow(this);
        copyButton=DialogUi.ActionButton(exportActions,UiText.T("复制脱敏日志"),CopySnapshot);
        exportButton=DialogUi.ActionButton(exportActions,UiText.T("导出脱敏日志"),ExportSnapshot);
        var hint=new TextBlock
        {
            Text=UiText.T("只复制或导出当前可见的脱敏结果。日志可能包含未识别的个人信息，分享前请检查。"),
            TextWrapping=TextWrapping.Wrap
        };
        ThemeManager.Bind(hint,TextBlock.ForegroundProperty,"MutedBrush");
        Children.Add(hint);
        files.SelectionChanged+=(_,_)=>{if(!updatingFiles)Search();};
        levels.SelectionChanged+=(_,_)=>Search();
        keyword.TextChanged+=(_,_)=>InvalidateSearch();
        keyword.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Search();e.Handled=true;}};
        RefreshFiles();
    }

    void Label(Control control,string text)
    {
        var label=new TextBlock{Text=text,Margin=new(0,8,0,4),TextWrapping=TextWrapping.Wrap};
        AutomationProperties.SetLabeledBy(control,label);
        Children.Add(label);Children.Add(control);
    }

    public void RefreshFiles()
    {
        string? previous=(files.SelectedItem as FileChoice)?.Name;
        updatingFiles=true;
        try
        {
            var choices=new List<FileChoice>{new(null,UiText.T("当前应用日志"))};
            choices.AddRange(log.ListFiles().Select(file=>new FileChoice(file.Name,file.Name)));
            files.ItemsSource=choices;
            files.SelectedItem=choices.FirstOrDefault(file=>file.Name==previous)??choices[0];
        }
        finally{updatingFiles=false;}
        Search();
    }

    void InvalidateSearch()
    {
        redactedSnapshot=null;
        copyButton.IsEnabled=exportButton.IsEnabled=false;
        preview.Clear();
        status.Text=UiText.T("关键词已变更，请重新搜索。");
    }

    void Search()
    {
        var level=levels.SelectedIndex>0?(AppLogLevel?)(levels.SelectedIndex-1):null;
        var result=log.ReadFilteredLines((files.SelectedItem as FileChoice)?.Name,level,keyword.Text);
        redactedSnapshot=log.BuildRedactedLogExport(result.Lines);
        preview.Text=redactedSnapshot;
        copyButton.IsEnabled=exportButton.IsEnabled=result.Lines.Count>0;
        status.Text=result.Lines.Count==0?UiText.T("当前读取范围内没有匹配日志。")
            :UiText.F($"已显示 {result.Lines.Count} / {result.TotalMatched} 条匹配日志");
        if(result.Truncated)status.Text+="\n"+UiText.T("已截断：仅搜索文件末尾 256 KiB，最多显示最近 250 条匹配。");
    }

    void CopySnapshot()
    {
        if(redactedSnapshot is not {Length:>0} text)return;
        try{copy(text);status.Text=UiText.T("已复制当前脱敏日志");}
        catch(System.Runtime.InteropServices.ExternalException){status.Text=UiText.T("剪贴板暂不可用，请重试。");}
    }

    void ExportSnapshot()
    {
        if(redactedSnapshot is not {Length:>0} text)return;
        try
        {
            bool saved;
            if(SaveText is not null)saved=SaveText(text);
            else
            {
                var dialog=new SaveFileDialog
                {
                    Title=UiText.T("保存脱敏日志"),Filter=UiText.T("文本文件|*.txt"),DefaultExt=".txt",
                    AddExtension=true,OverwritePrompt=true,FileName=$"LumaLyrics-diagnostic-log_{DateTime.Now:yyyyMMdd}_1.txt"
                };
                if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
                File.WriteAllText(dialog.FileName,text,new UTF8Encoding(false));
                saved=true;
            }
            if(saved)status.Text=UiText.T("已导出当前脱敏日志");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {status.Text=UiText.T("无法保存日志，请检查目标目录或重试。");}
    }
}
