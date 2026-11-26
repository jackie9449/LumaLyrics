using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Probe;

internal static class LyricsDiagnosisCommand
{
    private const string Usage =
        "Usage: --diagnose-missing <data_dir> <private_report_json> [--limit N] [--bucket <reason_substring>]";
    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    internal static async Task RunAsync(string[] args)
    {
        if (!TryParse(args, out int limit, out string? bucket))
        {
            Console.Error.WriteLine(Usage);
            Environment.ExitCode = 2;
            return;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var token = cancellation.Token;
            string dataDirectory = Path.GetFullPath(args[1]);
            string outputPath = Path.GetFullPath(args[2]);
            PersonalLibraryArchive.EnsureOutsideSoftware(outputPath);
            var folder = new DirectoryInfo(Path.GetDirectoryName(outputPath)!);
            if (!IsPrivateReportPath(outputPath, folder))
            {
                Console.Error.WriteLine("Choose a .json report file outside software and source directories.");
                Environment.ExitCode = 2;
                return;
            }

            var snapshot = LyricsDiagnosisSnapshot.Read(Path.Combine(dataDirectory, "lyrics.db"), token);
            var samples = new List<DiagnosisSample>();
            foreach (var recording in snapshot.Sample(limit, bucket))
                samples.Add(await LyricsDiagnosisLookup.RunAsync(recording, token));

            var report = new
            {
                snapshot.TotalRows, snapshot.UniqueRecordings, snapshot.RowCounts, snapshot.RecordingCounts,
                snapshot.ReasonCounts, snapshot.TopMissingAlbums, SampledCount = samples.Count, Samples = samples
            };
            token.ThrowIfCancellationRequested();
            // Avoid adding a wildcard .gitignore to a shared directory such as Documents.
            bool dedicated = !folder.Exists || folder.FullName.Equals(Path.TrimEndingDirectorySeparator(dataDirectory),
                StringComparison.OrdinalIgnoreCase) || !folder.EnumerateFileSystemInfos().Any();
            folder.Create();
            if (dedicated) DataDirectoryConfiguration.ProtectFromGit(folder.FullName);
            string temp = Path.Combine(folder.FullName, $".lyrics-diagnosis-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await JsonSerializer.SerializeAsync(stream, report, ReportJson, token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, outputPath, overwrite: true);
            }
            finally { File.Delete(temp); }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                report.TotalRows, report.UniqueRecordings, report.RowCounts, report.RecordingCounts,
                ReasonCounts = snapshot.ReasonCounts.Values.OrderDescending(), report.SampledCount
            }));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Diagnosis cancelled.");
            Environment.ExitCode = 130;
        }
        catch (InvalidDataException e) when (e.Message == LyricsDiagnosisSnapshot.StandaloneCopyRequired)
        {
            Console.Error.WriteLine(LyricsDiagnosisSnapshot.StandaloneCopyRequired);
            Environment.ExitCode = 1;
        }
        catch (Exception e)
        {
            // Filesystem, SQLite and network exception messages can contain private paths or queries.
            Console.Error.WriteLine($"Diagnosis failed ({e.GetType().Name}). Check the database copy and report destination.");
            Environment.ExitCode = 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static bool IsPrivateReportPath(string outputPath, DirectoryInfo parent)
    {
        if (!Path.GetExtension(outputPath).Equals(".json", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(outputPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        for (DirectoryInfo? dir = parent; dir != null; dir = dir.Parent)
        {
            if ((dir.Exists && dir.LinkTarget != null) || File.Exists(Path.Combine(dir.FullName, "LumaLyrics.slnx")))
                return false;
        }
        return true;
    }

    private static bool TryParse(string[] args, out int limit, out string? bucket)
    {
        limit = 0;
        bucket = null;
        if (args.Length < 3 || args.Skip(1).Take(2).Any(value =>
            string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)))
            return false;

        for (int i = 3; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) return false;
            string value = args[i + 1];
            switch (args[i])
            {
                case "--limit" when limit == 0:
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit <= 0)
                        return false;
                    break;
                case "--bucket" when bucket == null:
                    if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return false;
                    bucket = value;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }
}
