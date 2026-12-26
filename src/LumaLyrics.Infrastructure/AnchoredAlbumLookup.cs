using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal static class LookupDatabase
{
    internal static async Task<T> Run<T>(SemaphoreSlim? gate, CancellationToken token, Func<T> action)
    {
        if (gate != null) await gate.WaitAsync(token).ConfigureAwait(false);
        try { token.ThrowIfCancellationRequested(); return action(); }
        finally { gate?.Release(); }
    }

    internal static bool Matches(LyricsRepository lyrics, Track track, LibraryQueueItem? member) =>
        member == null || TrackMetadata.FromAppleSession(member.Track) == TrackMetadata.FromAppleSession(track)
            && lyrics.IsCurrentLibraryMember(member);
}

public sealed class AnchoredAlbumLookup(NetEaseTranslationProvider provider)
{
    // The provider resolves anchors synchronously during its network lookup.
    static Func<Track,LyricsBinding?> Reader(LyricsRepository lyrics, SemaphoreSlim? gate, CancellationToken token) =>
        track =>
        {
            gate?.Wait(token);
            try { return lyrics.FindEligibleAlbumAnchor(track); }
            finally { gate?.Release(); }
        };

    public async Task<LyricsCandidate?> FindMissingOriginalAsync(LyricsRepository lyrics, Track track,
        CancellationToken token, LibraryQueueItem? expectedLibrary = null, SemaphoreSlim? dbGate = null)
    {
        bool Eligible() => LookupDatabase.Matches(lyrics,track,expectedLibrary) &&
            lyrics.FindReadOnly(track) == null && lyrics.HasManualNetEaseAlbumAnchor(track);
        if (!await LookupDatabase.Run(dbGate,token,Eligible).ConfigureAwait(false)) return null;
        var found = await provider.LookupAnchoredAlbumAsync(track,Reader(lyrics,dbGate,token),token).ConfigureAwait(false);
        return found != null && await LookupDatabase.Run(dbGate,token,Eligible).ConfigureAwait(false)
            ? found.OriginalCandidate : null;
    }

    public async Task<bool> TrySaveTranslationAsync(LyricsRepository lyrics, TranslationRepository translations,
        Track track, LyricsDocument doc, string sourceHash, CancellationToken token,
        LibraryQueueItem? expectedLibrary = null, SemaphoreSlim? dbGate = null)
    {
        if (TranslationAlignment.Hash(doc.Raw) != sourceHash || !CommunityTranslationLookup.CanTranslate(doc)) return false;
        string? Eligible()
        {
            if (!LookupDatabase.Matches(lyrics,track,expectedLibrary) ||
                lyrics.FindReadOnly(track) is not { Plain:false, Instrumental:false } binding ||
                binding.Raw != doc.Raw || !binding.Manual && !LibraryPrefetcher.QualityOf(binding,track) ||
                !lyrics.HasManualNetEaseAlbumAnchor(track)) return null;
            var active = translations.FindActive(track,doc);
            return active != null && (active.Record.Manual || !OfflineTranslationWorkflow.IsMachine(active.Record.Translation))
                ? null : binding.Id;
        }
        var id = await LookupDatabase.Run(dbGate,token,Eligible).ConfigureAwait(false);
        if (id == null) return false;
        var found = await provider.LookupAnchoredAlbumAsync(track,Reader(lyrics,dbGate,token),token).ConfigureAwait(false);
        if (found is not { Translated.Length: > 0 } ||
            TranslationWorkflow.AlignAnchored(track,doc,found) is not {} aligned) return false;
        return await LookupDatabase.Run(dbGate,token,() => Eligible() == id &&
            translations.SaveMissing(track,aligned)).ConfigureAwait(false);
    }
}
