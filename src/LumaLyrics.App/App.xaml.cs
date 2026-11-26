using System.IO;
using System.Windows;
using System.Threading;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
using Microsoft.Win32;
namespace LumaLyrics.App;
public partial class App : System.Windows.Application
{
    Mutex? mutex;
    volatile SettingsStore? activeStore;
    readonly object fallbackLogLock = new();
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);
        int dataArg=Array.IndexOf(e.Args,"--data-dir");
        if(dataArg>=0 && (dataArg+1>=e.Args.Length||e.Args[dataArg+1].StartsWith("--"))){MessageBox.Show(UiText.T("请为 --data-dir 指定独立的个人数据目录。"));Shutdown();return;}
        string dataDirectory;
        try{dataDirectory=DataDirectoryConfiguration.Resolve(dataArg>=0?e.Args[dataArg+1]:null);PersonalLibraryArchive.EnsureOutsideSoftware(dataDirectory);}
        catch(Exception ex)
        {
            MessageBox.Show(UiText.Status(ex.Message),UiText.T("浮光歌词 · 个人资料目录不可用"));
            if(dataArg>=0){Shutdown();return;}
            var choose=new OpenFolderDialog{Title=UiText.T("重新选择已有的个人数据目录"),FolderName=DataDirectoryConfiguration.DefaultRoot};
            if(choose.ShowDialog()!=true){Shutdown();return;}
            try{DataDirectoryConfiguration.SetDefault(choose.FolderName);dataDirectory=DataDirectoryConfiguration.Resolve();}
            catch(Exception error){MessageBox.Show(UiText.Status(error.Message),UiText.T("浮光歌词 · 目录未切换"));Shutdown();return;}
        }
        activeStore = new SettingsStore(dataDirectory);
        var settings = activeStore.Load();
        UiText.SetLanguage(settings.UiLanguage);
        var mutexSuffix=dataDirectory.Equals(Path.GetFullPath(DataDirectoryConfiguration.DefaultRoot),StringComparison.OrdinalIgnoreCase)?"Desktop":Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dataDirectory.ToLowerInvariant())))[..16];
        mutex = new Mutex(true, "Local\\LumaLyrics."+mutexSuffix, out bool created);
        if (!created) { MessageBox.Show(UiText.T("浮光歌词已在运行，请从系统托盘恢复窗口。"), UiText.T("浮光歌词")); Shutdown(); return; }
        if((e.Args.Contains("--verify-import")||e.Args.Contains("--capture-dir")||e.Args.Contains("--verify-ui")||e.Args.Contains("--verify-native-library-playback")) && dataArg<0){MessageBox.Show(UiText.T("验证模式必须通过 --data-dir 使用独立数据目录。"));Shutdown();return;}
        var window = new MainWindow(activeStore, settings); MainWindow = window; window.Show();
    }

    void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs a)
    {
        RecordCrash("Dispatcher", a.Exception);
        MessageBox.Show(UiText.Status(a.Exception.Message), UiText.T("浮光歌词 · 发生错误"));
        a.Handled = true;
    }

    void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception;
        // WriteCrash formats exceptions once. Arbitrary thrown objects can contain personal content.
        string detail = $"IsTerminating={e.IsTerminating}";
        if (exception is null) detail += $" ObjectType={e.ExceptionObject?.GetType().Name}";
        RecordCrash("AppDomain", exception, detail);
    }

    void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try
        {
            if (activeStore is { } store) store.Logger.Error("Task", "Unobserved task exception", e.Exception);
            else WriteTempCrash("Task", e.Exception, "Unobserved task exception");
        }
        finally { e.SetObserved(); }
    }

    void RecordCrash(string source, Exception? exception, string? detail = null)
    {
        if (activeStore is { } store) store.Logger.WriteCrash(source, exception, detail);
        else WriteTempCrash(source, exception, detail);
    }

    void WriteTempCrash(string source, Exception? exception, string? detail)
    {
        try
        {
            var entry = new AppLogEntry(DateTimeOffset.UtcNow, AppLogLevel.Error, source,
                Environment.CurrentManagedThreadId, $"{detail} {(exception is null ? "" : AppLog.FormatException(exception))}".Trim());
            lock (fallbackLogLock)
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "LumaLyrics-crash.log"), entry + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppleMusicLibraryHandoff.StopPassiveReads(); mutex?.Dispose(); base.OnExit(e); }
        finally
        {
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }
    }
}
