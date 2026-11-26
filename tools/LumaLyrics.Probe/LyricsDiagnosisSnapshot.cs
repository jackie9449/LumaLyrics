using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Probe;

// The order resolves conflicting states across memberships of the same recording.
internal enum DiagnosisStatus
{
    Manual, TimedBound, Instrumental, StaticBound, UnboundMissing, UnboundIncomplete, UnboundError, Pending, Other
}

internal sealed record DiagnosisRecording(Track Track, DiagnosisStatus Category, string CurrentDetail)
{
    public string Status => Category.ToString();
    public bool SampleEligible => Category is DiagnosisStatus.StaticBound or DiagnosisStatus.UnboundMissing
        or DiagnosisStatus.UnboundIncomplete or DiagnosisStatus.UnboundError or DiagnosisStatus.Pending;
}

internal sealed record DiagnosisAlbum(string Album, string Artist, int Count, Dictionary<string, int> Reasons);

internal sealed class LyricsDiagnosisSnapshot
{
    public const string StandaloneCopyRequired = "Use a consistent standalone database copy without an outstanding WAL or rollback journal.";
    readonly DiagnosisRecording[][] recordings;
    public int TotalRows { get; }
    public int UniqueRecordings => recordings.Length;
    public Dictionary<string, int> RowCounts { get; }
    public Dictionary<string, int> RecordingCounts { get; }
    public Dictionary<string, int> ReasonCounts { get; }
    public DiagnosisAlbum[] TopMissingAlbums { get; }

    LyricsDiagnosisSnapshot(List<DiagnosisRecording[]> groups)
    {
        recordings = groups.ToArray();
        TotalRows = recordings.Sum(group => group.Length);
        RowCounts = CountStatuses(recordings.SelectMany(group => group));
        var unique = recordings.Select(group => group[0]).ToArray();
        RecordingCounts = CountStatuses(unique);
        var missing = unique.Where(row => row.Category is DiagnosisStatus.StaticBound or DiagnosisStatus.UnboundMissing
            or DiagnosisStatus.UnboundIncomplete).ToArray();
        ReasonCounts = CountReasons(missing.Concat(unique.Where(row => row.Category == DiagnosisStatus.UnboundError)));
        TopMissingAlbums = Albums(missing).Take(40)
            .Select(album => new DiagnosisAlbum(album.Key.Album, album.Key.Artist, album.Count(), CountReasons(album))).ToArray();
    }

    static Dictionary<string, int> CountStatuses(IEnumerable<DiagnosisRecording> rows)
    {
        var counts = Enum.GetValues<DiagnosisStatus>().Where(status => status != DiagnosisStatus.Other)
            .ToDictionary(status => status.ToString(), _ => 0);
        foreach (var row in rows)
            counts[row.Status] = counts.GetValueOrDefault(row.Status) + 1;
        return counts;
    }

    static Dictionary<string, int> CountReasons(IEnumerable<DiagnosisRecording> rows)
    {
        static string Reason(DiagnosisRecording row)
        {
            var detail = row.CurrentDetail.AsSpan();
            var end = detail.IndexOfAny('\r', '\n');
            var line = (end < 0 ? detail : detail[..end]).Trim();
            return line.Length == 0 ? row.Status : line.ToString();
        }
        return rows.GroupBy(Reason).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    static IEnumerable<IGrouping<(string Album, string Artist), DiagnosisRecording>> Albums(IEnumerable<DiagnosisRecording> rows) =>
        rows.GroupBy(row => (row.Track.Album, row.Track.Artist)).OrderByDescending(album => album.Count())
            .ThenBy(album => album.Key.Album, StringComparer.Ordinal).ThenBy(album => album.Key.Artist, StringComparer.Ordinal);

    public IEnumerable<DiagnosisRecording> Sample(int limit, string? bucket)
    {
        if (limit <= 0) yield break;
        var eligible = recordings.Where(group => group[0].SampleEligible)
            .Select(group => group.FirstOrDefault(row => row.SampleEligible && (bucket is null
                || row.CurrentDetail.Contains(bucket, StringComparison.OrdinalIgnoreCase)
                || row.Status.Contains(bucket, StringComparison.OrdinalIgnoreCase))))
            .OfType<DiagnosisRecording>();
        var albums = new Queue<Queue<DiagnosisRecording>>(Albums(eligible).Select(album => new Queue<DiagnosisRecording>(album)));
        while (limit-- > 0 && albums.TryDequeue(out var album))
        {
            yield return album.Dequeue();
            if (album.Count > 0) albums.Enqueue(album);
        }
    }

    sealed record LibraryRow(Track Track, string State, string Kind, string Detail);

    public static LyricsDiagnosisSnapshot Read(string databasePath, CancellationToken token = default)
    {
        databasePath = Path.GetFullPath(databasePath);
        // immutable prevents a read of a WAL-mode snapshot from creating sidecars. It
        // ignores journals, so require the caller's isolated copy to be self-contained.
        if (new FileInfo(databasePath + "-wal") is { Exists: true, Length: > 0 }
            || new FileInfo(databasePath + "-journal") is { Exists: true, Length: > 0 })
            throw new InvalidDataException(StandaloneCopyRequired);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(databasePath).AbsoluteUri + "?immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        db.Open();
        using var members = db.CreateCommand();
        members.CommandText = """
            SELECT Title, Artist, Album, Duration, State, LyricsKind, Detail FROM LibraryTracks l
            WHERE Active = 1 AND EXISTS(
                SELECT 1 FROM LibraryMembership m WHERE m.Source = l.Source AND m.PersistentId = l.PersistentId)
            ORDER BY l.Source, l.PersistentId
            """;
        var rows = new List<LibraryRow>();
        using (var reader = members.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var track = TrackMetadata.FromAppleSession(new Track(Text(reader, 0), Text(reader, 1), Text(reader, 2),
                    reader.IsDBNull(3) ? null : reader.GetDouble(3)));
                rows.Add(new(track, Text(reader, 4), Text(reader, 5), Text(reader, 6)));
            }
        }

        using var bindingCommand = db.CreateCommand();
        // Match the repository's duration tolerance and legacy combined artist field.
        // Prefer the canonical fingerprint and nearest known duration if several qualify.
        bindingCommand.CommandText = """
            SELECT b.Id, t.Id, d.Raw, d.Source, COALESCE(b.Manual, 0),
                COALESCE(d.Instrumental, 0), COALESCE(d.Plain, 0), d.ProviderJson
            FROM Tracks t JOIN TrackLyricsBindings b ON b.TrackId = t.Id
                JOIN LyricsDocuments d ON d.Id = b.DocumentId
            WHERE t.Fingerprint IN ($key, $legacy) AND
                ($duration IS NULL OR t.Duration IS NULL OR ABS(t.Duration - $duration) <= 5000)
            ORDER BY (t.Fingerprint = $key) DESC, t.Duration IS NULL, ABS(t.Duration - $duration), t.Id
            LIMIT 1
            """;
        var key = bindingCommand.Parameters.Add("$key", SqliteType.Text);
        var legacy = bindingCommand.Parameters.Add("$legacy", SqliteType.Text);
        var duration = bindingCommand.Parameters.Add("$duration", SqliteType.Real);
        var groups = new List<DiagnosisRecording[]>();
        foreach (var recording in rows.GroupBy(row => (row.Track.Fingerprint, row.Track.DurationMs)))
        {
            token.ThrowIfCancellationRequested();
            var track = recording.First().Track;
            key.Value = recording.Key.Fingerprint;
            legacy.Value = (track with { Artist = track.Artist + " — " + track.Album, Album = "" }).Fingerprint;
            duration.Value = (object?)recording.Key.DurationMs ?? DBNull.Value;
            using var reader = bindingCommand.ExecuteReader();
            LyricsBinding? binding = reader.Read()
                ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2), Text(reader, 3),
                    reader.GetBoolean(4), 0, reader.GetBoolean(5), reader.GetBoolean(6), Text(reader, 7))
                : null;
            bool validSynced = binding is { Manual: false, Plain: false, Instrumental: false }
                && recording.Any(row => row.State != "Manual" && !(row.State == "Cached" && row.Kind == "Synced"))
                && LibraryPrefetcher.QualityOf(binding, track);
            bool validInstrumental = binding is { Manual: false, Plain: false, Instrumental: true }
                && recording.Any(row => row.State != "Manual" && !(row.State == "Cached" && row.Kind == "Instrumental"))
                && LibraryPrefetcher.QualityOf(binding, track);
            groups.Add(recording.Select(row => new DiagnosisRecording(row.Track, Classify(row, binding, validSynced, validInstrumental), row.Detail))
                .OrderBy(row => row.Category).ToArray());
        }
        return new(groups);
    }

    static string Text(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? "" : reader.GetString(column);

    static DiagnosisStatus Classify(LibraryRow row, LyricsBinding? binding, bool validSynced, bool validInstrumental)
    {
        if (row.State == "Manual" || binding?.Manual == true) return DiagnosisStatus.Manual;
        if (row.State == "Cached" && row.Kind == "Synced" || validSynced) return DiagnosisStatus.TimedBound;
        if (row.State == "Cached" && row.Kind == "Instrumental" || validInstrumental) return DiagnosisStatus.Instrumental;
        if (binding is { Plain: true, Instrumental: false }) return DiagnosisStatus.StaticBound;
        return row.State switch
        {
            "Missing" => DiagnosisStatus.UnboundMissing,
            "Incomplete" => DiagnosisStatus.UnboundIncomplete,
            "Error" => DiagnosisStatus.UnboundError,
            "Pending" => DiagnosisStatus.Pending,
            _ => DiagnosisStatus.Other
        };
    }
}
