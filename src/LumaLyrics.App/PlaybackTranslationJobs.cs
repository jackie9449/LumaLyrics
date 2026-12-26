using System.IO;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;
public sealed partial class PlaybackCoordinator
{
    TranslationJobInbox? translationInbox;Task? translationInboxTask;EventHandler? translationActivated;
    public string TranslationJobMessage {get;private set;}="只需交接一份批量 MD；agent逐曲处理，可中断续做。";
    void StartTranslationInbox()
    {
        translationInbox=new(store.Root);
        translationActivated=(_,_)=>translationInbox.RequestScan();System.Windows.Application.Current.Activated+=translationActivated;
        translationInbox.Received+=receipt=>{if(!disposed)_=dispatcher.BeginInvoke(()=>{if(disposed)return;InvalidateWorkspace();TranslationJobMessage=receipt.Message;RefreshTranslation();Updated?.Invoke();});};
        translationInboxTask=Task.Run(async()=>{try{await translationInbox.RunAsync(lifetime.Token);}catch(OperationCanceledException){}catch(Exception e){store.Logger.Error("Translation","Translation inbox stopped unexpectedly",e);}});
    }
    public IReadOnlyList<LibraryQueueItem> TranslationLibraryTracks(){using var repo=new LyricsRepository(System.IO.Path.Combine(store.Root,"lyrics.db"),true);return repo.GetLibraryQueue(true);}
    public async Task<TranslationJobBatchResult> CreateTranslationBatchAsync(IReadOnlyList<TranslationBatchSelection> selections,bool preferExisting,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=linked.Token;
        return await TrackWork(Task.Run(async()=>
        {
            if(preferExisting&&Settings.OnlineLookup)
            {
                var updated=selections.ToArray();
                using var lyrics=new LyricsRepository(LyricsPath,true);
                using var tr=new TranslationRepository(DataRoot);
                int errors=0;
                for(int index=0;index<updated.Length && Settings.OnlineLookup;index++)
                {
                    token.ThrowIfCancellationRequested();
                    var item=updated[index];
                    if(item.Mode!=TranslationJobMode.FillMissing || isolated && !injectedService ||
                        lyrics.FindReadOnly(item.Track) is not { Plain:false,Instrumental:false } binding)continue;
                    var doc=new LrcParser().Parse(binding.Raw);
                    var hash=TranslationAlignment.Hash(doc.Raw);
                    if(item.Target is {} expected && (expected.BindingId!=binding.Id || expected.SourceHash!=hash ||
                        expected.ExpectedTranslationRevision!=tr.FindActive(item.Track,doc)?.Revision))continue;
                    var result=await communityTranslation.PrepareAsync(lyrics,tr,item.Track,doc,hash,null,true,
                        token,item.Target==null ? null : Member(item.Target),albumOps.InnerDbGate);
                    if(result.OriginalReplaced && item.Target is {} target && lyrics.FindReadOnly(item.Track) is {} fresh)
                    {
                        var latest=new LrcParser().Parse(fresh.Raw);
                        updated[index]=item with { Target=target with { BindingId=fresh.Id,
                            SourceHash=TranslationAlignment.Hash(latest.Raw),ExpectedTranslationRevision=tr.FindActive(item.Track,latest)?.Revision } };
                    }
                    errors=result.Lookup.State==TranslationLookupState.TransientError ? errors+1 : 0;
                    if(errors>=4)break;
                }
                selections=updated;
            }
            token.ThrowIfCancellationRequested();var batch=TranslationBatchExchange.Create(store.Root,selections,token:token);translationInbox?.RequestScan();return batch;
        },token));
    }
    public void RefreshTranslationJobs(){InvalidateWorkspace();translationInbox?.RequestScan();RefreshTranslation();Updated?.Invoke();}

    internal void ImportLibraryTranslation(LibraryPreparationTarget target,string raw) =>
        albumOps.RunIndividualSync(()=>{LibrarySongActions.Import(DataRoot,target,raw);return true;},
            _=>[new(target.Track,false,target.SourceHash)]);

    internal Task<bool> RestoreLibraryTranslationHistoryAsync(LibraryPreparationTarget target,string revision,CancellationToken token) =>
        TrackWork(albumOps.RunIndividualAsync(ct=>TranslationJobExchange.RestoreHistoryAsync(DataRoot,target.Track,
            target.SourceHash!,revision,target.ExpectedTranslationRevision!,ct,target),
            ok=>ok ? [new(target.Track,false,target.SourceHash)] : [],token));

    internal Task<TranslationJobReceipt> ApproveLibraryPartialTranslationAsync(LibraryPreparationTarget target,string jobId,CancellationToken token) =>
        TrackWork(albumOps.RunIndividualAsync(ct=>TranslationJobExchange.ApprovePartialAsync(DataRoot,jobId,
            target.ExpectedTranslationRevision!,ct,target),
            receipt=>receipt.AppliedRevision!=null ? [new(target.Track,false,target.SourceHash)] : [],token));
}
