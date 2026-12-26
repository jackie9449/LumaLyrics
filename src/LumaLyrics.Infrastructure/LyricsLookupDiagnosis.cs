using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

public static class LyricsLookupDiagnosis
{
    internal static void TraceFailure(AppLog? log,string category,string route,long started,Exception error)
    {
        if (log?.VerboseEnabled == true)
            log.Debug(category,$"route={route} elapsedMs={Environment.TickCount64-started} candidates=0 reason={error.GetType().Name} chosen=(none)");
    }

    internal static void Trace(AppLog? log,string category,string route,long started,Track track,
        IReadOnlyList<LyricsCandidate> candidates,LyricsCandidate? chosen)
    {
        if (log?.VerboseEnabled == true)
        {
            var top=candidates.Select(candidate=>MatchRules.Score(track,candidate)).MaxBy(match=>match.Score);
            string assessment=top is null ? $"reason={DescribeOutcome(track,candidates)}"
                : FormattableString.Invariant($"score={top.Score:0.000} reason={top.Reason}");
            string provider=chosen?.ProviderName switch{"LRCLIB"=>"LRCLIB","NetEase"=>"NetEase","Apple"=>"Apple",
                "QqMusic"=>"QqMusic","Amll"=>"Amll",_=>"Other"};
            string label=chosen is null?"(none)":$"{provider} #{chosen.Id}";
            log.Debug(category,$"route={route} elapsedMs={Environment.TickCount64-started} candidates={candidates.Count} {assessment} chosen={label}");
        }
    }

    public static bool Unavailable(IReadOnlyList<LyricsCandidate> candidates)=>candidates is LyricsLookupResult{UnavailableSources.Count:>0};
    public static string Describe(Track track,IReadOnlyList<LyricsCandidate> candidates)
    {
        string reason=DescribeOutcome(track,candidates);
        if(candidates is LyricsLookupResult{UnavailableSources.Count:>0} partial)reason+="\n部分来源暂不可用："+string.Join("、",partial.UnavailableSources);
        return reason;
    }
    static string DescribeOutcome(Track track,IReadOnlyList<LyricsCandidate> candidates)
        =>candidates.Count>0?AutomaticLyricsMatcher.RejectionReason(track,candidates)
            :Unavailable(candidates)?"来源暂不可用，尚未完成查询"
            :(candidates as LyricsLookupResult)?.CatalogStatus switch
            {
                LyricsCatalogStatus.Unconfirmed=>"来源返回了曲目，但未能确认相同录音",
                LyricsCatalogStatus.MatchedWithoutLyrics=>"已找到对应曲目，但来源未提供原词",
                _=>AutomaticLyricsMatcher.RejectionReason(track,candidates)
            };
}
