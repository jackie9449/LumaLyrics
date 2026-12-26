using LumaLyrics.Core;
using System.Text.Json;
using static LumaLyrics.Infrastructure.AlbumSourceLookupStatus;

namespace LumaLyrics.Infrastructure;

public sealed partial class ResilientLyricsProvider
{
    internal NetEaseTranslationProvider? AlbumNetEase => secondary as NetEaseTranslationProvider;
    internal Task<AppleLocalizedRelease?> AlbumReleaseAsync(Track t, CancellationToken token) =>
        AlbumNetEase?.TryFindVerifiedReleaseAsync(t,token) ?? Task.FromResult<AppleLocalizedRelease?>(null);

    internal async Task<LyricsLookupResult> LookupSingleOriginalProviderAsync(Track track, AlbumLyricSource source,
        CancellationToken token, bool seekPair=false)
    {
        if (source == AlbumLyricSource.Lrclib)
        {
            var result = await primary.LookupAsync(track,token);
            return result as LyricsLookupResult ?? new(result);
        }
        if (source != AlbumLyricSource.NetEase) throw new ArgumentOutOfRangeException(nameof(source));
        IReadOnlyList<TranslationCandidate> candidates;
        bool unavailable = false;
        var status = LyricsCatalogStatus.None;
        if (secondary is NetEaseTranslationProvider net)
        {
            var result = await net.LookupRecordingsAsync(track,token,seekPair:seekPair);
            candidates = result.Candidates;
            unavailable = result.CatalogUnavailable;
            status = result.CatalogStatus;
            if (net.EnablePersonalLabelLookup && !candidates.Any(c => c.Instrumental || AutomaticLyricsMatcher.Assess(c.Recording).Accepted)
                && await net.FindPersonalLabelAsync(TrackMetadata.FromAppleSession(track),token) is {} related)
                candidates = [related, .. candidates];
        }
        else candidates = await secondary.LookupAsync(track,token);
        var matches = candidates.Where(c => NetEaseTranslationProvider.RecordingMatches(track,c)).ToArray();
        return new(matches.Select(c => c.OriginalCandidateFor(track)), unavailable ? ["NetEase"] : [], matches, status);
    }
}

public sealed partial class CommunityTranslationLookup
{
    static CommunitySameOriginalSource? CheckedSource(Track target, CommunityTranslationSource source, SourcePair pair)
    {
        var raw = pair.Original.Raw;
        var json = pair.ProviderJson ?? CommunityOriginal.Create(source,pair.Id,pair.Track,raw,target.DurationMs);
        var label = $"{SourceName(source)} #{pair.Id}";
        if (json.Contains("accesskey",StringComparison.OrdinalIgnoreCase) ||
            !LibraryPrefetcher.QualityOf(new("","",raw,label,true,0,false,false,json),target)) return null;
        return new(source,pair.Track,raw,label,json);
    }

    public async Task<CommunityTranslationSearchResult> FindForSourceAsync(Track target, LyricsDocument original,
        CommunityTranslationSource source, CancellationToken token)
    {
        target = TrackMetadata.FromAppleSession(target);
        if (!CanTranslate(original)) return Combine([]);
        if (source == CommunityTranslationSource.QqMusic)
        {
            var lookup = await FindAlbumPairForSourceAsync(target,source,true,null,token,original);
            return new(lookup.Translation == null ? [] : [new(source,lookup.Original!.Track,lookup.Translation)
                { MachineEngine = lookup.Translation.PlatformMachine ? "QQ" : null }],
                lookup.Status == TransientError ? [source] : [], lookup.Status == Mismatch,
                lookup.Status == TransientError ? [CommunityTranslationFailureReason.SourceUnavailable] :
                lookup.Status == Ambiguous ? [CommunityTranslationFailureReason.RecordingMismatch] : []);
        }
        var result = await SearchSourceAsync(target,original,target,source,false,token);
        if (result.FailureReasons?.Contains(CommunityTranslationFailureReason.SourceUnavailable) == true)
            result = result with { UnavailableSources = [source] };
        return result with { Candidates = result.Candidates.OrderBy(c => c.IsPlatformMachine).ToArray() };
    }

    internal async Task<AlbumLookup> FindAlbumPairForSourceAsync(Track target, CommunityTranslationSource source,
        bool includeTranslation, AppleLocalizedRelease? release, CancellationToken token, LyricsDocument? local = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = budget.Token;
        HashSet<CommunityTranslationFailureReason> failures = [];
        try
        {
            if (source == CommunityTranslationSource.QqMusic)
            {
                if (release?.VerifiedTrackAlias(target) is {} alias)
                {
                    var found = await Qq(alias.Alias.Track,new(alias.Display.AlbumId,alias.Display.Id,alias.Display.Track,alias.Alias.Track));
                    if (found.Status != NotFound) return found;
                }
                return await Qq(target,null);
            }
            var rows = source switch
            {
                CommunityTranslationSource.Amll => ReadAmllAsync(target,target,failures,ct,allowMissingTranslation:true),
                CommunityTranslationSource.Kugou => ReadKugouAsync(target,target,failures,ct),
                _ => throw new ArgumentOutOfRangeException(nameof(source))
            };
            AlbumLookup? best = null;
            await foreach (var pair in rows)
            {
                var item = Evaluate(pair);
                if (item.Translation is { PlatformMachine:false }) return item;
                if (item.Original != null && (best?.Original == null || item.Translation != null)) best = item;
                else best ??= item;
            }
            if (best?.Translation == null && failures.Contains(CommunityTranslationFailureReason.SourceUnavailable))
                return new(TransientError);
            return best ?? new(failures.Count == 0 ? NotFound : QualityRejected);
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException or
            InvalidDataException or JsonException or LyricsProviderException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return new(TransientError);
        }

        async Task<AlbumLookup> Qq(Track expected, AppleAliasEvidence? evidence)
        {
            async Task<QqEntry[]> Matches(Track query) => (await SearchQqAsync(query,failures,ct))
                .Where(x => CommunityOriginal.MatchesQqRecording(expected,x.Track)).DistinctBy(x => x.NumericId).ToArray();
            var matches = await Matches(expected);
            if (matches.Length == 0)
            {
                var simple = expected with { Title = ChineseScript.Convert(expected.Title,"simplified"),
                    Artist = ChineseScript.Convert(expected.Artist,"simplified") };
                if (simple != expected) matches = await Matches(simple);
            }
            if (matches.Length != 1) return new(matches.Length == 0 ? NotFound : Ambiguous);
            var entry = matches[0];
            if (await ReadQqLyricsAsync(entry,failures,ct,includeTranslation) is not {} content) return new(QualityRejected);
            var parser = new LrcParser();
            var json = JsonSerializer.Serialize(new CommunityOriginal("QqMusic",entry.Id,entry.Track,
                TranslationAlignment.Hash(content.Original),target.DurationMs) { RecordingKey=entry.Mid, AppleAlias=evidence });
            return Evaluate(new(entry.Track,entry.Id,$"https://y.qq.com/n/ryqq/songDetail/{entry.Mid}",
                parser.Parse(content.Original),parser.Parse(content.Translation),true,json));
        }

        AlbumLookup Evaluate(SourcePair pair)
        {
            var meta = CheckedSource(target,source,pair);
            if (meta == null) return new(QualityRejected);
            var original = new LyricsCandidate(long.Parse(pair.Id,Invariant),pair.Track,meta.OriginalRaw,null,false,
                meta.OriginalProviderJson) { ProviderName=source.ToString() };
            var prepared = CommunityTranslationPreprocessing.Prepare(pair.Track,pair.Original,pair.Translation);
            ChineseTranslation? translation = null;
            if ((includeTranslation || source == CommunityTranslationSource.Kugou) && CanTranslate(prepared.Original))
            {
                var anchor = local == null ? prepared.Original : CommunityTranslationPreprocessing.Local(local,target);
                var label = $"{SourceName(source)}社区译文 #{pair.Id}";
                var qq = source == CommunityTranslationSource.QqMusic;
                double? limit = source == CommunityTranslationSource.Amll ? 2000 : null;
                var aligned = TranslationAlignment.Align(anchor,prepared.Original,prepared.Translation,label,pair.Url,
                    out var failure,pair.ExactTimes,limit,qq);
                if (aligned != null) translation = prepared.MarkOrigin(aligned,source);
                else if (local != null && failure is TranslationAlignmentFailure.Text or TranslationAlignmentFailure.TruncatedOriginal &&
                    TranslationAlignment.AlignPartial(anchor,prepared.Original,prepared.Translation,label,pair.Url,
                        pair.ExactTimes,limit,qq) is {} partial)
                    translation = prepared.MarkOrigin(partial.Translation,source,true);
            }
            if (translation == null && (source == CommunityTranslationSource.Kugou || local != null)) return new(Mismatch);
            return new(Found,original,includeTranslation ? translation : null);
        }
    }
}
