using LumaLyrics.Core;
using System.Text.Json;
using static LumaLyrics.Infrastructure.AlbumSourceApplyMode;
using static LumaLyrics.Infrastructure.AlbumSourceLookupStatus;

namespace LumaLyrics.Infrastructure;

public sealed class AlbumSourceApplier(string root, ResilientLyricsProvider provider, CommunityTranslationLookup community)
{
    readonly string database = Path.Combine(root,"lyrics.db");
    public SemaphoreSlim Coordinator { get; } = new(1,1);

    // All callers share this gate only for local state transitions, never for provider requests.
    async Task<T> Serialized<T>(Func<T> work, CancellationToken token)
    {
        await Coordinator.WaitAsync(token).ConfigureAwait(false);
        try { token.ThrowIfCancellationRequested(); return work(); }
        finally { Coordinator.Release(); }
    }

    public Task RecordIndividualOverrideAsync(Track track, bool lyricsSlot, string? translationOriginalHash,
        CancellationToken token = default) => Serialized(() =>
    {
        using var repo = new TranslationRepository(root);
        repo.RecordIndividualOverride(track, lyricsSlot, translationOriginalHash);
        return true;
    }, token);

    public Task ClearPreferenceAsync(string key, CancellationToken token = default) =>
        Serialized(() => { using var repo = new TranslationRepository(root); repo.ClearPreference(key); return true; },token);

    public Task<AlbumSourceTrackResult> ApplySeedLyricsAsync(Track track, LyricsCandidate candidate,
        AlbumSourceApplyMode mode, CancellationToken token, AlbumCatalogResult? catalog = null,
        AlbumOriginalExpectation? expected = null)
    {
        if (!AlbumSourceInfo.TryFromLyricsCandidate(candidate,out var source) || mode == TranslationOnly ||
            mode == LyricsAndTranslation && !AlbumSourceInfo.SupportsTranslation(source))
            throw new ArgumentException(nameof(candidate));
        return Seed(track,source,mode,candidate,null,null,expected,null,catalog,token);
    }

    public Task<AlbumSourceTrackResult> ApplySeedTranslationAsync(Track track, CommunityTranslationCandidate candidate,
        AlbumOriginalExpectation expected, bool lockOriginal, CancellationToken token, AlbumCatalogResult? catalog = null)
    {
        if (lockOriginal && candidate.SameOriginalSource == null) throw new ArgumentException(nameof(candidate));
        return Seed(track,AlbumSourceInfo.FromCommunitySource(candidate.Source),lockOriginal ? LyricsAndTranslation : TranslationOnly,
            null,candidate.Translation,candidate.SameOriginalSource,expected,expected.ExpectedOldTranslationRevision,catalog,token);
    }

    public Task<AlbumSourceTrackResult> ApplySeedPairedTranslationAsync(Track track, CommunityPairedTranslationCandidate candidate,
        AlbumOriginalExpectation expected, string? targetRevision, CancellationToken token, AlbumCatalogResult? catalog = null,
        AlbumSourceApplyMode mode = LyricsAndTranslation)
    {
        if (mode is not (TranslationOnly or LyricsAndTranslation)) throw new ArgumentOutOfRangeException(nameof(mode));
        var original = new LyricsCandidate(0,candidate.Track,candidate.OriginalRaw,null,false,candidate.OriginalProviderJson)
            { ProviderName=candidate.Source.ToString() };
        return Seed(track,AlbumSourceInfo.FromCommunitySource(candidate.Source),mode,original,
            candidate.Translation,null,expected,targetRevision,catalog,token,candidate.OriginalSourceLabel);
    }

    Task<AlbumSourceTrackResult> Seed(Track track, AlbumLyricSource source, AlbumSourceApplyMode mode,
        LyricsCandidate? candidate, ChineseTranslation? translation, CommunitySameOriginalSource? meta,
        AlbumOriginalExpectation? expected, string? revision, AlbumCatalogResult? catalog, CancellationToken token,
        string? label = null) => Serialized(() =>
    {
        using var lyrics = new LyricsRepository(database);
        using var repo = new TranslationRepository(root);
        var write = new AlbumWrite(track,expected ?? repo.CaptureAlbumExpectation(lyrics,track),source,mode,
            AlbumApplyOrigin.Seed,candidate,translation,revision,Catalog:catalog,SourceLabel:label);
        if (translation == null) return repo.CommitAlbumOriginalOnly(write,token);
        return candidate == null ? repo.CommitAlbumSameOriginal(write,mode != TranslationOnly,meta,token)
            : repo.CommitAlbumDifferentOriginalPair(write,token);
    },token);

    public Task<AlbumSourceTrackResult> TryApplyOriginalPreferenceOnPlaybackAsync(Track track, CancellationToken token,
        Func<bool>? isCurrent = null) => Playback(track,LyricsOnly,token,isCurrent);

    public Task<AlbumSourceTrackResult> TryApplyTranslationPreferenceOnPlaybackAsync(Track track, bool showTranslation,
        CancellationToken token, Func<bool>? isCurrent = null) => showTranslation ? Playback(track,TranslationOnly,token,isCurrent)
        : Task.FromResult(new AlbumSourceTrackResult(NotRequired));

    Task<AlbumSourceTrackResult> Playback(Track track, AlbumSourceApplyMode mode, CancellationToken token, Func<bool>? current)
    {
        if (!File.Exists(Path.Combine(root,"translations.db"))) return Task.FromResult(new AlbumSourceTrackResult(NotRequired));
        using var repo = new TranslationRepository(root,readOnly:true);
        var p = repo.FindForTrack(track);
        return p == null ? Task.FromResult(new AlbumSourceTrackResult(NotRequired))
            : ApplyTrackForBatchAsync(track,new(p,mode,current),token);
    }

    static bool Transient(Exception error) => error is LyricsProviderException or HttpRequestException or IOException
        or JsonException or TimeoutException or OperationCanceledException;

    public async Task<AlbumSourceTrackResult> ApplyTrackForBatchAsync(Track raw, AlbumCommitGuard guard, CancellationToken token)
    {
        var t = TrackMetadata.FromAppleSession(raw);
        var p = guard.Preference;
        var mode = guard.Mode;
        var source = mode == TranslationOnly ? p.TranslationSource : p.LyricsSource;
        if (source == null || mode == LyricsAndTranslation && source != p.TranslationSource) return new(NotRequired,Reason:"source-mode-not-applicable");
        token.ThrowIfCancellationRequested();
        using var lyrics = new LyricsRepository(database);
        using var repo = new TranslationRepository(root);
        var expected = repo.CaptureAlbumExpectation(lyrics,t);
        var old = expected.Binding;
        string? hash = old is { Plain:false,Instrumental:false } ? TranslationAlignment.Hash(old.Raw) : null;
        if (!repo.GuardValid(guard,t,hash)) return new(NotRequired,Reason:"guard-or-prior-attempt");
        if (expected.Ambiguous) return new(Ambiguous,Reason:"ambiguous-binding");
        if (expected.IndividualTranslation || mode != TranslationOnly &&
            (old is { Manual:true } && !expected.Applied || old is { OffsetMs:not 0 } ||
             old?.Source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal) == true))
            return new(NotRequired,Protected:true,Reason:"manual-or-offset-or-native-original");
        if (mode == TranslationOnly && old is { Instrumental:true }) return new(Instrumental,Reason:"existing-confirmed-instrumental");
        try
        {
            IReadOnlyList<TranslationCandidate>? references = null;
            if (mode == TranslationOnly && (old == null || old.StaticFallback))
            {
                var choices = await provider.LookupAsync(t,token).ConfigureAwait(false);
                references = (choices as LyricsLookupResult)?.TranslationCandidates;
                var best = AutomaticLyricsMatcher.Select(t,choices,provider.PreferredProvider)?.Candidate;
                if (best == null && choices is LyricsLookupResult { UnavailableSources.Count:>0 }) return new(TransientError,Reason:"reference-source-unavailable");
                if (best == null && provider.AlbumNetEase is {} net && lyrics.HasManualNetEaseAlbumAnchor(t))
                {
                    var fallback = await net.LookupAnchoredAlbumDetailedAsync(t,lyrics.FindEligibleAlbumAnchor,token);
                    if (fallback.TransientError) return new(TransientError);
                    best = fallback.Candidate?.OriginalCandidate;
                    if (fallback.Candidate is {} anchor) references = [anchor];
                }
                if (best == null) return new(choices.Count == 0 ? NotFound : QualityRejected,Reason:"no-reference-original");
                if (best.Instrumental) return new(Instrumental,Reason:"verified-reference-instrumental");
                bool saved = await Serialized(() => repo.FillAlbumReference(t,expected,guard,best,token),token);
                if (!saved) return new(Mismatch,Protected:true);
                expected = repo.CaptureAlbumExpectation(lyrics,t);
                old = expected.Binding;
                hash = old == null ? null : TranslationAlignment.Hash(old.Raw);
            }
            if (expected.IndividualTranslation || !repo.GuardValid(guard,t,hash)) return new(NotRequired,Protected:true);
            var reliable = TranslationRepository.Reliable(t,old);
            if (mode == TranslationOnly && !reliable) return new(NotRequired,Reason:"no-reliable-reference");
            var doc = reliable ? new LrcParser().Parse(old!.Raw) : null;
            var lookup = await Lookup(t,source.Value,mode,old,doc,lyrics,token,references).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (lookup.Status == TransientError) return new(TransientError,Reason:"lookup-unavailable");
            if (old is { Instrumental:true } && lookup.Status == NotFound) return new(Instrumental,Reason:"existing-confirmed-instrumental");
            var next = lookup.Original == null ? doc : new LrcParser().Parse(lookup.Original.Content);
            var revision = next == null ? null : repo.FindActive(t,next)?.Revision;
            return await Serialized(() =>
            {
                if (lookup.Status != Found || mode == TranslationOnly && lookup.Translation == null)
                {
                    if (repo.GuardValid(guard,t,hash) && repo.CaptureAlbumExpectation(lyrics,t) == expected)
                    {
                        if (mode != TranslationOnly) repo.MarkAttempt(p,t,null);
                        if (mode != LyricsOnly && hash != null) repo.MarkAttempt(p,t,hash);
                    }
                    return new AlbumSourceTrackResult(lookup.Status,Reason:lookup.Reason ?? "lookup-"+lookup.Status);
                }
                var write = new AlbumWrite(t,expected,source.Value,mode,AlbumApplyOrigin.Batch,
                    lookup.Original,lookup.Translation,revision,guard);
                var result = lookup.Translation == null ? repo.CommitAlbumOriginalOnly(write,token)
                    : mode == TranslationOnly || lookup.Original?.Content == old?.Raw
                        ? repo.CommitAlbumSameOriginal(write,mode != TranslationOnly,null,token)
                        : reliable ? repo.CommitAlbumDifferentOriginalPair(write,token) : repo.CommitAlbumNewPair(write,token);
                if (result.Status == QualityRejected && repo.GuardValid(guard,t,hash))
                {
                    if (mode != TranslationOnly) repo.MarkAttempt(p,t,null);
                    if (mode != LyricsOnly && hash != null) repo.MarkAttempt(p,t,hash);
                }
                return result;
            },token);
        }
        catch (Exception e) when (Transient(e))
        {
            token.ThrowIfCancellationRequested();
            return new(TransientError);
        }
    }

    async Task<AlbumLookup> Lookup(Track t, AlbumLyricSource source, AlbumSourceApplyMode mode, LyricsBinding? old,
        LyricsDocument? doc, LyricsRepository lyrics, CancellationToken token, IReadOnlyList<TranslationCandidate>? references)
    {
        var translate = mode != LyricsOnly;
        var only = mode == TranslationOnly;
        if (only && (!CommunityTranslationLookup.CanTranslate(doc!) || source == AlbumLyricSource.Lrclib)) return new(NotRequired);
        if (source is AlbumLyricSource.NetEase or AlbumLyricSource.Lrclib)
        {
            if (only && source == AlbumLyricSource.NetEase && references != null)
            {
                foreach (var candidate in references)
                    if (NetEaseTranslationProvider.RecordingMatches(t,candidate) &&
                        Align(candidate,doc) is {} translation)
                        return new(Found,null,translation);
            }
            var results = await provider.LookupSingleOriginalProviderAsync(t,source,token,translate);
            var best = AutomaticLyricsMatcher.Select(t,results)?.Candidate;
            var candidates = results.TranslationCandidates ?? [];
            if (!only && best is { Instrumental:true }) return new(Instrumental);
            if (translate && source == AlbumLyricSource.NetEase)
            {
                foreach (var c in candidates)
                {
                    if (Align(c,only ? doc : null) is not {} aligned) continue;
                    if (only) return new(Found,null,aligned);
                    // Keep the pair from one independently accepted recording.
                    if (AutomaticLyricsMatcher.Select(t,[c.OriginalCandidateFor(t)]) is {} match)
                        return new(Found,match.Candidate,aligned);
                }
            }
            ChineseTranslation? Align(TranslationCandidate c, LyricsDocument? local)
            {
                if (c.Instrumental || c.Uncollected || string.IsNullOrWhiteSpace(c.Translated) ||
                    !AutomaticLyricsMatcher.Assess(c.OriginalCandidate).Accepted) return null;
                var original = new LrcParser().Parse(c.Original);
                if (local == null && !CommunityTranslationLookup.CanTranslate(original)) return null;
                var pair = CommunityTranslationPreprocessing.Prepare(c.Track,original,new LrcParser().Parse(c.Translated));
                var aligned = TranslationAlignment.Align(local == null ? pair.Original : CommunityTranslationPreprocessing.Local(local,t),
                    pair.Original,pair.Translation,$"网易云音乐 #{c.Id}",c.SourceUrl);
                return aligned == null ? null : pair.MarkOrigin(aligned,CommunityTranslationSource.NetEase);
            }
            if (source == AlbumLyricSource.NetEase && (only || best == null ||
                translate && CommunityTranslationLookup.CanTranslate(new LrcParser().Parse(best.Content))) &&
                provider.AlbumNetEase is {} net && lyrics.HasManualNetEaseAlbumAnchor(t))
            {
                ChineseTranslation? aligned = null;
                bool Accept(TranslationCandidate candidate)
                {
                    if (!translate) return true;
                    var local = only ? doc! : new LrcParser().Parse(candidate.Original);
                    aligned = TranslationWorkflow.AlignAnchored(t,local,candidate);
                    return aligned != null;
                }
                var fallback = await net.LookupAnchoredAlbumDetailedAsync(t,lyrics.FindEligibleAlbumAnchor,token,Accept,
                    allowOriginalOnly: !only && best == null);
                if (fallback.TransientError) return new(TransientError);
                if (fallback.Candidate is {} found)
                    return new(Found,only ? null : found.OriginalCandidate,aligned);
            }
            if (results.UnavailableSources.Count > 0 && translate) return new(TransientError);
            if (!only && best is { Instrumental:false } && !string.IsNullOrWhiteSpace(best.SyncedLyrics))
                return new(Found,best);
            string? reason = source != AlbumLyricSource.NetEase ? null :
                results.Count == 0 ? results.CatalogStatus == LyricsCatalogStatus.MatchedWithoutLyrics ? "missing-original" : null :
                !only ? "quality-rejected" : candidates.Any(c => !string.IsNullOrWhiteSpace(c.Translated))
                    ? "translation-incompatible" : "missing-translation";
            return new(results.UnavailableSources.Count > 0 ? TransientError : results.Count == 0 ? NotFound : Mismatch,Reason:reason);
        }
        var communitySource = AlbumSourceInfo.ToCommunitySource(source)!.Value;
        AppleLocalizedRelease? release = null;
        bool releaseUnavailable = false;
        if (source == AlbumLyricSource.QqMusic)
        {
            try { release = await provider.AlbumReleaseAsync(t,token); }
            catch (Exception error) when (Transient(error)) { token.ThrowIfCancellationRequested(); releaseUnavailable = true; }
        }
        var lookup = await community.FindAlbumPairForSourceAsync(t,communitySource,translate,release,token,only ? doc : null);
        if (releaseUnavailable && lookup.Status == NotFound) return new(TransientError);
        if (source == AlbumLyricSource.Amll && lookup.Original is {} amll && old?.Raw != amll.Content)
        {
            var reference = doc;
            if (old?.Source.StartsWith("AMLL",StringComparison.OrdinalIgnoreCase) == true) reference = null;
            if (old?.ProviderJson is { Length:>0 } json)
            {
                using var proof = JsonDocument.Parse(json);
                if (proof.RootElement.TryGetProperty("Provider",out var name) && name.GetString() == "Amll") reference = null;
            }
            if (reference == null)
            {
                var choices = await provider.LookupAsync(t,token);
                var best = AutomaticLyricsMatcher.Select(t,choices.Where(c => c.ProviderName != "Amll" &&
                    c.Track.DurationMs is > 0 && !c.Instrumental).ToArray())?.Candidate;
                if (best == null) return new(choices is LyricsLookupResult { UnavailableSources.Count:>0 } ? TransientError : QualityRejected);
                reference = new LrcParser().Parse(best.Content);
            }
            var evidence = TranslationWorkflow.CompareBodies(t,reference,new LrcParser().Parse(amll.Content),timed:true);
            if (!evidence.EnoughAnchors || evidence.Truncated) return new(QualityRejected);
        }
        return only ? lookup with { Original=null } : lookup;
    }

    public async Task<IReadOnlyList<Track>> DiscoverTracksAsync(Track seed, AlbumCommitGuard guard,
        AppleAlbumCatalog catalog, IReadOnlyList<Track> history, CancellationToken token)
    {
        AlbumCatalogResult? album;
        try { album = await catalog.FindAlbumAsync(seed,token); }
        catch (Exception e) when (Transient(e)) { token.ThrowIfCancellationRequested(); album = null; }
        return await Serialized<IReadOnlyList<Track>>(() =>
        {
            using var repo = new TranslationRepository(root);
            var p = guard.Preference;
            var live = repo.GetAllPreferences().FirstOrDefault(x => x.PreferenceId == p.PreferenceId);
            if (guard.IsCurrent?.Invoke() == false || live == null || live.LyricsGeneration != p.LyricsGeneration ||
                live.TranslationGeneration != p.TranslationGeneration) return [];
            if (album != null && (live.AppleAlbumId == null || live.AppleAlbumId == album.AlbumId))
            {
                if (repo.GetAllPreferences().Any(x => x.AppleAlbumId == album.AlbumId && x.PreferenceId != p.PreferenceId)) return [];
                repo.RegisterDirectory(live,album);
            }
            else album = null;
            using var lyrics = new LyricsRepository(database);
            var tracks = new List<Track>();
            void Add(Track raw)
            {
                var t = TrackMetadata.FromAppleSession(raw);
                int i = tracks.FindIndex(x => x.Fingerprint == t.Fingerprint && AlbumSourceInfo.Compatible(x.DurationMs,t.DurationMs));
                if (i < 0) tracks.Add(t);
                else if (tracks[i].DurationMs is not > 0 && t.DurationMs is > 0) tracks[i] = t;
            }
            Add(seed);
            foreach (var t in album?.Tracks ?? []) Add(t);
            foreach (var t in lyrics.FindTracksByAlbum(p.Album).Concat(history))
                if (repo.FindForTrack(t)?.PreferenceId == p.PreferenceId) Add(t);
            return tracks;
        },token);
    }

    public async Task<AlbumSourceProgress> ApplyAlbumBatchAsync(Track seed, AlbumCommitGuard guard, AppleAlbumCatalog catalog,
        IReadOnlyList<Track> history, CancellationToken token, Action<AlbumSourceProgress>? progress = null,
        Func<CancellationToken,Task>? beforeTrack = null, Action<Track,AlbumSourceTrackResult>? changed = null,
        bool translateSeed = false, Action<string>? diagnostic = null)
    {
        var tracks = await DiscoverTracksAsync(seed,guard,catalog,history,token);
        var p = guard.Preference;
        var source = guard.Mode == TranslationOnly ? p.TranslationSource : p.LyricsSource;
        var state = new AlbumSourceProgress(true,p.Album,source!.Value,guard.Mode,0,tracks.Count,0,0,0,0,"");
        diagnostic?.Invoke($"stage=discovery source={source} mode={guard.Mode} tracks={tracks.Count}");
        static string Metadata(string value) => new(value.Take(96).Select(c => char.IsControl(c) || c == ';' ? ' ' : c).ToArray());
        int ordinal=0;
        foreach (var t in tracks)
        {
            ordinal++;
            token.ThrowIfCancellationRequested();
            if (guard.IsCurrent?.Invoke() == false) break;
            var isSeed = t.Fingerprint == TrackMetadata.FromAppleSession(seed).Fingerprint &&
                AlbumSourceInfo.Compatible(t.DurationMs,seed.DurationMs);
            if (!isSeed || translateSeed)
            {
                if (beforeTrack != null) await beforeTrack(token);
                var mode = isSeed ? TranslationOnly : guard.Mode;
                diagnostic?.Invoke($"stage=track-start ordinal={ordinal}/{tracks.Count} source={source} mode={mode}");
                var result = await ApplyTrackForBatchAsync(t,isSeed ? guard with { Mode=TranslationOnly } : guard,token);
                state = state.Count(result);
                diagnostic?.Invoke($"stage=track-result ordinal={ordinal}/{tracks.Count} source={source} mode={mode} status={result.Status} updated={result.Updated} protected={result.Protected} reason={result.Reason ?? result.Status.ToString()}; publicTitle={Metadata(t.Title)}; publicArtist={Metadata(t.Artist)}; publicAlbum={Metadata(t.Album)}");
                if (result.Updated) changed?.Invoke(t,result);
            }
            else
            {
                state = state with { Completed=state.Completed+1, SeedSkipped=state.SeedSkipped+1 };
                diagnostic?.Invoke($"stage=track-result ordinal={ordinal}/{tracks.Count} status=NotRequired reason=seed-already-selected; publicTitle={Metadata(t.Title)}; publicArtist={Metadata(t.Artist)}; publicAlbum={Metadata(t.Album)}");
            }
            progress?.Invoke(state);
        }
        diagnostic?.Invoke($"stage=totals processed={state.Processed}/{state.Total} updated={state.Updated} protected={state.SkippedProtected} not-required={state.NotRequired} instrumental={state.Instrumental} not-found={state.NotFound} mismatch={state.Mismatch} unavailable={state.Failed} seed-skipped={state.SeedSkipped}");
        return state with { Running=false };
    }
}
