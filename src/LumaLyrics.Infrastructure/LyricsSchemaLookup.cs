using Microsoft.Data.Sqlite;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal static class LyricsSchemaLookup
{
    internal static bool HasTable(SqliteConnection db, string name)
    {
        using var q = db.CreateCommand();
        q.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        q.Parameters.AddWithValue("$name", name);
        return q.ExecuteScalar() != null;
    }

    internal static (string? Id, bool Ambiguous) FindTrackIdWithAmbiguity(SqliteConnection db, string prefix, Track track)
    {
        if (prefix is not ("" or "originals.")) throw new ArgumentException(nameof(prefix));
        track = TrackMetadata.FromAppleSession(track);
        var legacy = track with { Artist = track.Artist + " — " + track.Album, Album = "" };
        using var q = db.CreateCommand();
        q.CommandText = $"SELECT Id,Duration FROM {prefix}Tracks WHERE Fingerprint IN ($f,$legacy)";
        q.Parameters.AddWithValue("$f", track.Fingerprint);
        q.Parameters.AddWithValue("$legacy", legacy.Fingerprint);
        using var r = q.ExecuteReader();
        string? id = null;
        while (r.Read())
        {
            if (!AlbumSourceInfo.Compatible(track.DurationMs, r.IsDBNull(1) ? null : r.GetDouble(1))) continue;
            if (id != null) return (null, true);
            id = r.GetString(0);
        }
        return (id, false);
    }

    internal static AlbumBindingSnapshot FindBindingSnapshot(SqliteConnection db, string prefix, Track track, bool applied = true)
    {
        var (id, ambiguous) = FindTrackIdWithAmbiguity(db, prefix, track);
        if (id == null) return new(null, null, ambiguous, null);
        using var q = db.CreateCommand();
        q.CommandText = $"""
            SELECT b.Id,d.Raw,d.Source,b.Manual,COALESCE(o.Offset,0),d.Instrumental,d.Plain,d.ProviderJson,
                {(applied ? "a.Origin" : "NULL")}
            FROM {prefix}TrackLyricsBindings b JOIN {prefix}LyricsDocuments d ON d.Id=b.DocumentId
            LEFT JOIN {prefix}SyncOffsets o ON o.BindingId=b.Id
            {(applied ? $"LEFT JOIN {prefix}AlbumAppliedBindings a ON a.BindingId=b.Id AND upper(a.RawHash)=upper(d.Hash)" : "")}
            WHERE b.TrackId=$id
            """;
        q.Parameters.AddWithValue("$id", id);
        using var r = q.ExecuteReader();
        if (!r.Read()) return new(id, null, false, null);
        return new(id, new(r.GetString(0), id, r.GetString(1), r.GetString(2), r.GetBoolean(3),
            r.GetDouble(4), r.GetBoolean(5), r.GetBoolean(6), r.IsDBNull(7) ? null : r.GetString(7)),
            false, r.IsDBNull(8) ? null : r.GetString(8));
    }
}

public sealed partial class LyricsRepository
{
    readonly bool albumAppliedBindingsAvailable;
    internal AlbumBindingSnapshot AlbumSnapshot(Track track) =>
        LyricsSchemaLookup.FindBindingSnapshot(db, "", track, albumAppliedBindingsAvailable);

    public bool IsAlbumAppliedBinding(string bindingId)
    {
        if (!albumAppliedBindingsAvailable) return false;
        using var q = Command("SELECT 1 FROM AlbumAppliedBindings WHERE BindingId=$id", ("$id", bindingId));
        return q.ExecuteScalar() != null;
    }

    public LyricsBinding? FindEligibleAlbumAnchor(Track track)
    {
        var snapshot = AlbumSnapshot(track);
        return snapshot.Origin == "Batch" ? null : snapshot.Binding;
    }

    public IReadOnlyList<Track> FindTracksByAlbum(string album)
    {
        var tracks = new List<Track>();
        if (string.IsNullOrWhiteSpace(album)) return tracks;
        using var q = Command("""
            SELECT Title,Artist,Album,Duration FROM Tracks WHERE Album<>''
            UNION SELECT Title,Artist,Album,Duration FROM LibraryTracks WHERE Album<>''
            """);
        using var r = q.ExecuteReader();
        while (r.Read())
            if (!r.IsDBNull(0) && !r.IsDBNull(1) && MatchRules.CatalogAlbumMatches(album, r.GetString(2)))
                tracks.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetDouble(3)));
        return tracks;
    }
}
