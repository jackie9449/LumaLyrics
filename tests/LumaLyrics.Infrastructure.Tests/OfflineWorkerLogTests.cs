using System.Text;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class OfflineWorkerLogTests
{
    [Fact]
    public async Task MissingModelLogsOperationWithoutInputAndAllowsRetry()
    {
        string root = Path.Combine(Path.GetTempPath(), $"synthetic-worker-{Guid.NewGuid():N}");
        try
        {
            var log = new AppLog(root);
            var installation = new ArgosInstallation(Path.Combine(root, "synthetic-tools"));
            await using var engine = new ArgosEngine(installation, log);
            string[] groups = ["SYNTHETIC_PRIVATE_GROUP_A", "SYNTHETIC_PRIVATE_GROUP_B"];
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.TranslateAsync(groups, "fr", cancelled.Token));
            Assert.Empty(log.RecentIssues());

            await Assert.ThrowsAsync<InvalidDataException>(() => engine.TranslateAsync(groups, "fr", default));
            var entry = Assert.Single(log.RecentIssues());
            Assert.Equal(AppLogLevel.Error, entry.Level);
            Assert.Equal("OfflineTranslation", entry.Category);
            Assert.Contains("Language=fr Lines=2", entry.Message);
            Assert.Contains("ExitCode=unavailable", entry.Message);
            Assert.Contains("Stderr=empty", entry.Message);
            string disk = File.ReadAllText(log.CurrentLogPath);
            Assert.DoesNotContain("[DEBUG]", disk);
            foreach (string group in groups) Assert.DoesNotContain(group, disk);

            log.VerboseEnabled = true;
            await Assert.ThrowsAsync<InvalidDataException>(() => engine.TranslateAsync(groups, "de", default));
            Assert.Equal(2, log.RecentIssues().Count);
            disk = File.ReadAllText(log.CurrentLogPath);
            Assert.Contains("[DEBUG] [OfflineTranslation]", disk);
            Assert.Matches(@"worker=failed engine=Argos sourceLanguage=de lines=2 elapsedMs=\d+", disk);
            foreach (string group in groups) Assert.DoesNotContain(group, disk);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StderrDrainsToEndAndRetainsOnlyKnownDiagnosticsFromFinalFourKiB()
    {
        string text = "ImportError: SYNTHETIC_PRIVATE_CREDENTIAL\n" + new string('界', 24000) +
                      "\nSYNTHETIC_PRIVATE_GROUP\nRuntimeError: SYNTHETIC_PRIVATE_TRANSLATION\r\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        Assert.Equal("RuntimeError", await WorkerStandardError.DrainAsync(stream, default));
        Assert.Equal(stream.Length, stream.Position);
    }
}
