using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Android;

internal sealed record AndroidTranslationPreparation(TranslationLookupResult Lookup, bool Saved);

internal sealed record PairedTranslationState(string? ExpectedRevision, bool Manual, bool AlbumApplied = false);

internal sealed record AndroidManualTranslationSearch(Track Track, LyricsBinding Binding, LyricsDocument Original,
    string? ExpectedRevision, CommunityTranslationSearchResult Results, PairedOriginalSnapshot Snapshot,
    IReadOnlyDictionary<CommunityPairedTranslationCandidate, PairedTranslationState> Targets)
{
    internal bool AlbumAppliedOriginal { get; init; }
    internal AlbumOriginalExpectation AlbumExpectation => new(Binding, ExpectedRevision, Applied: AlbumAppliedOriginal,
        IndividualTranslation: IndividualTranslation);
    internal bool IndividualTranslation { get; init; }
    internal string? BlockReasonForSameOriginal(CommunityTranslationCandidate candidate)
    {
        if (candidate.SameOriginalSource == null) return "来源原词未通过核验。";
        if (Snapshot.Source.StartsWith("Apple Music · 本机 TTML", StringComparison.Ordinal))
            return "当前使用本机 TTML 原词，不能同时切换原词与译文。";
        if (Snapshot.OffsetMs != 0) return "当前原词有时间偏移，请先重置偏移再搜索。";
        return IndividualTranslation ? "此版本已有手动选定的译文，不能覆盖。" : null;
    }

    internal string? BlockReason(CommunityPairedTranslationCandidate candidate, bool allowAlbumAppliedTarget = false)
    {
        if (!Targets.TryGetValue(candidate, out var state)) return "候选已失效，请重新搜索。";
        if (Snapshot.Source.StartsWith("Apple Music · 本机 TTML", StringComparison.Ordinal))
            return "当前使用本机 TTML 原词，不能同时切换原词与译文。";
        if (Snapshot.OffsetMs != 0) return "当前原词有时间偏移，请先重置偏移再搜索。";
        return state.Manual && !(allowAlbumAppliedTarget && state.AlbumApplied) ? "此版本已有手动选定的译文，不能覆盖。" : null;
    }
}

internal sealed class AndroidTranslationLookup(string dataRoot, TranslationWorkflow netEase,
    AndroidAnchoredAlbumLookup anchoredAlbum, CommunityTranslationLookup community, AppLog log)
{
    internal async Task<AndroidTranslationPreparation> PrepareAsync(LyricsRepository lyrics, TranslationRepository translations,
        Track track, CancellationToken token, IReadOnlyList<TranslationCandidate>? previousLookup = null)
    {
        token.ThrowIfCancellationRequested();
        var before = ReadOriginal(lyrics, track);
        if (before is null) return State(TranslationLookupState.MissingOriginal, "没有可靠动态原词。");
        var existing = translations.FindActive(track, before.Value.Document);
        if (Keep(existing)) return State(TranslationLookupState.Found, "沿用已有译文。");

        TranslationLookupResult initial;
        try
        {
            var direct = await netEase.PrepareAsync(lyrics, translations, track, onlineLookup: true,
                createTaskIfMissing: false, token: token, previousLookup: previousLookup,
                allowReplaceAutomaticOriginal: false).ConfigureAwait(false);
            initial = direct.Lookup;
            previousLookup = direct.Candidates;
            if (initial.State == TranslationLookupState.Found)
            {
                var after = ReadOriginal(lyrics, track);
                var active = after is null ? null : translations.FindActive(track, after.Value.Document);
                if (Keep(active)) return new(initial, active?.Revision != existing?.Revision);
            }
            if (initial.State is TranslationLookupState.NotRequired or TranslationLookupState.MissingOriginal)
                return new(initial, false);

        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or IOException or JsonException)
        {
            log.Warn("AndroidLyrics", $"NetEase translation lookup unavailable ({error.GetType().Name}).");
            initial = new(track, TranslationLookupState.TransientError, "网易云译文暂不可用。");
        }

        try
        {
            if (await anchoredAlbum.TrySaveTranslationAsync(lyrics, translations, track, token).ConfigureAwait(false) &&
                Keep(translations.FindActive(track, before.Value.Document)))
                return State(TranslationLookupState.Found, "采用专辑位置核验译文。", saved: true);
        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or IOException or JsonException)
        {
            log.Warn("AndroidLyrics", $"Anchored translation lookup unavailable ({error.GetType().Name}).");
        }

        var current = ReadOriginal(lyrics, track);
        if (current is not { } original) return State(TranslationLookupState.MissingOriginal, "没有可靠动态原词。");
        if (Keep(translations.FindActive(track, original.Document))) return State(TranslationLookupState.Found, "沿用已有译文。");
        var result = await community.FindAlternateAsync(track, original.Document, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.Candidates.FirstOrDefault() is { } candidate)
        {
            var latest = ReadOriginal(lyrics, track);
            if (latest is null || latest.Value.Binding.Id != original.Binding.Id ||
                latest.Value.Document.Raw != original.Document.Raw)
                return State(TranslationLookupState.MissingOriginal, "原词已变化，请重新查找译文。");
            token.ThrowIfCancellationRequested();
            bool saved = translations.SaveMissing(track, candidate.Translation);
            if (saved) return State(TranslationLookupState.Found, $"采用{CommunityTranslationLookup.SourceName(candidate.Source)}译文。", true);
            if (Keep(translations.FindActive(track, original.Document)))
                return State(TranslationLookupState.Found, "沿用已有译文。");
        }
        var fresh = ReadOriginal(lyrics, track);
        if (fresh is null || fresh.Value.Binding != before.Value.Binding)
            return State(TranslationLookupState.MissingOriginal, "原词已变化，请重新查找译文。");
        if (translations.FindActive(track, fresh.Value.Document) is { } remaining)
            return State(TranslationLookupState.Found, "已有译文可用。", remaining.Revision != existing?.Revision);
        if (previousLookup is { Count: > 0 })
        {
            var fallback = await netEase.PrepareAsync(lyrics, translations, track, onlineLookup: true,
                createTaskIfMissing: false, token: token, previousLookup: previousLookup,
                allowReplaceAutomaticOriginal: true).ConfigureAwait(false);
            if (fallback.Lookup.State == TranslationLookupState.Found && ReadOriginal(lyrics, track) is { } updated &&
                translations.FindActive(track, updated.Document) is { } active)
                return new(fallback.Lookup, active.Revision != existing?.Revision);
        }
        if (initial.State == TranslationLookupState.TransientError || result.UnavailableSources.Count > 0)
            return State(TranslationLookupState.TransientError, "部分译文来源暂不可用。");
        if (initial.State == TranslationLookupState.Mismatch || result.HasUnalignedCandidates)
            return State(TranslationLookupState.Mismatch, "候选译文与当前原词的逐行对应未通过。");
        return State(TranslationLookupState.NotFound, "来源暂无可用译文。");

        AndroidTranslationPreparation State(TranslationLookupState state, string message, bool saved = false) =>
            new(new(track, state, message), saved);
    }

    internal async Task<AndroidManualTranslationSearch> SearchManualAsync(Track track, Track query,
        CommunityTranslationSource? source, CancellationToken token)
    {
        using var lyrics = new LyricsRepository(Path.Combine(dataRoot, "lyrics.db"), readOnly: true);
        var original = ReadOriginal(lyrics, track) ??
            throw new InvalidDataException("请先为这首歌获取可靠的动态原词。");
        if (!CommunityTranslationLookup.CanTranslate(original.Document))
            throw new InvalidDataException("当前原词无需查找中文译文。");

        using var translations = new TranslationRepository(dataRoot);
        var snapshot = PairedOriginalSnapshot.Capture(original.Binding);
        var previous = translations.FindActive(track, original.Document);
        var expected = previous?.Revision;
        bool individual = previous?.Record.Manual == true && !translations.IsAlbumAppliedTranslation(track, original.Document, expected);
        var results = await community.SearchAsync(track, original.Document, query, source, token).ConfigureAwait(false);
        var targets = new Dictionary<CommunityPairedTranslationCandidate, PairedTranslationState>(ReferenceEqualityComparer.Instance);
        foreach (var candidate in results.PairedCandidates.Concat(results.Candidates.Select(c => c.Paired).OfType<CommunityPairedTranslationCandidate>()))
        {
            token.ThrowIfCancellationRequested();
            var active = translations.FindActive(track, candidate.OriginalDocument);
            targets.TryAdd(candidate, new(active?.Revision, active?.Record.Manual == true,
                translations.IsAlbumAppliedTranslation(track, candidate.OriginalDocument, active?.Revision)));
        }
        return new(track, original.Binding, original.Document, expected, results, snapshot, targets) { IndividualTranslation = individual, AlbumAppliedOriginal = lyrics.IsAlbumAppliedBinding(original.Binding.Id) };
    }

    internal void ApplyManualPaired(AndroidManualTranslationSearch search, CommunityPairedTranslationCandidate candidate,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (search.BlockReason(candidate) is { } reason) throw new InvalidDataException(reason);
        using var translations = new TranslationRepository(dataRoot);
        if (!translations.SaveManualPair(search.Track, search.Snapshot, search.ExpectedRevision,
            candidate.OriginalRaw, candidate.OriginalSourceLabel, candidate.OriginalProviderJson, candidate.Translation,
            search.Targets[candidate].ExpectedRevision, token))
            throw new InvalidDataException("原词或译文已变化，或未通过核验。请重新搜索。");
    }

    internal void ApplyManual(AndroidManualTranslationSearch search, CommunityTranslationCandidate candidate, CancellationToken token)
    {
        using var lyrics = new LyricsRepository(Path.Combine(dataRoot, "lyrics.db"), readOnly: true);
        using var translations = new TranslationRepository(dataRoot);
        var current = ReadOriginal(lyrics, search.Track);
        if (current is null || current.Value.Binding.Id != search.Binding.Id || current.Value.Document.Raw != search.Original.Raw)
            throw new InvalidDataException("当前原词已变化，请重新搜索译文。");
        token.ThrowIfCancellationRequested();
        if (!translations.SaveManualSelection(search.Track, current.Value.Document, candidate.Translation, search.ExpectedRevision))
            throw new InvalidDataException("已保存的译文已变化，请重新搜索后再选择。");
    }

    private static (LyricsBinding Binding, LyricsDocument Document)? ReadOriginal(LyricsRepository lyrics, Track track)
    {
        if (lyrics.FindReadOnly(track) is not { Plain: false, Instrumental: false } binding ||
            !binding.Manual && !LibraryPrefetcher.QualityOf(binding, track)) return null;
        var document = new LrcParser().Parse(binding.Raw);
        return document.IsSynced ? (binding, document) : null;
    }

    private static bool Keep(ActiveTranslationRevision? active) =>
        active is not null && (active.Record.Manual || !OfflineTranslationWorkflow.IsMachine(active.Record.Translation));
}
