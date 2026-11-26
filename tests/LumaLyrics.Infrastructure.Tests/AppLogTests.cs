using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AppLogTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("luma-synthetic-log-");
    static readonly DateTimeOffset Start = new(2032, 4, 5, 6, 7, 8, TimeSpan.Zero);

    [Fact]
    public void ConcurrentWritesKeepEveryEntryOnItsOwnLine()
    {
        var log = new AppLog(root.FullName, clock: () => Start);
        Parallel.For(0, 6, writer =>
        {
            for (int i = 0; i < 60; i++)
                log.Info("Concurrent", $"entry-{writer}-{i}");
        });

        string[] lines = File.ReadAllLines(log.CurrentLogPath);
        Assert.Equal(360, lines.Length);
        Assert.All(lines, line => Assert.Matches(@"^2032-04-05T06:07:08\.0000000\+00:00 \[INFO\] \[Concurrent\] \[T\d+\] entry-\d+-\d+$", line));
        Assert.Equal(360, lines.Distinct().Count());
        for (int writer = 0; writer < 6; writer++)
            for (int i = 0; i < 60; i++)
                Assert.Contains(lines, line => line.EndsWith($"] entry-{writer}-{i}", StringComparison.Ordinal));
    }

    [Fact]
    public void RotationUsesUtf8ByteSizesAndResumesAcrossSessions()
    {
        const long fileLimit = 160;
        var log = new AppLog(root.FullName, fileLimit, clock: () => Start);
        string message = new('界', 25);
        log.Info("Size", message);
        Assert.EndsWith("app-20320405.log", log.CurrentLogPath);
        log.Info("Size", message);
        Assert.EndsWith("app-20320405-01.log", log.CurrentLogPath);

        var resumed = new AppLog(root.FullName, fileLimit, clock: () => Start);
        resumed.Info("Size", message);
        Assert.EndsWith("app-20320405-02.log", resumed.CurrentLogPath);
        foreach (var file in new DirectoryInfo(log.LogDirectory).GetFiles())
        {
            Assert.InRange(file.Length, 1, fileLimit);
            Assert.EndsWith(message, Assert.Single(File.ReadAllLines(file.FullName)));
        }
    }

    [Fact]
    public void FirstWriteCanReuseAnExistingUnderCapSegment()
    {
        var log = new AppLog(root.FullName, maxFileBytes: 256, clock: () => Start);
        Directory.CreateDirectory(log.LogDirectory);
        File.WriteAllText(log.CurrentLogPath, new string('x', 256));
        string second = Path.Combine(log.LogDirectory, "app-20320405-01.log");
        File.WriteAllText(second, "synthetic record" + Environment.NewLine);
        log.Info("Restart", "short");
        Assert.Equal(second, log.CurrentLogPath);
        Assert.Equal(2, File.ReadAllLines(second).Length);
    }

    [Fact]
    public void RetentionRunsAtFileChangesAndLeavesUnrelatedFilesAlone()
    {
        DateTimeOffset now = Start;
        var log = new AppLog(root.FullName, maxAppFiles: 2, maxCrashFiles: 2, clock: () => now);
        Directory.CreateDirectory(log.LogDirectory);
        string[] unrelated = ["library-import-01.jsonl", "app-worker.err", "crash-worker.log.bak", "app-worker.logx", "other.log"];
        foreach (string name in unrelated) Seed(name, -8);
        for (int i = 1; i <= 3; i++)
        {
            Seed($"app-2032040{i}.log", i - 9);
            Seed($"crash-2032040{i}.log", i - 9);
        }

        log.Info("Retention", "first write");
        Assert.Equal(["app-20320403.log", "app-20320405.log"], Names("app-*.log"));
        Assert.Equal(["crash-20320402.log", "crash-20320403.log"], Names("crash-*.log"));
        Seed("app-20320401.log", -10);
        Seed("crash-20320401.log", -10);
        log.Warn("Retention", "same active file");
        Assert.Equal(3, Names("app-*.log").Length);
        Assert.Equal(3, Names("crash-*.log").Length);

        now = now.AddDays(1);
        log.WriteCrash("SyntheticSource", new InvalidOperationException("diagnostic failure"));
        Assert.Equal(["app-20320405.log", "app-20320406.log"], Names("app-*.log"));
        Assert.Equal(["crash-20320403.log", "crash-20320406.log"], Names("crash-*.log"));
        foreach (string name in unrelated)
            Assert.Equal("synthetic artifact", File.ReadAllText(Path.Combine(log.LogDirectory, name)));

        void Seed(string name, int age)
        {
            string path = Path.Combine(log.LogDirectory, name);
            File.WriteAllText(path, "synthetic artifact");
            File.SetLastWriteTimeUtc(path, new DateTime(2000, 1, 20, 0, 0, 0, DateTimeKind.Utc).AddDays(age));
        }

        string[] Names(string pattern) => new DirectoryInfo(log.LogDirectory).GetFiles(pattern)
            .Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void AppRolloverRetainsTheNewestCrashFileByWriteTime()
    {
        DateTimeOffset now = Start;
        var log = new AppLog(root.FullName, maxCrashFiles: 1, clock: () => now);
        log.WriteCrash("SyntheticPrevious", null);
        string previous = Path.Combine(log.LogDirectory, "crash-20320405.log");
        File.SetLastWriteTimeUtc(previous, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        string latest = Path.Combine(log.LogDirectory, "crash-20320406.log");
        File.WriteAllText(latest, "synthetic external record");
        now = now.AddDays(2);
        log.Info("Retention", "date rollover");
        Assert.False(File.Exists(previous));
        Assert.True(File.Exists(latest));
    }

    [Fact]
    public void CrashUsesUtcAndIsAlsoAvailableInSessionAndApplicationLog()
    {
        DateTimeOffset now = Start.ToOffset(TimeSpan.FromHours(-9));
        var log = new AppLog(root.FullName, maxCrashFiles: 1, clock: () => now);
        log.WriteCrash("SyntheticDispatcher", new InvalidOperationException("outer\nmessage"), "line1\rline2");
        var issue = Assert.Single(log.RecentIssues());
        Assert.Equal(AppLogLevel.Error, issue.Level);
        Assert.Equal(TimeSpan.Zero, issue.TimestampUtc.Offset);
        Assert.Contains("SyntheticDispatcher | line1 | line2 | InvalidOperationException: outer | message", issue.Message);
        string crashPath = Path.Combine(root.FullName, "logs", "crash-20320405.log");
        Assert.Equal(issue.ToString(), Assert.Single(File.ReadAllLines(crashPath)));
        Assert.Equal(issue.ToString(), Assert.Single(File.ReadAllLines(log.CurrentLogPath)));

        now = now.AddDays(1);
        log.Info("Normal", "new day before crash");
        log.WriteCrash("SyntheticDomain", null, "IsTerminating=True");
        Assert.False(File.Exists(crashPath));
        Assert.Equal("crash-20320406.log", Assert.Single(new DirectoryInfo(log.LogDirectory).GetFiles("crash-*.log")).Name);
    }

    [Fact]
    public void RecentIssuesKeepsTheLastFiftyInWriteOrderAndReturnsAnIndependentSnapshot()
    {
        var log = new AppLog(root.FullName, clock: () => Start);
        for (int i = 0; i < 55; i++)
        {
            if (i % 2 == 0) log.Warn("Issue", $"item-{i}");
            else log.Error("Issue", $"item-{i}");
            log.Info("Routine", "status");
        }
        var snapshot = log.RecentIssues();
        log.Warn("Issue", "later");
        Assert.Equal(Enumerable.Range(5, 50).Select(i => $"item-{i}"), snapshot.Select(entry => entry.Message));
        Assert.All(snapshot, entry => Assert.True(entry.Level is AppLogLevel.Warn or AppLogLevel.Error));
        Assert.Equal("later", log.RecentIssues()[^1].Message);
    }

    [Fact]
    public void ExceptionContainsBoundedMessagesAndAtMostTwelveSourceFreeFrames()
    {
        var log = new AppLog(root.FullName, clock: () => Start);
        var exception = Assert.Throws<InvalidOperationException>(() => ThrowNested(20));
        log.Error("Synthetic\nCategory", "action\r\nfailed", exception);
        var issue = Assert.Single(log.RecentIssues());
        Assert.Contains("action | failed | InvalidOperationException: outer | message", issue.Message);
        Assert.Contains("Inner: ArgumentException: inner | message", issue.Message);
        Assert.Equal(12, issue.Message.Split(" | at ").Length - 1);
        Assert.DoesNotContain(".cs:", issue.Message);
        Assert.Equal("Synthetic | Category", issue.Category);
        Assert.Equal(issue.ToString(), Assert.Single(File.ReadAllLines(log.CurrentLogPath)));

        string taskError = AppLog.FormatException(new AggregateException(exception));
        Assert.Contains(nameof(ThrowNested), taskError);
        Assert.Contains("Inner: InvalidOperationException: outer | message", taskError);
        var longError = new Exception(new string('界', 4000), new Exception(new string('語', 4000)));
        Assert.InRange(Encoding.UTF8.GetByteCount(AppLog.FormatException(longError)), 1, 2048);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    static void ThrowNested(int remaining)
    {
        if (remaining == 0) throw new InvalidOperationException("outer\rmessage", new ArgumentException("inner\nmessage"));
        ThrowNested(remaining - 1);
        GC.KeepAlive(remaining);
    }

    [Fact]
    public void CredentialsAndParserPayloadsStayOutOfFilesAndIssues()
    {
        var log = new AppLog(root.FullName);
        const string marker = "synthetic-sensitive-marker";
        log.Warn("Request", $"Authorization: Bearer {marker}");
        log.Error("Request", "failed", new Exception($"https://example.invalid/?token={marker}"));
        log.WriteCrash("Parser", new JsonException(marker));
        log.WriteCrash("Parser", new XmlException(marker));
        foreach (var issue in log.RecentIssues()) Assert.DoesNotContain(marker, issue.ToString());
        foreach (var file in Directory.GetFiles(log.LogDirectory)) Assert.DoesNotContain(marker, File.ReadAllText(file));
    }

    [Fact]
    public void FailedDiskWritesPreserveIssuesAndSubsequentWritesCanRecover()
    {
        var log = new AppLog(root.FullName, clock: () => Start);
        File.WriteAllText(log.LogDirectory, "synthetic obstruction");
        log.Warn("Storage", "first");
        log.WriteCrash("Synthetic", null);
        Assert.Equal(2, log.RecentIssues().Count);
        File.Delete(log.LogDirectory);
        log.Info("Storage", "recovered");
        Assert.EndsWith("recovered", Assert.Single(File.ReadAllLines(log.CurrentLogPath)));
    }

    [Fact]
    public void DebugIsOptInAndStartupIncludesTheSelectedConfiguration()
    {
        var log = new AppLog(root.FullName);
        log.Debug("Trace", "disabled");
        Assert.False(Directory.Exists(log.LogDirectory));
        log.LogStartup("0.0-synthetic", 999, true);
        log.Debug("Trace", "enabled");
        string[] lines = File.ReadAllLines(log.CurrentLogPath);
        Assert.Equal(2, lines.Length);
        foreach (var field in new[] { "Version=0.0-synthetic", "OS=", "PolicyVersion=999", "Verbose=True", $"DataDir={root.FullName}" })
            Assert.Contains(field, lines[0]);
        Assert.Contains("[DEBUG] [Trace]", lines[1]);
        Assert.Empty(log.RecentIssues());
    }

    [Fact]
    public void VerboseDiagnosticsIsOptInForNewAndLegacySettingsAndRoundTrips()
    {
        var store = new SettingsStore(root.FullName);
        Assert.False(new AppSettings().VerboseDiagnostics);
        Assert.False(store.Load().VerboseDiagnostics);
        File.WriteAllText(Path.Combine(root.FullName, "settings.json"), "{}");
        var settings = store.Load();
        Assert.False(settings.VerboseDiagnostics);
        foreach (bool enabled in new[] { true, false })
        {
            settings.VerboseDiagnostics = enabled;
            store.Save(settings);
            Assert.Equal(enabled, new SettingsStore(root.FullName).Load().VerboseDiagnostics);
        }
    }

    [Fact]
    public void SummaryReplacesNestedPathsInKeysValuesAndIssues()
    {
        char slash = Path.DirectorySeparatorChar;
        var log = new AppLog(root.FullName + slash, clock: () => Start) { VerboseEnabled = true };
        string profile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var status = new Dictionary<string, string?>();
        foreach (var (directory, alias) in new[] { (root.FullName, "<DataDir>"), (profile, "<UserProfile>"), (temp, "<Temp>") })
        {
            status[$"Location {directory}"] = $"{directory}{slash}synthetic";
            Assert.Equal(alias + slash, log.Sanitize(directory + slash));
            if (OperatingSystem.IsWindows())
                Assert.Equal(alias + "/synthetic", log.Sanitize(directory.ToUpperInvariant().Replace('\\', '/') + "/synthetic"));
        }
        log.Warn("Synthetic", "excluded early issue");
        log.Warn("Synthetic", $"file {root.FullName}{slash}fixture");
        log.Error("Synthetic", "late issue");
        status["Synthetic detail"] = "status\r\nAuthorization: Bearer synthetic-secret-value";
        status["Access-Token"] = "synthetic-private-value";
        string summary = log.BuildSanitizedSummary("0.0-synthetic", 987, status, 2);
        foreach (string alias in new[] { "<DataDir>", "<UserProfile>", "<Temp>" })
            Assert.Contains($"Location {alias}: {alias}{slash}synthetic", summary);
        foreach (string directory in new[] { root.FullName, profile, temp })
            Assert.DoesNotContain(directory, summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AppVersion: 0.0-synthetic", summary);
        Assert.Contains($"OS: {Environment.OSVersion}", summary);
        Assert.Contains("PolicyVersion: 987", summary);
        Assert.Contains("VerboseDiagnostics: True", summary);
        Assert.Contains("LogFile: app-20320405.log", summary);
        Assert.Contains($"[WARN] [Synthetic] file <DataDir>{slash}fixture", summary);
        Assert.Contains("[ERROR] [Synthetic] late issue", summary);
        Assert.DoesNotContain("excluded early issue", summary);
        Assert.DoesNotContain("synthetic-secret-value", summary);
        Assert.Contains("Access-Token: [redacted]", summary);
        Assert.DoesNotContain("synthetic-private-value", summary);
    }

    [Fact]
    public void SummaryShowsAnEmptyIssueListAndDefaultsToTheLatestTwenty()
    {
        var log = new AppLog(root.FullName);
        var status = new Dictionary<string, string?> { ["Synthetic status"] = null };
        Assert.Contains("(none)", log.BuildSanitizedSummary("0", 1, status));
        for (int i = 0; i < 21; i++)
            log.Warn("Synthetic", $"issue-{i:D2}");
        string summary = log.BuildSanitizedSummary("0", 1, status);
        Assert.Equal(20, summary.Split("[WARN]").Length - 1);
        Assert.DoesNotContain("issue-00", summary);
        Assert.Contains("issue-20", summary);
        Assert.Contains("(none)", log.BuildSanitizedSummary("0", 1, status, 0));
    }

    public void Dispose() => root.Delete(true);
}
