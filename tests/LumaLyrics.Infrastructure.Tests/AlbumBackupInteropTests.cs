using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
using static LumaLyrics.Infrastructure.AlbumLyricSource;
using static LumaLyrics.Infrastructure.AlbumSourceApplyMode;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AlbumBackupInteropTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("luma-album-backup-");
    private static readonly Track AlbumATrack1 = new("Harbor Song", "Artist A", "Album A", 10000);
    private static readonly Track AlbumATrack2 = new("Night Ferry", "Artist A", "Album A", 10000);
    private static readonly Track AlbumATrack3 = new("Dawn Break", "Artist A", "Album A", 10000);
    private static readonly Track AlbumBTrack1 = new("City Rain", "Artist B", "Album B", 10000);
    private const string Raw = "[00:01]We sail home\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    private const string Other = "[00:01]We sail away\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    private const string Chinese = "[00:01]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:08]星光为我们引路";

    private static LyricsDocument Parse(string raw) => new LrcParser().Parse(raw);
    private static TranslationCandidate Net(Track t, string raw = Raw) =>
        new(42, t, raw, Chinese, "https://example.org/own") { CatalogAlbumId = 55 };
    private static ChineseTranslation Text(string raw = Raw) =>
        TranslationAlignment.Align(Parse(raw), Parse(raw), Parse(Chinese), "test", "https://example.org/own")!;

    private sealed class Stub : ITranslationProvider, ILyricsProvider
    {
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track t, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TranslationCandidate>>([Net(t)]);
        Task<IReadOnlyList<LyricsCandidate>> ILyricsProvider.LookupAsync(Track t, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    }

    private string Dir(string name) => Path.Combine(folder.FullName, name);

    [Fact]
    public async Task ExportAndRestoreRoundTripPreservesAllFiveAlbumTablesAndCrossDbConsistency()
    {
        string source = Dir("source");
        Directory.CreateDirectory(source);
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
        using (var translations = new TranslationRepository(source))
        using (var stub = new DisposableStub())
        {
            var applier = new AlbumSourceApplier(source, stub.Provider, stub.Lookup);
            var seed = await applier.ApplySeedLyricsAsync(AlbumATrack1, Net(AlbumATrack1).OriginalCandidate, LyricsAndTranslation, default);
            Assert.True(seed.Updated);
            var batchPref = translations.UpsertPreference(AlbumATrack1, new AlbumCatalogResult(55, "Album A", "Artist A", [AlbumATrack1, AlbumATrack2, AlbumATrack3]),
                NetEase, NetEase, true, true);
            var batch = await applier.ApplyTrackForBatchAsync(AlbumATrack2, new(batchPref, LyricsAndTranslation), default);
            Assert.True(batch.Updated);
            await applier.RecordIndividualOverrideAsync(AlbumATrack3, true, Text(Raw).SourceHash);

            // Second local preference (no AppleAlbumId)
            translations.UpsertPreference(AlbumBTrack1, null, QqMusic, null, true, false);
        }

        // Runtime queue files must not be exported
        File.WriteAllText(Path.Combine(source, "album-apply-job.json"), "{}");
        File.WriteAllText(Path.Combine(source, "pending-individual-overrides.json"), "[]");

        string exported = Dir("exported");
        string zip = Dir("backup.lumalibrary.zip");
        var manifest = PersonalLibraryArchive.Export(source, exported);
        Assert.Equal(5, manifest.AlbumStateFileCount);
        foreach (var table in new[]
        {
            "AlbumAppliedBindings", "AlbumSourcePreferences", "AlbumSourceKnownTracks",
            "AlbumAppliedTranslations", "AlbumSourceAttempts"
        })
        {
            var path = Path.Combine(exported, "album-state", table + ".json");
            Assert.True(File.Exists(path), path);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(table, doc.RootElement.GetProperty("table").GetString());
            Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("rows").ValueKind);
        }
        Assert.DoesNotContain(manifest.Files, f => f.Path.Contains("album-apply-job") || f.Path.Contains("pending-individual-overrides"));

        PersonalLibraryArchive.CreateZip(exported, zip);
        Assert.Equal(5, PersonalLibraryArchive.Validate(zip).AlbumStateFileCount);

        string restored = Dir("restored");
        PersonalLibraryArchive.Restore(zip, restored);

        using var restoredLyrics = new LyricsRepository(Path.Combine(restored, "lyrics.db"), true);
        using var restoredTrans = new TranslationRepository(restored, true);
        Assert.Equal(2, restoredTrans.GetAllPreferences().Count);
        var prefA = restoredTrans.FindForTrack(AlbumATrack2)!;
        Assert.Equal(55, prefA.AppleAlbumId);
        Assert.Equal(NetEase, prefA.LyricsSource);
        Assert.Equal(NetEase, prefA.TranslationSource);
        Assert.Equal(QqMusic, restoredTrans.FindForTrack(AlbumBTrack1)!.LyricsSource);

        var binding1 = restoredLyrics.FindReadOnly(AlbumATrack1)!;
        var binding2 = restoredLyrics.FindReadOnly(AlbumATrack2)!;
        Assert.True(restoredLyrics.IsAlbumAppliedBinding(binding1.Id));
        Assert.True(restoredLyrics.IsAlbumAppliedBinding(binding2.Id));
        var active2 = restoredTrans.FindActive(AlbumATrack2, Parse(Raw))!;
        Assert.True(restoredTrans.IsAlbumAppliedTranslation(AlbumATrack2, Parse(Raw), active2.Revision));
        Assert.True(restoredTrans.HasAttempt(prefA, AlbumATrack3, null));
        Assert.True(restoredTrans.HasAttempt(prefA, AlbumATrack3, Text(Raw).SourceHash));
        var expectation = restoredTrans.CaptureAlbumExpectation(restoredLyrics, AlbumATrack2);
        Assert.True(expectation.Applied);
        Assert.False(expectation.IndividualTranslation);
    }

    [Fact]
    public void TamperingAlbumStateJsonIsRejectedEvenWhenManifestHashMatches()
    {
        string source = Dir("tamper-source");
        Directory.CreateDirectory(source);
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
        using (var translations = new TranslationRepository(source))
        {
            lyrics.Save(AlbumATrack1, Raw, "own", true);
            translations.UpsertPreference(AlbumATrack1, null, NetEase, null, true, false);
        }

        string exported = Dir("tamper-exported");
        PersonalLibraryArchive.Export(source, exported);

        string jsonPath = Path.Combine(exported, "album-state", "AlbumSourcePreferences.json");
        var node = JsonNode.Parse(File.ReadAllText(jsonPath))!.AsObject();
        node["rows"] = new JsonArray();
        var updatedBytes = Encoding.UTF8.GetBytes(node.ToJsonString());
        File.WriteAllBytes(jsonPath, updatedBytes);

        string manifestPath = Path.Combine(exported, PersonalLibraryManifest.FileName);
        var manifestNode = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        foreach (var file in manifestNode["files"]!.AsArray())
        {
            if (file!["path"]!.GetValue<string>() == "album-state/AlbumSourcePreferences.json")
            {
                file["sha256"] = Convert.ToHexString(SHA256.HashData(updatedBytes)).ToLowerInvariant();
                file["bytes"] = updatedBytes.Length;
            }
        }
        File.WriteAllText(manifestPath, manifestNode.ToJsonString());

        Assert.Throws<InvalidDataException>(() => PersonalLibraryArchive.Validate(exported));
        Assert.Throws<InvalidDataException>(() => PersonalLibraryArchive.Restore(exported, Dir("tamper-restored")));
    }

    [Fact]
    public void LegacyV2ArchiveWithoutAlbumStateStillValidatesAndRestores()
    {
        string source = Dir("legacy-source");
        Directory.CreateDirectory(source);
        using (var lyrics = new LyricsRepository(Path.Combine(source, "lyrics.db")))
        using (var translations = new TranslationRepository(source))
        {
            lyrics.Save(AlbumATrack1, Raw, "own", true);
            translations.UpsertPreference(AlbumATrack1, null, NetEase, null, true, false);
        }

        string exported = Dir("legacy-exported");
        PersonalLibraryArchive.Export(source, exported);

        Directory.Delete(Path.Combine(exported, "album-state"), true);
        string manifestPath = Path.Combine(exported, PersonalLibraryManifest.FileName);
        var manifestNode = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        var filtered = new JsonArray();
        foreach (var file in manifestNode["files"]!.AsArray())
        {
            if (file!["kind"]!.GetValue<string>() != "album-state")
                filtered.Add(file.DeepClone());
        }
        manifestNode["files"] = filtered;
        File.WriteAllText(manifestPath, manifestNode.ToJsonString());

        var validated = PersonalLibraryArchive.Validate(exported);
        Assert.Equal(0, validated.AlbumStateFileCount);
        PersonalLibraryArchive.Restore(exported, Dir("legacy-restored"));
        using var restoredLyrics = new LyricsRepository(Path.Combine(Dir("legacy-restored"), "lyrics.db"), true);
        Assert.Equal(Raw, restoredLyrics.FindReadOnly(AlbumATrack1)?.Raw);
    }

    [Fact]
    public async Task DesktopImportMergesAlbumPreferencesAndOverridesWithoutClobberingAndroidOrTransferringOwnership()
    {
        string desktop = Dir("desktop");
        string android = Dir("android");
        Directory.CreateDirectory(desktop);
        Directory.CreateDirectory(android);

        using (var lyrics = new LyricsRepository(Path.Combine(desktop, "lyrics.db")))
        using (var translations = new TranslationRepository(desktop))
        using (var stub = new DisposableStub())
        {
            var applier = new AlbumSourceApplier(desktop, stub.Provider, stub.Lookup);
            var prefA = translations.UpsertPreference(
                AlbumATrack1,
                new AlbumCatalogResult(55, "Album A", "Artist A", [AlbumATrack1, AlbumATrack2, AlbumATrack3]),
                NetEase, NetEase, true, true);
            Assert.True((await applier.ApplyTrackForBatchAsync(AlbumATrack1, new(prefA, LyricsAndTranslation), default)).Updated);
            await applier.RecordIndividualOverrideAsync(AlbumATrack2, true, Text(Raw).SourceHash);

            // Album B conflicts with Android's existing preference (Amll).
            translations.UpsertPreference(AlbumBTrack1, null, QqMusic, null, true, false);
        }

        // Seed Android with conflicting Album B preference and manual Track A3 lyrics/translation.
        using (var lyrics = new LyricsRepository(Path.Combine(android, "lyrics.db")))
        using (var translations = new TranslationRepository(android))
        {
            translations.UpsertPreference(AlbumBTrack1, null, Amll, null, true, false);
            lyrics.Save(AlbumATrack3, Other, "android-manual", true);
            translations.Save(AlbumATrack3, Text(Other), true);
        }

        string zip = Dir("desktop.lumalibrary.zip");
        PersonalLibraryArchive.ExportZip(desktop, zip);

        var first = DesktopLyricsImport.Import(zip, android);
        Assert.Equal(1, first.ImportedAlbumPreferences);
        Assert.Equal(1, first.SkippedAlbumPreferences);
        Assert.True(first.ImportedAlbumOverrides >= 2);

        using (var lyrics = new LyricsRepository(Path.Combine(android, "lyrics.db"), true))
        using (var translations = new TranslationRepository(android, true))
        using (var stub = new DisposableStub())
        {
            var prefA = translations.FindForTrack(AlbumATrack1)!;
            Assert.Equal(NetEase, prefA.LyricsSource);
            Assert.Equal(NetEase, prefA.TranslationSource);
            Assert.Equal(Amll, translations.FindForTrack(AlbumBTrack1)!.LyricsSource);
            Assert.True(translations.HasAttempt(prefA, AlbumATrack2, null));
            Assert.True(translations.HasAttempt(prefA, AlbumATrack2, Text(Raw).SourceHash));

            // Ownership is never transferred from desktop backup.
            var a1Binding = lyrics.FindReadOnly(AlbumATrack1)!;
            Assert.False(lyrics.IsAlbumAppliedBinding(a1Binding.Id));
            var a1Trans = translations.FindActive(AlbumATrack1, Parse(Raw))!;
            Assert.False(translations.IsAlbumAppliedTranslation(AlbumATrack1, Parse(Raw), a1Trans.Revision));

            // Existing Android manual track remains protected.
            Assert.Equal(Other, lyrics.FindReadOnly(AlbumATrack3)!.Raw);
            Assert.Equal(Text(Other).SourceHash, translations.FindActive(AlbumATrack3, Parse(Other))!.Record.Translation.SourceHash);
            var applier = new AlbumSourceApplier(android, stub.Provider, stub.Lookup);
            Assert.True((await applier.ApplyTrackForBatchAsync(AlbumATrack3, new(prefA, LyricsAndTranslation), default)).Protected);
        }

        // Repeat import is idempotent.
        var second = DesktopLyricsImport.Import(zip, android);
        Assert.Equal(0, second.ImportedAlbumPreferences);
        Assert.Equal(2, second.SkippedAlbumPreferences);
    }

    [Fact]
    public void DesktopImportHandlesLegacyDatabaseWithoutAlbumTables()
    {
        string desktop = Dir("legacy-db-src");
        string android = Dir("legacy-db-dst");
        Directory.CreateDirectory(desktop);
        using (var lyrics = new LyricsRepository(Path.Combine(desktop, "lyrics.db")))
        using (var translations = new TranslationRepository(desktop))
        {
            lyrics.Save(AlbumATrack1, Raw, "own", true);
            translations.Save(AlbumATrack1, Text(Raw), true);
        }
        using (var db = new SqliteConnection($"Data Source={Path.Combine(desktop, "translations.db")};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DROP TABLE AlbumSourcePreferences;DROP TABLE AlbumAppliedTranslations;DROP TABLE AlbumSourceAttempts;DROP TABLE AlbumSourceKnownTracks";
            cmd.ExecuteNonQuery();
        }

        var result = DesktopLyricsImport.Import(desktop, android);
        Assert.Equal(1, result.ImportedLyrics);
        Assert.Equal(1, result.ImportedTranslations);
        Assert.Equal(0, result.ImportedAlbumPreferences);
        Assert.Equal(0, result.SkippedAlbumPreferences);
        Assert.Equal(0, result.ImportedAlbumOverrides);
    }

    private sealed class DisposableStub : IDisposable
    {
        private readonly Stub stub = new();
        public CommunityTranslationLookup Lookup { get; }
        public ResilientLyricsProvider Provider { get; }
        public DisposableStub()
        {
            Lookup = new(stub);
            Provider = new(stub, stub, preferNetEase: true);
        }
        public void Dispose()
        {
            Provider.Dispose();
            Lookup.Dispose();
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        folder.Delete(true);
    }
}
