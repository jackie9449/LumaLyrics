using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record NetEaseArtistCredit(long Id, string Name, IReadOnlyList<string> Aliases);

public sealed record NetEaseArtistAliasEvidence(long SourceAlbumId, long SourceSongId, Track Source,
    IReadOnlyList<NetEaseArtistCredit> Artists)
{
    internal bool Matches(Track local, LyricsCandidate candidate, long? albumId)
    {
        if (SourceAlbumId <= 0 || SourceSongId <= 0 || albumId != SourceAlbumId || candidate.Id != SourceSongId
            || Source is null || candidate.Track != Source || Artists is not { Count: > 0 }
            || string.IsNullOrWhiteSpace(Source.Artist) || string.IsNullOrWhiteSpace(local.Artist)
            || !RecordingFits(local, candidate)) return false;

        var sourceNames = SplitCredits(Source.Artist);
        var localNames = SplitCredits(local.Artist);
        var covered = new HashSet<string>();
        bool matchedAlias = false;
        foreach (var credit in Artists)
        {
            if (credit is null || credit.Id <= 0 || string.IsNullOrWhiteSpace(credit.Name)) return false;
            string name = MatchRules.Normalize(credit.Name);
            if (!sourceNames.Contains(name)) return false;
            covered.Add(name);
            foreach (var alias in credit.Aliases ?? [])
            {
                if (string.IsNullOrWhiteSpace(alias)) continue;
                string normalized = MatchRules.Normalize(alias);
                covered.Add(normalized);
                if (normalized != name && localNames.Contains(normalized)) matchedAlias = true;
            }
        }
        return matchedAlias && localNames.IsSubsetOf(covered);
    }

    internal static HashSet<string> SplitCredits(string value) => MatchRules.SplitArtistCredits(value)
        .Select(MatchRules.Normalize).Where(name => name.Length > 0).ToHashSet();

    internal static bool RecordingFits(Track local, LyricsCandidate candidate)
    {
        var source = candidate.Track;
        return local.DurationMs is > 0 && source.DurationMs is > 0
            && Math.Abs(local.DurationMs.Value - source.DurationMs.Value) <= 3000
            && !string.IsNullOrWhiteSpace(source.Title)
            && MatchRules.CatalogAlbumMatches(local.Album, source.Album)
            && MatchRules.SameRecordingVersion(local, source)
            && MatchRules.Score(local, candidate with { Track = source with { Artist = local.Artist } })
                is { Eligible: true, Score: >= .89 };
    }
}

public sealed partial class NetEaseTranslationProvider
{
    static IReadOnlyList<NetEaseArtistCredit> ReadCredits(JsonElement artists, bool includeAliases)
    {
        if (artists.ValueKind != JsonValueKind.Array) return [];
        return artists.EnumerateArray().Select(artist => ReadCredit(artist, includeAliases)).ToArray();
    }

    static NetEaseArtistCredit ReadCredit(JsonElement artist, bool includeAliases)
    {
        var aliases = includeAliases && artist.ValueKind == JsonValueKind.Object
            && artist.TryGetProperty("alias", out var entries) && entries.ValueKind == JsonValueKind.Array
            ? entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() : [];
        return new(Id(artist) ?? 0, Text(artist, "name"), aliases);
    }

    static IReadOnlyList<NetEaseArtistCredit> AlbumCredits(JsonElement album, CatalogSong[] songs,
        IReadOnlyList<NetEaseArtistCredit>? primaryCredits = null)
    {
        var credits = songs.SelectMany(song => song.Credits).Concat(primaryCredits ?? []);
        if (album.TryGetProperty("artist", out var primary))
            credits = credits.Append(ReadCredit(primary, includeAliases: true));
        if (album.TryGetProperty("artists", out var artists))
            credits = credits.Concat(ReadCredits(artists, includeAliases: true));
        return credits.Where(c => c.Id > 0 && !string.IsNullOrWhiteSpace(c.Name))
            .GroupBy(c => (c.Id, Name: MatchRules.Normalize(c.Name)))
            .Select(group => group.First() with { Aliases = group.SelectMany(c => c.Aliases).Distinct().ToArray() })
            .ToArray();
    }

    // Join only credits belonging to this song. A name without an ID must identify
    // a single artist on the release, even when several artists share an alias.
    static IEnumerable<CatalogSong> WithOfficialCredits(IEnumerable<CatalogSong> songs, IReadOnlyList<NetEaseArtistCredit> albumCredits)
    {
        var byName = albumCredits.ToLookup(c => MatchRules.Normalize(c.Name));
        foreach (var song in songs)
        {
            var credits = new List<NetEaseArtistCredit>();
            foreach (var credit in song.Credits)
            {
                var namesakes = byName[MatchRules.Normalize(credit.Name)]
                    .Where(c => credit.Id == 0 || c.Id == credit.Id).Take(2).ToArray();
                if (namesakes.Length == 1) credits.Add(namesakes[0]);
            }
            yield return song with { Credits = credits };
        }
    }

    static bool CrossScriptArtists(string first, string second)
    {
        static bool HanOrKana(string name) => TranslationAlignment.ContainsHan(name) || JapaneseKana.HasKana(name);
        static bool Latin(string name) => name.Any(MatchRules.IsLatinLetter) && !HanOrKana(name);
        var left = NetEaseArtistAliasEvidence.SplitCredits(first);
        var right = NetEaseArtistAliasEvidence.SplitCredits(second);
        var shared = left.Intersect(right).ToArray();
        left.ExceptWith(shared);
        right.ExceptWith(shared);
        return left.Any(Latin) && right.Any(HanOrKana) || right.Any(Latin) && left.Any(HanOrKana);
    }

    static bool CouldUseAlias(Track track, CatalogSong song) => song.AlbumId is > 0
        && CrossScriptArtists(track.Artist, song.Candidate.Track.Artist)
        && NetEaseArtistAliasEvidence.RecordingFits(track, song.Candidate);

    static IReadOnlyList<CatalogSong> VerifiedAliasSongs(Track track, IEnumerable<CatalogSong> songs)
    {
        var result = new List<CatalogSong>();
        foreach (var song in songs)
        {
            if (song.Credits.Count == 0 || song.AlbumId is not long albumId
                || !CrossScriptArtists(track.Artist, song.Candidate.Track.Artist)) continue;
            var evidence = new NetEaseArtistAliasEvidence(albumId, song.Candidate.Id, song.Candidate.Track, song.Credits);
            if (evidence.Matches(track, song.Candidate, song.AlbumId))
                result.Add(song with { ArtistAliasEvidence = evidence });
        }
        return result;
    }

    async Task<IReadOnlyList<CatalogSong>> FindArtistAliasesAsync(SessionCache cache, (string Artist, string Album) key,
        Track track, IReadOnlyList<CatalogSong> catalog, CancellationToken token)
    {
        var matches = new List<CatalogSong>();
        var albums = catalog.Where(song => CouldUseAlias(track, song)).GroupBy(song => song.AlbumId!.Value).Take(2);
        foreach (var album in albums)
        {
            await albumGate.WaitAsync(token);
            try
            {
                IReadOnlyList<CatalogSong>? directory = null;
                if (!cache.AlbumArtistCredits.TryGetValue(album.Key, out var cached) || cached.Expires <= DateTimeOffset.UtcNow)
                {
                    cache.AlbumArtistCredits.Remove(album.Key);
                    directory = await FetchAlbumDirectoryAsync(cache, album.Key, track, token);
                    if (!cache.AlbumArtistCredits.TryGetValue(album.Key, out cached)) continue;
                }
                token.ThrowIfCancellationRequested();
                var verified = VerifiedAliasSongs(track, WithOfficialCredits(album, cached.Credits));
                if (verified.Count == 0) continue;
                matches.AddRange(verified);
                if (directory is not null) CacheDirectory(cache, key, directory);
            }
            finally { albumGate.Release(); }
        }
        return matches;
    }
}
