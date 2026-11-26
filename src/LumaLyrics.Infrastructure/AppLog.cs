using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace LumaLyrics.Infrastructure;

public enum AppLogLevel { Debug, Info, Warn, Error }

public sealed record AppLogEntry(DateTimeOffset TimestampUtc, AppLogLevel Level, string Category, int ThreadId, string Message)
{
    internal string Prefix => FormattableString.Invariant($"{TimestampUtc:O} [{Level.ToString().ToUpperInvariant()}] [{Category}] [T{ThreadId}] ");
    public override string ToString() => Prefix + Message;
}

public sealed class AppLog
{
    const int MessageBytes = 8192;
    const int ExceptionBytes = 2048;
    const int IssueLimit = 50;
    static readonly UTF8Encoding Utf8 = new(false);
    static readonly Regex SensitiveDetail = new(
        """\b(?:authorization|proxy-authorization|cookie|set-cookie|password|passwd|pwd|api[-_]?key|access[-_]?token|refresh[-_]?token|token|client[-_]?secret|secret|(?:synced|plain|translated)?lyrics|ttml|ocr)["']?\s*[:=]|\b(?:bearer|basic)\s+\S|\b[a-z][a-z0-9+.\-]*://|<(?:tt|p|span)\b|\[\d{1,3}:\d{2}[.\]:]""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    readonly object gate = new();
    readonly string root;
    readonly (string Pattern, string Alias)[] pathRedactions;
    readonly long maxFileBytes;
    readonly int maxAppFiles, maxCrashFiles;
    readonly Func<DateTimeOffset> clock;
    readonly Queue<AppLogEntry> issues = new(IssueLimit);
    bool verbose;
    string currentLogPath;
    string? activeDay, lastCrashPath;
    int activeIndex;

    public AppLog(string dataRoot, long maxFileBytes = 5 * 1024 * 1024, int maxAppFiles = 14,
        int maxCrashFiles = 10, Func<DateTimeOffset>? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAppFiles);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCrashFiles);
        root = dataRoot;
        var directories = new[]
        {
            (Path: dataRoot, Alias: "<DataDir>"),
            (Path: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Alias: "<UserProfile>"),
            (Path: Path.GetTempPath(), Alias: "<Temp>")
        };
        // Match nested directories before their parents, including when the data directory is under Temp.
        pathRedactions = directories
            .Where(item => !string.IsNullOrEmpty(item.Path))
            .Select(item => (Path: Path.TrimEndingDirectorySeparator(item.Path), item.Alias))
            .OrderByDescending(item => item.Path.Length)
            .Select(item => (OperatingSystem.IsWindows()
                ? string.Join(@"[\\/]", item.Path.Split(['\\', '/']).Select(Regex.Escape))
                : Regex.Escape(item.Path), item.Alias))
            .ToArray();
        this.maxFileBytes = maxFileBytes;
        this.maxAppFiles = maxAppFiles;
        this.maxCrashFiles = maxCrashFiles;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        currentLogPath = AppPath(Day(this.clock()), 0);
    }

    public string LogDirectory => Path.Combine(root, "logs");
    public string CurrentLogPath { get { lock (gate) return currentLogPath; } }
    public bool VerboseEnabled { get => Volatile.Read(ref verbose); set => Volatile.Write(ref verbose, value); }

    public void Debug(string category, string message)
    {
        if (!VerboseEnabled) return;
        Write(AppLogLevel.Debug, category, message);
    }

    public void Info(string category, string message) => Write(AppLogLevel.Info, category, message);
    public void Warn(string category, string message, Exception? ex = null) => Write(AppLogLevel.Warn, category, message, ex);
    public void Error(string category, string message, Exception? ex = null) => Write(AppLogLevel.Error, category, message, ex);

    public void LogStartup(string appVersion, int policyVersion, bool verbose)
    {
        VerboseEnabled = verbose;
        Info("Startup", $"Version={appVersion} OS={Environment.OSVersion} PolicyVersion={policyVersion} Verbose={verbose} DataDir={root}");
    }

    public void WriteCrash(string source, Exception? ex, string? detail = null) =>
        Write(AppLogLevel.Error, "Crash", detail is null ? source : $"{source} | {detail}", ex, crash: true);

    // Return a snapshot in write order so diagnostics can render it without holding the log lock.
    public IReadOnlyList<AppLogEntry> RecentIssues()
    {
        lock (gate) return issues.ToArray();
    }

    public string Sanitize(string? text)
    {
        string result = text ?? "";
        var options = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.None;
        foreach (var (pattern, alias) in pathRedactions)
            result = Regex.Replace(result, pattern, alias, options);
        return SingleLine(result, MessageBytes);
    }

    public string BuildSanitizedSummary(string appVersion, int policyVersion,
        IReadOnlyDictionary<string, string?> statusFields, int maxIssues = 20)
    {
        var summary = new StringBuilder();
        summary.AppendLine($"AppVersion: {Sanitize(appVersion)}");
        summary.AppendLine($"OS: {Environment.OSVersion}");
        summary.AppendLine($"PolicyVersion: {policyVersion.ToString(CultureInfo.InvariantCulture)}");
        summary.AppendLine($"VerboseDiagnostics: {VerboseEnabled}");
        summary.AppendLine($"LogFile: {Sanitize(Path.GetFileName(CurrentLogPath))}");
        foreach (var (key, value) in statusFields)
        {
            string label = Sanitize(key);
            string detail = SensitiveDetail.IsMatch(label + ":") ? "[redacted]" : Sanitize(value);
            summary.AppendLine($"{label}: {detail}");
        }

        summary.AppendLine("RecentIssues:");
        var recent = RecentIssues();
        int count = Math.Clamp(maxIssues, 0, recent.Count);
        if (count == 0) summary.AppendLine("(none)");
        for (int i = recent.Count - count; i < recent.Count; i++)
        {
            var entry = recent[i];
            summary.AppendLine($"[{entry.Level.ToString().ToUpperInvariant()}] [{Sanitize(entry.Category)}] {Sanitize(entry.Message)}");
        }
        return summary.ToString();
    }

    public static string FormatException(Exception ex)
    {
        var result = new StringBuilder(Describe(ex));
        if (ex.InnerException is { } inner) result.Append(" | Inner: ").Append(Describe(inner));
        var trace = new StackTrace(ex, false);
        if (trace.FrameCount == 0 && ex.InnerException is { } cause)
            trace = new StackTrace(cause, false);
        int bytes = Utf8.GetByteCount(result.ToString());
        for (int i = 0; i < Math.Min(12, trace.FrameCount); i++)
        {
            if (trace.GetFrame(i)?.GetMethod() is not { } method) continue;
            string frame = $" | at {method.DeclaringType?.FullName}.{method.Name}";
            bytes += Utf8.GetByteCount(frame);
            if (bytes > ExceptionBytes) break;
            result.Append(frame);
        }
        return Limit(result.ToString(), ExceptionBytes);
    }

    static string Describe(Exception ex)
    {
        // Parser messages and aggregate summaries can quote input documents or nested exceptions.
        string message = ex switch
        {
            JsonException json => $"Invalid JSON (line {json.LineNumber}, byte {json.BytePositionInLine})",
            XmlException xml => $"Invalid XML (line {xml.LineNumber}, position {xml.LinePosition})",
            AggregateException aggregate => $"{aggregate.InnerExceptions.Count} inner exception(s)",
            _ => ex.Message
        };
        return $"{ex.GetType().Name}: {SingleLine(message, 720)}";
    }

    static string SingleLine(string value, int maxBytes)
    {
        var bounded = Limit(value, maxBytes).ReplaceLineEndings(" | ").Replace('\0', ' ');
        var match = SensitiveDetail.Match(bounded);
        if (match.Success) bounded = bounded[..match.Index] + "[redacted]";
        return Limit(bounded, maxBytes);
    }

    static string Limit(string value, int maxBytes)
    {
        if (value.Length <= maxBytes && Utf8.GetByteCount(value) <= maxBytes) return value;
        if (maxBytes < 3) return "";
        int bytes = 0, chars = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > maxBytes - 3) break;
            chars += rune.Utf16SequenceLength;
        }
        return value[..chars] + "…";
    }

    void Write(AppLogLevel level, string category, string message, Exception? ex = null, bool crash = false)
    {
        lock (gate)
        {
            var timestamp = clock().ToUniversalTime();
            string safeMessage = SingleLine(message, ex is null ? MessageBytes : MessageBytes - ExceptionBytes - 3);
            if (ex is not null) safeMessage += " | " + FormatException(ex);
            var entry = new AppLogEntry(timestamp, level, SingleLine(category, 96), Environment.CurrentManagedThreadId, safeMessage);
            if (level >= AppLogLevel.Warn)
            {
                if (issues.Count == IssueLimit) issues.Dequeue();
                issues.Enqueue(entry);
            }
            string day = Day(timestamp);
            bool crashPathChanged = crash && AppendCrash(entry, day);
            bool appPathChanged = AppendApplication(entry, day);
            if (appPathChanged) Trim("app-*.log", maxAppFiles, currentLogPath);
            if (appPathChanged || crashPathChanged) Trim("crash-*.log", maxCrashFiles);
        }
    }

    bool AppendCrash(AppLogEntry entry, string day)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            string path = Path.Combine(LogDirectory, $"crash-{day}.log");
            File.AppendAllText(path, entry + Environment.NewLine, Utf8);
            bool changed = path != lastCrashPath;
            lastCrashPath = path;
            return changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    bool AppendApplication(AppLogEntry entry, string day)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            string prefix = entry.Prefix;
            int budget = (int)Math.Clamp(maxFileBytes - Utf8.GetByteCount(prefix + Environment.NewLine), 0, MessageBytes);
            string line = prefix + Limit(entry.Message, budget) + Environment.NewLine;
            int bytes = Utf8.GetByteCount(line);
            int index = activeDay == day ? activeIndex : 0;
            var file = new FileInfo(AppPath(day, index));
            while (file.Exists && file.Length > 0 && file.Length > maxFileBytes - bytes)
                file = new FileInfo(AppPath(day, ++index));

            File.AppendAllText(file.FullName, line, Utf8);
            bool changed = activeDay != day || activeIndex != index;
            activeDay = day;
            activeIndex = index;
            currentLogPath = AppPath(day, index);
            return changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static string Day(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    string AppPath(string day, int index) => Path.Combine(LogDirectory, index == 0
        ? $"app-{day}.log" : FormattableString.Invariant($"app-{day}-{index:D2}.log"));

    void Trim(string pattern, int keep, string? activePath = null)
    {
        try
        {
            var files = new DirectoryInfo(LogDirectory).GetFiles(pattern, new EnumerationOptions { MatchType = MatchType.Simple, AttributesToSkip = 0 });
            string? activeName = Path.GetFileName(activePath);
            foreach (var file in files.OrderByDescending(f => f.Name.Equals(activeName, StringComparison.OrdinalIgnoreCase))
                         .ThenByDescending(f => f.LastWriteTimeUtc)
                         .ThenByDescending(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.Ordinal).Skip(keep))
            {
                try { file.Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
