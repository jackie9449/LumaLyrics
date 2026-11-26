using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace LumaLyrics.Infrastructure;

public interface IOfflineTranslationEngine:IAsyncDisposable
{
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts,string sourceLanguage,CancellationToken token);
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts,CancellationToken token)=>TranslateAsync(texts,"en",token);
}
public sealed class ArgosEngine(ArgosInstallation installation, AppLog? log = null) : IOfflineTranslationEngine
{
    Process? worker;
    FileStream? lease;
    CancellationTokenSource? stderrLifetime;
    Task<string>? stderr;
    HashSet<string> preparedSources = [];
    string language = "unknown";
    int lineCount;

    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts,CancellationToken token)=>TranslateAsync(texts,"en",token);
    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts,string sourceLanguage,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        language = ArgosLanguages.Supported.Contains(sourceLanguage) ? sourceLanguage : "unknown";
        lineCount = texts.Count;
        long started = Stopwatch.GetTimestamp();
        bool completed = false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromMinutes(2));
        string stage = "checking model";
        try
        {
            if (language == "unknown") throw new InvalidDataException("Unsupported source language");
            if (worker is null)
            {
                if (!installation.ReadyFor(sourceLanguage)) throw new InvalidDataException("Missing source language model");
                stage = "starting worker";
                if (log?.VerboseEnabled == true)
                    log.Debug("OfflineTranslation", $"worker=start engine=Argos sourceLanguage={language} lines={lineCount}");
                StartWorker();
            }
            else if (log?.VerboseEnabled == true)
                log.Debug("OfflineTranslation", $"worker=reuse engine=Argos sourceLanguage={language} lines={lineCount}");
            if (!preparedSources.Contains(sourceLanguage)) throw new InvalidDataException("Missing source language model");
            stage = "translating";
            var process = worker!;
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{Texts=texts,SourceLanguage=sourceLanguage}).AsMemory(),timeout.Token);await process.StandardInput.FlushAsync(timeout.Token);
            string? line=await process.StandardOutput.ReadLineAsync(timeout.Token);
            if(line is null||line.Length>1024*1024)throw new InvalidDataException("Offline engine failed");
            using var json=JsonDocument.Parse(line);if(!json.RootElement.TryGetProperty("Texts",out var results))throw new InvalidDataException("Offline translation failed or group exceeds model limit");
            var values=results.Deserialize<string[]>()!;if(values.Length!=texts.Count||values.Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>4000))throw new InvalidDataException("Invalid offline results");
            completed = true;
            return values;
        }
        catch (Exception ex)
        {
            string? failure = token.IsCancellationRequested ? null : timeout.IsCancellationRequested
                ? "Translation timed out" : $"Failed while {stage} ({ex.GetType().Name})";
            await ResetAsync(failure).ConfigureAwait(false);
            if (ex is JsonException) throw new InvalidDataException("Invalid offline results");
            throw;
        }
        finally
        {
            if (log?.VerboseEnabled == true)
            {
                string outcome = completed ? "completed" : token.IsCancellationRequested ? "cancelled" : "failed";
                log.Debug("OfflineTranslation", $"worker={outcome} engine=Argos sourceLanguage={language} lines={lineCount} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            }
        }
    }

    void StartWorker()
    {
        lease = installation.Lease();
        string script=Path.Combine(installation.DirectoryPath,"argos-worker-v2.py");File.WriteAllText(script,ArgosInstallation.Resource("argos-worker.py"),new UTF8Encoding(false));
        var info=new ProcessStartInfo(Path.Combine(installation.RuntimePath,"python.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        info.ArgumentList.Add("-X");info.ArgumentList.Add("utf8");info.ArgumentList.Add("-I");info.ArgumentList.Add("-u");info.ArgumentList.Add(script);info.ArgumentList.Add(Path.Combine(installation.RuntimePath,"model"));
        var paths=installation.InstalledSourcePaths();preparedSources=paths.Keys.Append("en").ToHashSet();info.ArgumentList.Add(JsonSerializer.Serialize(paths));
        info.Environment["PYTHONIOENCODING"]="utf-8";info.Environment["XDG_DATA_HOME"]=installation.DirectoryPath;info.Environment["XDG_CONFIG_HOME"]=installation.DirectoryPath;
        worker=Process.Start(info)??throw new IOException("Cannot start offline engine");
        stderrLifetime = new();
        stderr = WorkerStandardError.DrainAsync(worker.StandardError.BaseStream, stderrLifetime.Token);
        try{worker.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(System.ComponentModel.Win32Exception){}
    }

    async Task ResetAsync(string? failure = null)
    {
        var process = worker;
        worker = null;
        int? exitCode = null;
        try
        {
            if (process is not null)
            {
                if (process.HasExited && process.ExitCode != 0) failure ??= "Worker exited unexpectedly";
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false);
                exitCode = process.ExitCode;
            }
        }
        catch (Exception ex)
        {
            failure = $"{failure} Worker reset failed ({ex.GetType().Name})".TrimStart();
            throw;
        }
        finally
        {
            stderrLifetime?.CancelAfter(TimeSpan.FromSeconds(3));
            string excerpt = stderr is null ? "empty" : await stderr.ConfigureAwait(false);
            if (failure is not null)
                log?.Error("OfflineTranslation", $"{failure}. Language={language} Lines={lineCount} ExitCode={exitCode?.ToString() ?? "unavailable"} Stderr={excerpt}");
            stderrLifetime?.Dispose();
            stderrLifetime = null;
            stderr = null;
            preparedSources.Clear();
            process?.Dispose();
            lease?.Dispose();
            lease = null;
        }
    }

    public ValueTask DisposeAsync()=>new(ResetAsync());
}
