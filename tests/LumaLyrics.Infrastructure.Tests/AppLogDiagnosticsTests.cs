namespace LumaLyrics.Infrastructure.Tests;

public sealed class AppLogDiagnosticsTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("luma-synthetic-diagnostics-");
    static readonly DateTimeOffset Start = new(2032, 4, 5, 6, 7, 8, TimeSpan.Zero);

    [Fact]
    public void FilteredExportAlsoRedactsChineseMetadata()
    {
        var log=CreateLog();log.Info("Synthetic","歌名：OWN PRIVATE SONG");log.Warn("Synthetic","Own safe remainder");
        var result=log.ReadFilteredLines();
        var exported=log.BuildRedactedLogExport(result.Lines);
        Assert.DoesNotContain("OWN PRIVATE SONG",exported);
        Assert.Contains("Own safe remainder",exported);
    }

    [Fact]
    public void ListFilesPutsActiveLogFirstThenSortsByWriteTimeAndName()
    {
        var log = CreateLog();
        Assert.Empty(log.ListFiles());
        log.Info("App", "active");
        File.SetLastWriteTimeUtc(log.CurrentLogPath, Start.UtcDateTime.AddDays(-2));
        Seed(log, "app-older.log", "old", -1);
        Seed(log, "crash-b.log", "new", 0);
        Seed(log, "crash-a.log", "new", 0);
        Seed(log, "other.log", "unrelated", 1);

        var files = log.ListFiles();
        Assert.Equal([Path.GetFileName(log.CurrentLogPath), "crash-b.log", "crash-a.log", "app-older.log"],
            files.Select(file => file.Name));
        Assert.Equal([false, true, true, false], files.Select(file => file.IsCrash));
        Assert.Equal(3L, files[1].SizeBytes);
        Assert.Equal(Start, files[1].LastWriteUtc);
    }

    [Theory]
    [InlineData(AppLogLevel.Debug, 4, "[DEBUG]")]
    [InlineData(AppLogLevel.Info, 3, "[INFO]")]
    [InlineData(AppLogLevel.Warn, 2, "[WARN]")]
    [InlineData(AppLogLevel.Error, 1, "[ERROR]")]
    public void ReadFilteredLinesUsesMinimumLevelAndIgnoresUnrecognizedTags(
        AppLogLevel minimum, int expected, string firstTag)
    {
        var log = WriteLevels();
        File.AppendAllLines(log.CurrentLogPath, ["unknown [TRACE] [INFO]", ""]);
        var (lines, total, truncated) = log.ReadFilteredLines(minLevel: minimum);

        Assert.Equal(expected, total);
        Assert.Equal(expected, lines.Count);
        Assert.Contains(firstTag, lines[0]);
        Assert.False(truncated);
    }

    [Fact]
    public void ReadFilteredLinesTrimsKeywordAndReturnsOnlyTheLatestMatches()
    {
        var log = WriteLevels();
        var (lines, total, truncated) = log.ReadFilteredLines(keyword: "  mAtCh  ", maxLines: 2);

        Assert.Equal(3, total);
        Assert.True(truncated);
        Assert.Collection(lines, line => Assert.EndsWith("match warning", line),
            line => Assert.EndsWith("MATCH error", line));
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("../app-secret.log")]
    [InlineData("..\\crash-secret.log")]
    [InlineData("other.log")]
    [InlineData("app-missing.log")]
    public void ReadFilteredLinesRejectsInvalidOrMissingFiles(string name)
    {
        var log = WriteLevels();
        File.WriteAllText(Path.Combine(root.FullName, "secret.txt"), "private");
        File.WriteAllText(Path.Combine(root.FullName, "app-secret.log"), "private");
        Seed(log, "other.log", "unrelated", 0);

        var (lines, total, truncated) = log.ReadFilteredLines(name);

        Assert.Empty(lines);
        Assert.Equal(0, total);
        Assert.False(truncated);
    }

    [Fact]
    public void ReadFilteredLinesSkipsTheLineAtTheByteCutoff()
    {
        var log = CreateLog();
        log.Warn("App", new string('x', 1500));
        log.Info("App", "complete entry");

        var (lines, total, truncated) = log.ReadFilteredLines(maxReadBytes: 1024);

        Assert.EndsWith("complete entry", Assert.Single(lines));
        Assert.Equal(1, total);
        Assert.True(truncated);
    }

    [Fact]
    public void ClearLogsDeletesLogFilesAndRecreatesTheCurrentLog()
    {
        var log = CreateLog();
        log.WriteCrash("Synthetic", new InvalidOperationException("prior issue"));
        Seed(log, "app-older.log", "old log", -1);
        string unrelated = Seed(log, "other.log", "keep", 0);

        Assert.Equal(3, log.ClearLogs());
        Assert.Empty(log.RecentIssues());
        Assert.Equal(Path.GetFileName(log.CurrentLogPath), Assert.Single(log.ListFiles()).Name);
        Assert.EndsWith("Logs cleared.", Assert.Single(File.ReadAllLines(log.CurrentLogPath)));
        Assert.Equal("keep", File.ReadAllText(unrelated));
    }

    [Fact]
    public void BuildDiagnosticBundleIncludesSanitizedSummaryAndNewestCrashTails()
    {
        var log = CreateLog();
        log.Info("App", new string('x', 1500));
        log.Info("App", "current message");
        Seed(log, "crash-old.log", "omitted crash", -2);
        Seed(log, "crash-second.log", "2032-04-05T06:07:08.0000000+00:00 [ERROR] [Crash] [T1] second crash", -1);
        Seed(log, "crash-newest.log", new string('y', 1500) + "\n2032-04-05T06:07:08.0000000+00:00 [ERROR] [Crash] [T1] latest crash", 0);

        string bundle = log.BuildDiagnosticBundle("Example summary  \n", maxAppLogBytes: 1024,
            maxCrashFilesToInclude: 2, maxCrashBytesEach: 1024);

        Assert.StartsWith("Example summary" + Environment.NewLine, bundle);
        Assert.Contains($"=== Current Log ({Path.GetFileName(log.CurrentLogPath)}) ===", bundle);
        Assert.Contains("current message", bundle);
        Assert.Contains("=== Crash Log (crash-newest.log) ===", bundle);
        Assert.Contains("latest crash", bundle);
        Assert.Contains("=== Crash Log (crash-second.log) ===", bundle);
        Assert.Contains("second crash", bundle);
        Assert.DoesNotContain("omitted crash", bundle);
        Assert.DoesNotContain(new string('x', 20), bundle);
        Assert.DoesNotContain(new string('y', 20), bundle);
        Assert.Equal(2, bundle.Split("(truncated)").Length - 1);
        Assert.True(bundle.IndexOf("latest crash", StringComparison.Ordinal) <
            bundle.IndexOf("second crash", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildDiagnosticBundleHandlesMissingAndEmptyLogs()
    {
        var log = CreateLog();
        Assert.Contains("(unavailable)", log.BuildDiagnosticBundle("Example summary"));
        Seed(log, Path.GetFileName(log.CurrentLogPath), "", 0);
        Assert.Contains("(empty)", log.BuildDiagnosticBundle("Example summary"));
    }

    [Fact]
    public void FilteredExportRedactsEveryLineWithoutLosingFollowingSafeEntries()
    {
        var log=CreateLog();
        Directory.CreateDirectory(log.LogDirectory);
        string prefix="2032-04-05T06:07:08.0000000+00:00 [WARN] [Synthetic] [T1] ";
        File.WriteAllLines(log.CurrentLogPath,
        [
            prefix+"match DataDir="+root.FullName,
            prefix+"match username=private-user@example.invalid",
            prefix+"match unknown drive X:\\private folder\\secret.lrc",
            prefix+"match raw token=private-credential",
            prefix+"match nested path "+Path.Combine(root.FullName,"private title.txt"),
            prefix+"match track=private metadata",
            "malformed match private fragment",
            prefix+"match remaining safe line",
            prefix+"not selected"
        ]);
        var result=log.ReadFilteredLines(minLevel:AppLogLevel.Warn,keyword:"match");
        Assert.Equal(7,result.TotalMatched); // malformed record has no valid level
        string export=log.BuildRedactedLogExport(result.Lines);
        Assert.Equal(7,export.Split(Environment.NewLine).Length);
        Assert.Contains("<DataDir>",export);
        Assert.Contains("[redacted]",export);
        Assert.Contains("remaining safe line",export);
        Assert.DoesNotContain(root.FullName,export,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-",export);
        Assert.DoesNotContain("private folder",export);
        Assert.DoesNotContain("private title",export);
        Assert.DoesNotContain("private metadata",export);
        Assert.DoesNotContain("not selected",export);
        Assert.Equal("[redacted]",log.RedactLogLineForExport("malformed match private fragment"));
        Assert.Empty(log.BuildRedactedLogExport([]));
        string bundle=log.BuildDiagnosticBundle("Summary");
        Assert.Contains("remaining safe line",bundle);
        Assert.DoesNotContain("private metadata",bundle);
        Assert.DoesNotContain("malformed match private fragment",bundle);
    }

    [Fact]
    public void ExplicitPublicMetadataIsBoundedAndSafe()
    {
        var log=CreateLog();
        Assert.Equal("Own Catalogue Title",log.SanitizePublicMetadata("Own Catalogue Title"));
        Assert.DoesNotContain("private.txt",log.SanitizePublicMetadata("Own Title X:\\hidden\\private.txt"));
        Assert.DoesNotContain("private-token",log.SanitizePublicMetadata("Own Title token=private-token"));
        Assert.DoesNotContain("example.invalid",log.SanitizePublicMetadata("Own Title https://example.invalid"));
        Assert.DoesNotContain("\n",log.SanitizePublicMetadata("Own Title\nOther"));
        Assert.True(log.SanitizePublicMetadata(new string('x',1000)).Length<=384);
    }

    [Fact]
    public void DiagnosticBundleRetainsPreviousTransactionAndRedactsRecentIssueDetails()
    {
        var log = CreateLog();
        log.Warn("NetEase", @"network status=503 hidden location X:\private\lyrics.txt");
        Seed(log, "app-previous.log", "2032-04-04T06:07:08.0000000+00:00 [DEBUG] [NetEase] [T1] event=anchor-result reason=full-directory-mismatch selectedId=123", -1);
        string summary = log.BuildSanitizedSummary("test", 1, new Dictionary<string,string?>());
        string bundle = log.BuildDiagnosticBundle(summary);
        Assert.Contains("network status=503", bundle);
        Assert.DoesNotContain("private\\lyrics.txt", bundle);
        Assert.Contains("=== Previous Log (app-previous.log) ===", bundle);
        Assert.Contains("event=anchor-result reason=full-directory-mismatch selectedId=123", bundle);
    }
    AppLog CreateLog() => new(root.FullName, clock: () => Start);

    AppLog WriteLevels()
    {
        var log = CreateLog();
        log.VerboseEnabled = true;
        log.Debug("App", "match debug");
        log.Info("App", "info");
        log.Warn("App", "match warning");
        log.Error("App", "MATCH error");
        return log;
    }

    static string Seed(AppLog log, string name, string content, int days)
    {
        Directory.CreateDirectory(log.LogDirectory);
        string path = Path.Combine(log.LogDirectory, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, Start.UtcDateTime.AddDays(days));
        return path;
    }

    public void Dispose() => root.Delete(true);
}
