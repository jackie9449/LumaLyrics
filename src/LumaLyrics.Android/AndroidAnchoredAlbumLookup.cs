using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Android;

internal sealed class AndroidAnchoredAlbumLookup(NetEaseTranslationProvider provider)
{
    internal async Task<LyricsCandidate?> FindMissingOriginalAsync(LyricsRepository lyrics, Track track,
        CancellationToken token)
    {
        if (lyrics.FindReadOnly(track) is not null || !lyrics.HasManualNetEaseAlbumAnchor(track)) return null;
        return (await provider.LookupAnchoredAlbumAsync(track, lyrics.FindEligibleAlbumAnchor, token))?.OriginalCandidate;
    }

    internal async Task<LyricsBinding?> TrySaveOriginalAsync(LyricsRepository lyrics, Track track,
        CancellationToken token, LibraryQueueItem? expectedLibrary = null)
    {
        var found = await FindMissingOriginalAsync(lyrics, track, token);
        if (found is null) return null;
        token.ThrowIfCancellationRequested();
        var saved = lyrics.Save(track, found.Content, found.SourceLabel + " · 专辑位置核验",
            manual: false, providerJson: found.RawJson, expectedLibrary: expectedLibrary, onlyIfMissing: true);
        return !saved.Manual && saved.Raw == found.Content && saved.ProviderJson == found.RawJson
            ? saved : null;
    }

    internal async Task<bool> TrySaveTranslationAsync(LyricsRepository lyrics, TranslationRepository translations, Track track,
        CancellationToken token)
    {
        if (lyrics.FindReadOnly(track) is not { Plain: false, Instrumental: false } binding ||
            !binding.Manual && !LibraryPrefetcher.QualityOf(binding, track)) return false;
        var parser = new LrcParser();
        var original = parser.Parse(binding.Raw);
        if (!original.IsSynced || KeepActive() ||
            !original.Groups.Any(group => TranslationAlignment.NeedsChineseTranslation(original, group.Text)) ||
            TranslationAlignment.IsChinese(string.Join("\n", original.Groups.Select(group => group.Text)))) return false;
        if (!lyrics.HasManualNetEaseAlbumAnchor(track)) return false;
        var found = await provider.LookupAnchoredAlbumAsync(track, lyrics.FindEligibleAlbumAnchor, token);
        if (found is not { Translated.Length: > 0 }) return false;
        var aligned = TranslationWorkflow.AlignAnchored(track, original, found);
        if (aligned is null) return false;
        token.ThrowIfCancellationRequested();
        // The stored translation is keyed to the exact selected original, not to the catalog fallback.
        var latest = lyrics.FindReadOnly(track);
        if (latest?.Id != binding.Id || latest.Raw != binding.Raw || KeepActive())
            return false;
        return translations.SaveMissing(track, aligned);

        bool KeepActive() => translations.FindActive(track, original) is { } active &&
            (active.Record.Manual || !OfflineTranslationWorkflow.IsMachine(active.Record.Translation));
    }
}
