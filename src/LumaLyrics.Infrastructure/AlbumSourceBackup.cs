using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure;

internal static class AlbumSourceBackup
{
    private const int SchemaVersion = 1;
    private const long MaxFileBytes = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed record TableSpec(string Table, string Database, string Category, string OrderBy);

    private static readonly TableSpec[] Specs =
    [
        new("AlbumAppliedBindings", "state/lyrics.db", "ownership", "BindingId"),
        new("AlbumSourcePreferences", "state/translations.db", "durable-preference", "AlbumKey"),
        new("AlbumSourceKnownTracks", "state/translations.db", "album-directory", "AlbumKey, Fingerprint, DurationBucket"),
        new("AlbumAppliedTranslations", "state/translations.db", "ownership", "Fingerprint, SourceHash"),
        new("AlbumSourceAttempts", "state/translations.db", "override-and-attempt", "AlbumKey, PreferenceId, Fingerprint, DurationBucket, Slot, OriginalHash")
    ];

    private static readonly Dictionary<string, TableSpec> SpecByName =
        Specs.ToDictionary(s => s.Table, StringComparer.Ordinal);

    private static List<Dictionary<string, object?>> Rows(SqliteConnection db, TableSpec spec)
    {
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT * FROM {spec.Table} ORDER BY {spec.OrderBy}";
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    // Only already-created SQLite snapshots in state/ are read; runtime queue files are excluded.
    internal static void Export(string state, string staging, PersonalLibraryManifest manifest)
    {
        var snapshots = new List<(TableSpec Spec, List<Dictionary<string, object?>> Rows)>();
        var totalRows = 0;
        foreach (var group in Specs.GroupBy(s => s.Database, StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(group.Key);
            var dbPath = Path.Combine(state, fileName);
            if (!File.Exists(dbPath)) continue;
            using var db = PersonalLibrarySnapshot.Open(dbPath);
            foreach (var spec in group)
            {
                if (!LyricsSchemaLookup.HasTable(db, spec.Table)) continue;
                var rows = Rows(db, spec);
                totalRows += rows.Count;
                snapshots.Add((spec, rows));
            }
        }

        if (totalRows == 0) return;

        foreach (var (spec, rows) in snapshots)
        {
            var envelope = new
            {
                schemaVersion = SchemaVersion,
                table = spec.Table,
                category = spec.Category,
                database = spec.Database,
                rows
            };
            var relative = $"album-state/{spec.Table}.json";
            var destination = PersonalLibraryArchive.AssetPath(staging, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, JsonSerializer.Serialize(envelope, Json), new UTF8Encoding(false));
            PersonalLibraryArchive.AddFile(staging, relative, "album-state", manifest);
        }
    }

    internal static void Validate(string root, IEnumerable<PersonalLibraryFile> files)
    {
        var records = files.Where(f => f.Kind == "album-state").ToArray();
        if (records.Length == 0) return;

        var checkedDatabases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in records)
        {
            if (file.Bytes > MaxFileBytes) throw new InvalidDataException("不支持的专辑来源快照大小。");
            var tableName = Path.GetFileNameWithoutExtension(file.Path);
            if (!SpecByName.TryGetValue(tableName, out var spec) || file.Path != $"album-state/{spec.Table}.json")
                throw new InvalidDataException("不支持的专辑来源快照表：" + file.Path);

            var dbPath = PersonalLibraryArchive.AssetPath(root, spec.Database);
            if (!File.Exists(dbPath))
                throw new InvalidDataException("专辑来源快照缺少对应数据库：" + spec.Database);

            using var db = PersonalLibrarySnapshot.Open(dbPath);
            if (!LyricsSchemaLookup.HasTable(db, spec.Table))
                throw new InvalidDataException("快照数据库缺少专辑来源表：" + spec.Table);

            using var actual = JsonDocument.Parse(File.ReadAllText(PersonalLibraryArchive.AssetPath(root, file.Path)));
            var rootObj = actual.RootElement;
            if (rootObj.ValueKind != JsonValueKind.Object ||
                !rootObj.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != SchemaVersion ||
                !rootObj.TryGetProperty("table", out var table) || table.GetString() != spec.Table ||
                !rootObj.TryGetProperty("category", out var category) || category.GetString() != spec.Category ||
                !rootObj.TryGetProperty("database", out var database) || database.GetString() != spec.Database ||
                !rootObj.TryGetProperty("rows", out var actualRows) || actualRows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("专辑来源快照结构无效：" + file.Path);

            using var expected = JsonDocument.Parse(JsonSerializer.Serialize(Rows(db, spec)));
            if (!JsonElement.DeepEquals(actualRows, expected.RootElement))
                throw new InvalidDataException("可读专辑来源快照与数据库不一致：" + spec.Table);

            checkedDatabases.Add(spec.Database);
        }

        if (checkedDatabases.Contains("state/lyrics.db"))
            ValidateLyricsReferences(PersonalLibraryArchive.AssetPath(root, "state/lyrics.db"));
        if (checkedDatabases.Contains("state/translations.db"))
            ValidateTranslationReferences(PersonalLibraryArchive.AssetPath(root, "state/translations.db"));
    }

    private static void ValidateLyricsReferences(string lyricsDbPath)
    {
        using var db = PersonalLibrarySnapshot.Open(lyricsDbPath);
        if (!LyricsSchemaLookup.HasTable(db, "AlbumAppliedBindings")) return;
        using var q = db.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM AlbumAppliedBindings a WHERE NOT EXISTS (SELECT 1 FROM TrackLyricsBindings b WHERE b.Id=a.BindingId)";
        if (Convert.ToInt64(q.ExecuteScalar()) != 0)
            throw new InvalidDataException("专辑绑定归属记录引用了不存在的歌词绑定。");
    }

    private static void ValidateTranslationReferences(string translationsDbPath)
    {
        using var db = PersonalLibrarySnapshot.Open(translationsDbPath);
        bool hasPrefs = LyricsSchemaLookup.HasTable(db, "AlbumSourcePreferences");
        if (LyricsSchemaLookup.HasTable(db, "AlbumSourceKnownTracks"))
        {
            if (!hasPrefs)
                throw new InvalidDataException("专辑曲目目录缺少专辑来源偏好表。");
            using var q = db.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM AlbumSourceKnownTracks k WHERE NOT EXISTS (SELECT 1 FROM AlbumSourcePreferences p WHERE p.AlbumKey=k.AlbumKey)";
            if (Convert.ToInt64(q.ExecuteScalar()) != 0)
                throw new InvalidDataException("专辑曲目目录引用了不存在的专辑来源偏好。");
        }
        if (LyricsSchemaLookup.HasTable(db, "AlbumSourceAttempts"))
        {
            if (!hasPrefs)
                throw new InvalidDataException("专辑应用与单曲覆盖记录缺少专辑来源偏好表。");
            using var q = db.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM AlbumSourceAttempts a WHERE NOT EXISTS (SELECT 1 FROM AlbumSourcePreferences p WHERE p.AlbumKey=a.AlbumKey AND p.PreferenceId=a.PreferenceId)";
            if (Convert.ToInt64(q.ExecuteScalar()) != 0)
                throw new InvalidDataException("专辑应用与单曲覆盖记录引用了不存在的专辑来源偏好。");
        }
    }
}
