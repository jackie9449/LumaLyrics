using System.IO.Compression;
using System.Text.Json;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure;

public sealed record DesktopFontPreferences(string Font, string FontLanguage, LanguageFontPreferences LanguageFonts);

public sealed record DesktopImportResult(int ImportedLyrics, int SkippedLyrics, int ImportedTranslations,
    int SkippedTranslations, string SourceKind)
{
    public DesktopFontPreferences? ImportedFontPreferences { get; init; }
    public int ImportedAlbumPreferences { get; init; }
    public int SkippedAlbumPreferences { get; init; }
    public int ImportedAlbumOverrides { get; init; }
}

public static class DesktopLyricsImport
{
    private const long MaxEntryBytes = 512L * 1024 * 1024;
    private const long MaxArchiveBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxSettingsBytes = 1024 * 1024;

    public static DesktopImportResult Import(string sourcePath, string targetDataRoot, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string? staging = null;
        try
        {
            string kind;
            List<string> sources;
            string? settingsRoot = null;
            if (Directory.Exists(sourcePath))
            {
                kind = "directory";
                settingsRoot = sourcePath;
                sources = FindDatabases(sourcePath);
            }
            else
            {
                Span<byte> header = stackalloc byte[16];
                header.Clear();
                using (var stream = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (stream.ReadAtLeast(header, header.Length, false) < 4)
                        throw new InvalidDataException("桌面文件不完整。");
                }

                if (header.SequenceEqual("SQLite format 3\0"u8))
                {
                    kind = "sqlite";
                    sources = [sourcePath];
                }
                else if (header.StartsWith("PK\x03\x04"u8) || header.StartsWith("PK\x05\x06"u8)
                    || Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    kind = "zip";
                    staging = Path.Combine(Path.GetTempPath(), "LumaDesktopImport-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(staging);
                    ExtractDatabases(sourcePath, staging, token);
                    settingsRoot = staging;
                    sources = FindDatabases(staging);
                    if (sources.Count == 0)
                    {
                        var roots = Directory.GetDirectories(staging);
                        if (roots.Length == 1)
                        {
                            settingsRoot = roots[0];
                            sources = FindDatabases(roots[0]);
                        }
                    }
                }
                else throw new InvalidDataException("请选择桌面端 ZIP 备份或 SQLite 数据库。");
            }

            if (sources.Count == 0) throw new InvalidDataException("备份中没有歌词或译文数据库。");
            var databases = sources.Select(path =>
            {
                token.ThrowIfCancellationRequested();
                return Inspect(path);
            }).ToArray();

            PersonalLibraryArchive.EnsureOutsideSoftware(targetDataRoot);
            Directory.CreateDirectory(targetDataRoot);
            int importedLyrics = 0, skippedLyrics = 0, importedTranslations = 0, skippedTranslations = 0;
            int importedAlbumPrefs = 0, skippedAlbumPrefs = 0, importedAlbumOverrides = 0;
            foreach (var (path, lyrics, translations) in databases)
            {
                token.ThrowIfCancellationRequested();
                using var source = PersonalLibrarySnapshot.Open(path);
                if (lyrics)
                {
                    using var target = new LyricsRepository(Path.Combine(targetDataRoot, "lyrics.db"));
                    using var query = source.CreateCommand();
                    query.CommandText = """
                        SELECT t.Title,t.Artist,t.Album,t.Duration,d.Raw,COALESCE(d.Source,''),COALESCE(b.Manual,0),
                               COALESCE(d.Instrumental,0),COALESCE(d.Plain,0),d.ProviderJson,COALESCE(o.Offset,0)
                        FROM Tracks t JOIN TrackLyricsBindings b ON b.TrackId=t.Id
                        JOIN LyricsDocuments d ON d.Id=b.DocumentId LEFT JOIN SyncOffsets o ON o.BindingId=b.Id
                        ORDER BY t.Id
                        """;
                    using var rows = query.ExecuteReader();
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (target.MergeDesktop(ReadTrack(rows, 0), rows.GetString(4), rows.GetString(5), rows.GetBoolean(6),
                            rows.GetBoolean(7), rows.GetBoolean(8), rows.IsDBNull(9) ? null : rows.GetString(9), rows.GetDouble(10)))
                            importedLyrics++;
                        else skippedLyrics++;
                    }
                }

                if (translations)
                {
                    using var target = new TranslationRepository(targetDataRoot);
                    using var query = source.CreateCommand();
                    query.CommandText = "SELECT Title,Artist,Album,Duration,Content,Manual,Fingerprint,SourceHash FROM Translations";
                    using var rows = query.ExecuteReader();
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        var track = ReadTrack(rows, 0);
                        var translation = TranslationRepository.Read(rows.GetString(4));
                        if (TrackMetadata.FromAppleSession(track).Fingerprint != rows.GetString(6) || translation.SourceHash != rows.GetString(7))
                            throw new InvalidDataException("译文的曲目或原词哈希不匹配。");
                        if (target.MergeDesktop(track, translation, rows.GetBoolean(5))) importedTranslations++;
                        else skippedTranslations++;
                    }
                    if (LyricsSchemaLookup.HasTable(source, "AlbumSourcePreferences"))
                    {
                        var (imp, skip, ov) = MergeAlbumPreferences(source, target, token);
                        importedAlbumPrefs += imp;
                        skippedAlbumPrefs += skip;
                        importedAlbumOverrides += ov;
                    }
                }
            }
            return new(importedLyrics, skippedLyrics, importedTranslations, skippedTranslations, kind)
            {
                ImportedFontPreferences = settingsRoot is null ? null : ReadFontPreferences(settingsRoot, token),
                ImportedAlbumPreferences = importedAlbumPrefs,
                SkippedAlbumPreferences = skippedAlbumPrefs,
                ImportedAlbumOverrides = importedAlbumOverrides
            };
        }
        catch (Exception e) when (e is SqliteException or JsonException)
        {
            throw new InvalidDataException("无法读取桌面歌词数据库。", e);
        }
        finally
        {
            if (staging is not null && Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static (int Imported, int Skipped, int Overrides) MergeAlbumPreferences(
        SqliteConnection source, TranslationRepository target, CancellationToken token)
    {
        var prefs = new List<AlbumSourcePreference>();
        using (var query = source.CreateCommand())
        {
            query.CommandText = """
                SELECT AlbumKey,PreferenceId,Album,Artist,AppleAlbumId,LyricsSource,LyricsGeneration,
                       TranslationSource,TranslationGeneration,UpdatedUtc
                FROM AlbumSourcePreferences ORDER BY UpdatedUtc DESC
                """;
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                AlbumLyricSource? ParseSource(int i)
                {
                    if (rows.IsDBNull(i)) return null;
                    var raw = rows.GetString(i);
                    return Enum.TryParse<AlbumLyricSource>(raw, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
                }
                bool invalidLyrics = !rows.IsDBNull(5) && ParseSource(5) == null;
                bool invalidTrans = !rows.IsDBNull(7) && ParseSource(7) == null;
                if (invalidLyrics || invalidTrans) continue;
                if (!DateTimeOffset.TryParse(rows.GetString(9), out var updatedUtc)) continue;
                prefs.Add(new(
                    rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                    rows.IsDBNull(4) ? null : rows.GetInt64(4),
                    ParseSource(5), rows.GetInt64(6),
                    ParseSource(7), rows.GetInt64(8),
                    updatedUtc));
            }
        }
        if (prefs.Count == 0) return (0, 0, 0);

        var knownByAlbum = new Dictionary<string, List<DesktopAlbumKnownTrack>>(StringComparer.Ordinal);
        if (LyricsSchemaLookup.HasTable(source, "AlbumSourceKnownTracks"))
        {
            using var query = source.CreateCommand();
            query.CommandText = "SELECT AlbumKey,Fingerprint,DurationBucket,DurationMs FROM AlbumSourceKnownTracks";
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var key = rows.GetString(0);
                if (!knownByAlbum.TryGetValue(key, out var list)) knownByAlbum[key] = list = [];
                list.Add(new(rows.GetString(1), rows.GetInt64(2), rows.IsDBNull(3) ? null : rows.GetDouble(3)));
            }
        }

        var attemptsByPref = new Dictionary<(string AlbumKey, string PreferenceId), List<DesktopAlbumAttempt>>();
        var prefLookup = prefs.ToDictionary(p => (p.AlbumKey, p.PreferenceId));
        if (LyricsSchemaLookup.HasTable(source, "AlbumSourceAttempts"))
        {
            using var query = source.CreateCommand();
            query.CommandText = """
                SELECT AlbumKey,PreferenceId,Fingerprint,DurationBucket,DurationMs,Slot,OriginalHash,Generation
                FROM AlbumSourceAttempts
                """;
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var pairKey = (rows.GetString(0), rows.GetString(1));
                if (!prefLookup.TryGetValue(pairKey, out var pref)) continue;
                var slot = rows.GetString(5);
                var generation = rows.GetInt64(7);
                bool live = (slot == "Lyrics" && generation == pref.LyricsGeneration) ||
                            (slot == "Translation" && generation == pref.TranslationGeneration);
                if (!live) continue;
                if (!attemptsByPref.TryGetValue(pairKey, out var list)) attemptsByPref[pairKey] = list = [];
                list.Add(new(rows.GetString(2), rows.GetInt64(3), rows.IsDBNull(4) ? null : rows.GetDouble(4),
                    slot, rows.GetString(6)));
            }
        }

        int imported = 0, skipped = 0, overrides = 0;
        foreach (var pref in prefs)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<DesktopAlbumKnownTrack> known = knownByAlbum.TryGetValue(pref.AlbumKey, out var k) ? k : [];
            IReadOnlyList<DesktopAlbumAttempt> attempts = attemptsByPref.TryGetValue((pref.AlbumKey, pref.PreferenceId), out var a) ? a : [];
            if (target.MergeDesktopAlbumPreference(pref, known, attempts, out int ov))
            {
                imported++;
                overrides += ov;
            }
            else
            {
                skipped++;
            }
        }
        return (imported, skipped, overrides);
    }

    private static Track ReadTrack(SqliteDataReader rows, int start) => new(
        rows.IsDBNull(start) ? "" : rows.GetString(start), rows.IsDBNull(start + 1) ? "" : rows.GetString(start + 1),
        rows.IsDBNull(start + 2) ? "" : rows.GetString(start + 2), rows.IsDBNull(start + 3) ? null : rows.GetDouble(start + 3));

    private static List<string> FindDatabases(string root)
    {
        var result = new List<string>();
        foreach (var name in new[] { "lyrics.db", "translations.db" })
        {
            var nested = Path.Combine(root, "state", name);
            var direct = Path.Combine(root, name);
            if (File.Exists(nested)) result.Add(nested);
            else if (File.Exists(direct)) result.Add(direct);
        }
        return result;
    }

    private static DesktopFontPreferences? ReadFontPreferences(string root, CancellationToken token)
    {
        foreach (string path in new[] { Path.Combine(root, "state", "settings.json"), Path.Combine(root, "settings.json") })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path)) continue;
                using var stream = File.OpenRead(path);
                if (stream.Length > MaxSettingsBytes) continue;
                using var json = JsonDocument.Parse(stream);
                var settings = json.RootElement;
                if (settings.ValueKind != JsonValueKind.Object) continue;
                bool hasFont = settings.TryGetProperty(nameof(AppSettings.OverlayFont), out var family);
                bool hasLanguage = settings.TryGetProperty(nameof(AppSettings.OverlayFontLanguage), out var language);
                bool hasFonts = settings.TryGetProperty(nameof(AppSettings.OverlayLanguageFonts), out var fonts);
                if (!hasFont && !hasLanguage && !hasFonts) continue;

                string font = hasFont ? family.GetString()?.Trim() ?? "" : "";
                if (font == "Microsoft YaHei UI") font = "";
                if (font.Length > 0 && !LanguageFontPreferences.ValidFamily(font)) continue;
                string tag = LyricFontLanguages.NormalizeTag(hasLanguage ? language.GetString() : null) ?? "en";
                var choices = hasFonts ? fonts.Deserialize<LanguageFontPreferences>() : null;
                return new(font, tag, (choices ?? new()).Normalize(tag));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                // A missing or malformed optional settings file must not affect database import.
            }
        }
        return null;
    }

    private static (string Path, bool Lyrics, bool Translations) Inspect(string path)
    {
        using var db = PersonalLibrarySnapshot.Open(path);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var rows = query.ExecuteReader();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (rows.Read()) names.Add(rows.GetString(0));
        bool lyrics = names.Contains("Tracks") && names.Contains("LyricsDocuments") && names.Contains("TrackLyricsBindings");
        bool translations = names.Contains("Translations");
        if (!lyrics && !translations) throw new InvalidDataException("未识别到桌面歌词或译文表。");
        if (lyrics) PersonalLibrarySnapshot.CheckDatabase(path, true);
        if (translations) TranslationRepository.CheckDatabase(path);
        return (path, lyrics, translations);
    }

    private static void ExtractDatabases(string source, string staging, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(source);
        string prefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var settingsEntries = new List<(ZipArchiveEntry Entry, string Destination)>();
        long total = 0;
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            var parts = name.TrimEnd('/').Split('/');
            if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith(' ') || part.EndsWith('.'))
                || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("ZIP 包含不安全的路径或链接。");
            string destination = Path.GetFullPath(Path.Combine(staging, name));
            if (!destination.StartsWith(prefix, StringComparison.Ordinal) || !files.Add(destination.TrimEnd(Path.DirectorySeparatorChar)))
                throw new InvalidDataException("ZIP 路径越界或重复。");
            bool settings = parts[^1] == "settings.json" && !name.EndsWith('/') &&
                (parts.Length <= 2 || parts.Length == 3 && parts[1] == "state");
            if (settings)
            {
                if (entry.Length is > 0 and <= MaxSettingsBytes) settingsEntries.Add((entry, destination));
                continue;
            }
            if (entry.Length < 0 || entry.Length > MaxEntryBytes || entry.Length > MaxArchiveBytes - total)
                throw new InvalidDataException("ZIP 超过解压大小上限。");
            total += entry.Length;

            // Only materialize supported root/state database paths and their SQLite WAL files.
            if (name.EndsWith('/') || parts.Length > 3 || (parts.Length == 3 && parts[1] != "state") ||
                parts[^1] is not ("lyrics.db" or "translations.db" or "lyrics.db-wal" or "translations.db-wal")) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew);
            long written = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                written += read;
                if (written > entry.Length) throw new InvalidDataException("ZIP 解压长度不符。");
                output.Write(buffer, 0, read);
            }
            if (written != entry.Length) throw new InvalidDataException("ZIP 解压长度不符。");
        }

        foreach (var (entry, destination) in settingsEntries)
        {
            token.ThrowIfCancellationRequested();
            // A settings-only directory must not change which database root is selected.
            string directory = Path.GetDirectoryName(destination)!;
            string root = Path.GetFileName(directory) == "state" ? Path.GetDirectoryName(directory)! : directory;
            if (!Directory.Exists(root) || FindDatabases(root).Count == 0) continue;
            try
            {
                using var input = entry.Open();
                byte[] content = new byte[(int)entry.Length];
                input.ReadExactly(content);
                if (input.ReadByte() != -1) continue;
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(destination, content);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                // The databases are usable even if the optional settings entry cannot be read.
            }
        }
    }
}
