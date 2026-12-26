using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;
public enum TranslationLookupState {Found,NotFound,Mismatch,Offline,TransientError,MissingOriginal,NotRequired}
public sealed record TranslationLookupResult(Track Track,TranslationLookupState State,string Message);
public sealed record TranslationWorkflowResult(TranslationLookupResult Lookup,TranslationJobTicket? Ticket)
{
    public bool OriginalReplaced {get;init;}
    public IReadOnlyList<TranslationCandidate>? Candidates {get;init;}
}
public sealed class TranslationWorkflow(string root,ITranslationProvider provider)
{
    public async Task<TranslationWorkflowResult> PrepareAsync(Track track,bool onlineLookup,bool createTaskIfMissing,CancellationToken token,IReadOnlyList<TranslationCandidate>? previousLookup=null,LibraryQueueItem? expectedLibrary=null,bool allowReplaceAutomaticOriginal=false)
    {
        using var lyrics=new LyricsRepository(Path.Combine(root,"lyrics.db"),readOnly:!allowReplaceAutomaticOriginal);using var translations=new TranslationRepository(root);
        return await PrepareAsync(lyrics,translations,track,onlineLookup,createTaskIfMissing,token,previousLookup,expectedLibrary,allowReplaceAutomaticOriginal:allowReplaceAutomaticOriginal);
    }
    public async Task<TranslationWorkflowResult> PrepareAsync(LyricsRepository lyrics,TranslationRepository translations,Track track,bool onlineLookup,bool createTaskIfMissing,CancellationToken token,IReadOnlyList<TranslationCandidate>? previousLookup=null,LibraryQueueItem? expectedLibrary=null,SemaphoreSlim? dbGate=null,bool allowReplaceAutomaticOriginal=false,string? expectedBindingId=null)
    {
        LyricsBinding? binding;
        LyricsDocument doc;
        if(dbGate is not null)await dbGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            binding=lyrics.FindReadOnly(track);
            if(binding is null || expectedBindingId!=null && binding.Id!=expectedBindingId || binding.Plain || binding.Instrumental || !binding.Manual && !LibraryPrefetcher.QualityOf(binding,track))
                return new(new(track,TranslationLookupState.MissingOriginal,"没有可靠动态原词。"),null);
            doc=new LrcParser().Parse(binding.Raw);
            if(translations.FindActive(track,doc) is {} existing && (existing.Record.Manual || !OfflineTranslationWorkflow.IsMachine(existing.Record.Translation)))
                return new(new(track,TranslationLookupState.Found,"沿用已有译文。"),null);
        }
        finally{dbGate?.Release();}
        if(!doc.Groups.Any(g=>TranslationAlignment.NeedsChineseTranslation(doc,g.Text))||TranslationAlignment.IsChinese(string.Join("\n",doc.Groups.Select(g=>g.Text))))return new(new(track,TranslationLookupState.NotRequired,"无需翻译。"),null);
        var state=onlineLookup?TranslationLookupState.NotFound:TranslationLookupState.Offline;string message=onlineLookup?"来源暂无可用译文。":"离线制作任务。";
        IReadOnlyList<TranslationCandidate>? candidates=null;
        if(onlineLookup)
        {
            try
            {
                candidates=previousLookup??await provider.LookupAsync(track,token);token.ThrowIfCancellationRequested();
                var local=CommunityTranslationPreprocessing.Local(doc,track);
                foreach(var candidate in candidates)
                {
                    if(!NetEaseTranslationProvider.RecordingMatches(track,candidate)||!AutomaticLyricsMatcher.Assess(candidate.OriginalCandidate).Accepted)continue;
                    var parser=new LrcParser();
                    var pair=CommunityTranslationPreprocessing.Prepare(candidate.Track,parser.Parse(candidate.Original),parser.Parse(candidate.Translated));
                    var aligned=TranslationAlignment.Align(local,pair.Original,pair.Translation,
                        SourceName(candidate,pair),candidate.SourceUrl);
                    if(aligned is null){state=TranslationLookupState.Mismatch;continue;}
                    if(dbGate is not null)await dbGate.WaitAsync(token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var fresh=lyrics.FindReadOnly(track);
                        if(fresh?.Id!=binding.Id || TranslationAlignment.Hash(fresh.Raw)!=TranslationAlignment.Hash(doc.Raw))
                            throw new InvalidDataException("原词已变化，请重新准备。");
                        if(expectedLibrary is {} member && !lyrics.IsCurrentLibraryMember(member))
                            throw new InvalidDataException("所选记录已变化。");
                        aligned=pair.MarkOrigin(aligned,CommunityTranslationSource.NetEase);
                        bool saved=translations.SaveMissing(track,aligned);
                        var active=translations.FindActive(track,doc);
                        if(active is null){state=TranslationLookupState.Mismatch;continue;}
                        if(!active.Record.Manual && OfflineTranslationWorkflow.IsMachine(active.Record.Translation))continue;
                        return new(new(track,TranslationLookupState.Found,saved?"已有来源译文可用。":"沿用已有译文。"),null);
                    }
                    finally{dbGate?.Release();}
                }
                if(dbGate is not null)await dbGate.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if(lyrics.FindReadOnly(track)?.Id!=binding.Id)throw new InvalidDataException("原词已变化，请重新准备。");
                    if(translations.FindActive(track,doc) is not null)
                        return new(new(track,TranslationLookupState.Found,"已有译文可用。"),null){Candidates=candidates};
                }
                finally{dbGate?.Release();}
                if(allowReplaceAutomaticOriginal && CanReplaceOriginal(binding))
                {
                    var parser=new LrcParser();
                    foreach(var candidate in candidates)
                    {
                        token.ThrowIfCancellationRequested();
                        if(string.IsNullOrWhiteSpace(candidate.Translated) ||
                            !NetEaseTranslationProvider.RecordingMatches(track,candidate) ||
                            !AutomaticLyricsMatcher.Assess(candidate.OriginalCandidate).Accepted)continue;
                        var pair=CommunityTranslationPreprocessing.Prepare(candidate.Track,parser.Parse(candidate.Original),parser.Parse(candidate.Translated));
                        var neOriginal=pair.Original;
                        if(pair.IsPlatformMachine || !HasBodyEvidence(track,doc,neOriginal))continue;
                        if(TranslationAlignment.IsChinese(string.Join("\n",neOriginal.Groups.Select(g=>g.Text).Where(TranslationAlignment.IsLyricText))))continue;
                        var selfAligned=TranslationAlignment.Align(neOriginal,neOriginal,pair.Translation,
                            SourceName(candidate,pair),candidate.SourceUrl);
                        if(selfAligned is null)continue;

                        if(dbGate is not null)await dbGate.WaitAsync(token);
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            var fresh=lyrics.FindReadOnly(track);
                            if(fresh?.Id!=binding.Id || !CanReplaceOriginal(fresh) ||
                                TranslationAlignment.Hash(fresh.Raw)!=TranslationAlignment.Hash(doc.Raw))break;
                            if(expectedLibrary is {} member && !lyrics.IsCurrentLibraryMember(member))
                                throw new InvalidDataException("所选记录已变化。");
                            if(translations.FindActive(track,doc) is not null)break;
                            var revision=translations.FindActive(track,neOriginal)?.Revision;
                            if(!translations.CommitPair(track,PairedOriginalSnapshot.Capture(binding),null,candidate.Original,
                                $"网易云音乐 #{candidate.Id} · 录音与时间轴检查",candidate.OriginalCandidate.RawJson!,
                                selfAligned,revision,false,expectedLibrary,token))continue;
                            return new(new(track,TranslationLookupState.Found,"已同步采用带社区译文的验证原词。"),null){OriginalReplaced=true,Candidates=candidates};
                        }
                        finally{dbGate?.Release();}
                    }
                }
            }
            catch(LyricsProviderException){state=TranslationLookupState.TransientError;message="来源暂不可用；可以制作本地任务。";}
        }
        token.ThrowIfCancellationRequested();TranslationJobTicket? ticket=null;
        if(createTaskIfMissing)
        {
            if(dbGate is not null)await dbGate.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                ticket=TranslationJobExchange.Create(root,track,TranslationJobMode.FillMissing);
            }
            catch(InvalidDataException){if(translations.Find(track,doc) is null)throw;}
            finally{dbGate?.Release();}
        }
        return new(new(track,state,message),ticket){Candidates=candidates};
    }

    internal readonly record struct BodyEvidence(int LocalCount, int SourceCount, int Anchors, bool Truncated)
    {
        public bool EnoughAnchors => Anchors >= 2 &&
            (Math.Min(LocalCount,SourceCount) >= 4 || Anchors * 2 >= Math.Min(LocalCount,SourceCount));
    }

    internal static bool HasBodyEvidence(Track track,LyricsDocument current,LyricsDocument proposed) =>
        CompareBodies(track,current,proposed,false) is { EnoughAnchors:true, Truncated:false };

    internal static BodyEvidence CompareBodies(Track track,LyricsDocument current,LyricsDocument proposed,bool timed)
    {
        var local=Body(current);
        var source=Body(proposed);
        bool truncated=source.Length*4<local.Length*3 || source.Sum(row=>row.Text.Length)*10<local.Sum(row=>row.Text.Length)*7;
        var anchors=local.ToLookup(row=>row.Text);
        int matched=source.Where(row=>anchors[row.Text].Any(match=>!timed || Math.Abs(row.Time-match.Time)<=2000))
            .Select(row=>row.Text).Distinct().Count();
        return new(local.Length,source.Length,matched,truncated);

        (string Text,double Time)[] Body(LyricsDocument doc)=>CommunityTranslationPreprocessing.Local(doc,track).Groups
            .Where(g=>TranslationAlignment.IsLyricText(g.Text) && !TranslationAlignment.IsVocalization(g.Text))
            .Select(g=>(MatchRules.Normalize(g.Text),g.TimeMs+doc.FileOffsetMs)).ToArray();
    }

    public static ChineseTranslation? AlignAnchored(Track track,LyricsDocument local,TranslationCandidate candidate)
    {
        var parser=new LrcParser();
        var pair=CommunityTranslationPreprocessing.Prepare(candidate.Track,parser.Parse(candidate.Original),parser.Parse(candidate.Translated));
        var aligned=TranslationAlignment.Align(CommunityTranslationPreprocessing.Local(local,track),pair.Original,pair.Translation,
            SourceName(candidate,pair)+" · 专辑位置核验",candidate.SourceUrl);
        return aligned is null?null:pair.MarkOrigin(aligned,CommunityTranslationSource.NetEase);
    }

    static string SourceName(TranslationCandidate candidate,CommunityTranslationPreprocessing pair)=>
        pair.IsPlatformMachine ? $"网易云音乐平台机翻（{pair.Engine}） #{candidate.Id}" : $"网易云音乐社区译文 #{candidate.Id}";

    static bool CanReplaceOriginal(LyricsBinding binding)=>!binding.Manual && binding.OffsetMs==0
        && !binding.Source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal);
}
