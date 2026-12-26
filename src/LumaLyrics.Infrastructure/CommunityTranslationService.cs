using System.Text.Json;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record CommunityTranslationPreparation(TranslationLookupResult Lookup, bool Saved, bool OriginalReplaced,
    IReadOnlyList<TranslationCandidate>? UpdatedCandidates);

public sealed record PairedTranslationState(string? ExpectedRevision, bool Manual, bool AlbumApplied = false);

public sealed record ManualTranslationSearch(Track Track, LyricsBinding Binding, LyricsDocument Original,
    string? ExpectedRevision, CommunityTranslationSearchResult Results, PairedOriginalSnapshot Snapshot,
    IReadOnlyDictionary<CommunityPairedTranslationCandidate, PairedTranslationState> Targets)
{
    public bool AlbumAppliedOriginal { get; init; }
    public AlbumOriginalExpectation AlbumExpectation => new(Binding, ExpectedRevision, Applied: AlbumAppliedOriginal,
        IndividualTranslation: IndividualTranslation);
    public bool IndividualTranslation { get; init; }
    public string? BlockReasonForSameOriginal(CommunityTranslationCandidate candidate)
    {
        if (candidate.SameOriginalSource == null) return "来源原词未通过核验。";
        if (Snapshot.Source.StartsWith("Apple Music · 本机 TTML", StringComparison.Ordinal))
            return "当前使用本机 TTML 原词，不能同时切换原词与译文。";
        if (Snapshot.OffsetMs != 0) return "当前原词有时间偏移，请先重置偏移再搜索。";
        return IndividualTranslation ? "此版本已有手动选定的译文，不能覆盖。" : null;
    }

    public string? BlockReason(CommunityPairedTranslationCandidate candidate, bool allowAlbumAppliedTarget = false)
    {
        if (!Targets.TryGetValue(candidate, out var state)) return "候选已失效，请重新搜索。";
        if (Snapshot.Source.StartsWith("Apple Music · 本机 TTML", StringComparison.Ordinal))
            return "当前使用本机 TTML 原词，不能同时切换原词与译文。";
        if (Snapshot.OffsetMs != 0) return "当前原词有时间偏移，请先重置偏移再搜索。";
        return state.Manual && !(allowAlbumAppliedTarget && state.AlbumApplied) ? "此版本已有手动选定的译文，不能覆盖。" : null;
    }
}

public sealed class CommunityTranslationService(string dataRoot, TranslationWorkflow netEase,
    AnchoredAlbumLookup anchoredAlbum, CommunityTranslationLookup community, AppLog? log = null, string logTag = "DesktopLyrics")
{
    public async Task<CommunityTranslationPreparation> PrepareAsync(LyricsRepository lyrics, TranslationRepository translations,
        Track track, LyricsDocument doc, string sourceHash, IReadOnlyList<TranslationCandidate>? previousLookup,
        bool allowReplaceAutomaticOriginal, CancellationToken token, LibraryQueueItem? expectedLibrary = null,
        SemaphoreSlim? dbGate = null)
    {
        Task<T> Db<T>(Func<T> action) => LookupDatabase.Run(dbGate,token,action);
        bool Member() => LookupDatabase.Matches(lyrics,track,expectedLibrary);
        var before = await Db(() => Member() ? ReadOriginal(lyrics,track) : null).ConfigureAwait(false);
        if (before is not {} original || original.Document.Raw != doc.Raw ||
            TranslationAlignment.Hash(doc.Raw) != sourceHash)
            return State(TranslationLookupState.MissingOriginal, "没有可靠动态原词。");
        bool Current() => Member() && lyrics.FindReadOnly(track) == original.Binding;
        var existing = await Db(() => translations.FindActive(track,original.Document)).ConfigureAwait(false);
        if (Keep(existing)) return State(TranslationLookupState.Found, "沿用已有译文。");

        TranslationLookupResult initial;
        try
        {
            var direct = await netEase.PrepareAsync(lyrics, translations, track, onlineLookup: true,
                createTaskIfMissing: false, token: token, previousLookup: previousLookup,
                expectedLibrary: expectedLibrary, dbGate: dbGate,
                allowReplaceAutomaticOriginal: false, expectedBindingId: original.Binding.Id).ConfigureAwait(false);
            initial = direct.Lookup;
            previousLookup = direct.Candidates;
            if (initial.State == TranslationLookupState.Found)
            {
                var active = await Db(() => translations.FindActive(track,original.Document)).ConfigureAwait(false);
                if (Keep(active)) return new(initial, active?.Revision != existing?.Revision,false,previousLookup);
            }
            if (initial.State is TranslationLookupState.NotRequired or TranslationLookupState.MissingOriginal)
                return new(initial,false,false,previousLookup);

        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or IOException or JsonException)
        {
            log?.Warn(logTag, $"NetEase translation lookup unavailable ({error.GetType().Name}).");
            initial = new(track, TranslationLookupState.TransientError, "网易云译文暂不可用。");
        }

        try
        {
            if (await anchoredAlbum.TrySaveTranslationAsync(lyrics, translations, track,original.Document,sourceHash,
                    token,expectedLibrary,dbGate).ConfigureAwait(false) &&
                await Db(() => Keep(translations.FindActive(track,original.Document))).ConfigureAwait(false))
                return State(TranslationLookupState.Found, "采用专辑位置核验译文。", saved: true);
        }
        catch (Exception error) when (error is LyricsProviderException or HttpRequestException or IOException or JsonException)
        {
            log?.Warn(logTag, $"Anchored translation lookup unavailable ({error.GetType().Name}).");
        }

        if (!await Db(Current).ConfigureAwait(false))
            return State(TranslationLookupState.MissingOriginal, "原词已变化，请重新查找译文。");
        if (await Db(() => Keep(translations.FindActive(track,original.Document))).ConfigureAwait(false))
            return State(TranslationLookupState.Found, "沿用已有译文。");
        var result = await community.FindAlternateAsync(track, original.Document, token).ConfigureAwait(false);
        var outcome = await Db(() =>
        {
            if (!Current()) return State(TranslationLookupState.MissingOriginal, "原词已变化，请重新查找译文。");
            if (result.Candidates.FirstOrDefault() is {} candidate && candidate.Translation.SourceHash == sourceHash &&
                translations.SaveMissing(track,candidate.Translation))
                return State(TranslationLookupState.Found, $"采用{CommunityTranslationLookup.SourceName(candidate.Source)}译文。",true);
            if (translations.FindActive(track,original.Document) is {} remaining)
                return State(TranslationLookupState.Found,"已有译文可用。",remaining.Revision != existing?.Revision);
            return null;
        }).ConfigureAwait(false);
        if (outcome != null) return outcome;
        if (allowReplaceAutomaticOriginal && previousLookup is { Count: > 0 })
        {
            var fallback = await netEase.PrepareAsync(lyrics,translations,track,true,false,token,
                previousLookup,expectedLibrary,dbGate,true,original.Binding.Id).ConfigureAwait(false);
            if (fallback.Lookup.State == TranslationLookupState.Found)
                return new(fallback.Lookup,fallback.OriginalReplaced,fallback.OriginalReplaced,previousLookup);
        }
        if (initial.State == TranslationLookupState.TransientError || result.UnavailableSources.Count > 0)
            return State(TranslationLookupState.TransientError, "部分译文来源暂不可用。");
        if (initial.State == TranslationLookupState.Mismatch || result.HasUnalignedCandidates)
            return State(TranslationLookupState.Mismatch, "候选译文与当前原词的逐行对应未通过。");
        return State(TranslationLookupState.NotFound, "来源暂无可用译文。");

        CommunityTranslationPreparation State(TranslationLookupState state, string message, bool saved = false) =>
            new(new(track, state, message), saved,false,previousLookup);
    }

    public async Task<ManualTranslationSearch> SearchManualAsync(Track track, LyricsDocument? currentDoc,
        string? currentSourceHash, string? queryOverride, CommunityTranslationSource? sourceFilter, CancellationToken token)
    {
        using var lyrics = new LyricsRepository(Path.Combine(dataRoot, "lyrics.db"), readOnly: true);
        var original = ReadOriginal(lyrics, track) ??
            throw new InvalidDataException("请先为这首歌获取可靠的动态原词。");
        if (currentDoc != null && currentDoc.Raw != original.Document.Raw ||
            currentSourceHash != null && currentSourceHash != TranslationAlignment.Hash(original.Document.Raw))
            throw new InvalidDataException("当前原词已变化，请重新搜索。");
        var query = string.IsNullOrWhiteSpace(queryOverride) ? track : track with { Title=queryOverride.Trim(), Artist="", Album="" };
        if (!CommunityTranslationLookup.CanTranslate(original.Document))
            throw new InvalidDataException("当前原词无需查找中文译文。");

        using var translations = new TranslationRepository(dataRoot);
        var snapshot = PairedOriginalSnapshot.Capture(original.Binding);
        var previous = translations.FindActive(track, original.Document);
        var expected = previous?.Revision;
        bool individual = previous?.Record.Manual == true && !translations.IsAlbumAppliedTranslation(track, original.Document, expected);
        var results = await community.SearchAsync(track, original.Document, query, sourceFilter, token).ConfigureAwait(false);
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
