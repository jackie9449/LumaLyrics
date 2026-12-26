using System.Text.Json;
using LumaLyrics.Core;
using static LumaLyrics.Infrastructure.TranslationJobRepository;
namespace LumaLyrics.Infrastructure;

public static class TranslationJobExchange
{
    public static TranslationJobTicket Create(string root,Track track,TranslationJobMode mode,string? userInstructions=null,bool includeExistingTranslation=false,LibraryPreparationTarget? expected=null)
        =>CreateCore(root,track,mode,userInstructions,includeExistingTranslation,expected,null);
    internal static TranslationJobTicket CreateCore(string root,Track track,TranslationJobMode mode,string? userInstructions,bool includeExistingTranslation,LibraryPreparationTarget? expected,TranslationAlbumContextBuilder? albumBuilder)
    {
        root=Path.GetFullPath(root);if(!File.Exists(Path.Combine(root,"lyrics.db")))throw new DirectoryNotFoundException("个人资料不可用。");
        using var lyrics=new LyricsRepository(Path.Combine(root,"lyrics.db"),true);using var translations=new TranslationRepository(root);
        track=TrackMetadata.FromAppleSession(track);var binding=lyrics.FindReadOnly(track)??throw new InvalidDataException("请先取得可靠动态原词。");
        var doc=new LrcParser().Parse(binding.Raw,binding.Plain) with{Instrumental=binding.Instrumental};
        if(!doc.IsSynced||doc.Instrumental||!binding.Manual&&!LibraryPrefetcher.QualityOf(binding,track))throw new InvalidDataException("没有可确认的动态原词。");
        var groups=doc.Groups.Select((g,i)=>new TranslationJobGroup(i,g.Text,TranslationAlignment.NeedsChineseTranslation(doc,g.Text))).ToArray();
        if(!groups.Any(g=>g.NeedsTranslation)||TranslationAlignment.IsChinese(string.Join("\n",groups.Select(g=>g.Original))))throw new InvalidDataException("原词不需要中文翻译。");
        var active=translations.FindActive(track,doc);
        if(mode==TranslationJobMode.FillMissing && active is {Record.Manual:false} && OfflineTranslationWorkflow.IsMachine(active.Record.Translation))mode=TranslationJobMode.ReplaceExpected;
        if(mode==TranslationJobMode.FillMissing&&active is not null)throw new InvalidDataException("已有译文，请明确选择重新制作。");
        if(mode==TranslationJobMode.ReplaceExpected&&active is null)throw new InvalidDataException("没有可替换的当前译文。");
        using var db=Open(root);
        var members=lyrics.GetLibraryQueue(true).Where(x=>x.Track==track).ToArray();
        var member=expected is null?(members.Length<=1?members.FirstOrDefault():throw new InvalidDataException("有重复录音记录，请从资料库明确选择。")):members.SingleOrDefault(x=>x.Source.Equals(expected.Key.Source,StringComparison.OrdinalIgnoreCase)&&x.PersistentId==expected.Key.PersistentId)??throw new InvalidDataException("目标已不属于当前资料库。");
        if(expected is not null&&(expected.BindingId!=binding.Id||expected.SourceHash!=TranslationAlignment.Hash(doc.Raw)||expected.ExpectedTranslationRevision!=active?.Revision))throw new InvalidDataException("所选原词或译文已更新，请刷新后重试。");
        if(mode==TranslationJobMode.ReplaceExpected&&members.Length>1)throw new InvalidDataException("多条原生记录共享译文，需要先确认关联影响，未替换。");
        var albumContext=(albumBuilder??new TranslationAlbumContextBuilder(root,lyrics,translations)).Get(track,member?.Source,member?.PersistentId);
        string contextJson=JsonSerializer.Serialize(albumContext,TranslationJobFiles.Json);
        foreach(var old in ReadPendingJobs(root,binding.Id,includeAlbumContext:true).Where(j=>j.Receipt.State==TranslationJobState.AwaitingResult))
            if(old.Ticket.Request.Target.BindingId==binding.Id&&old.Ticket.Request.Mode==mode&&old.Ticket.Request.ExpectedRevision==active?.Revision&&old.Ticket.Request.UserInstructions==userInstructions && JsonSerializer.Serialize(old.Ticket.Request.AlbumContext,TranslationJobFiles.Json)==contextJson && (expected is null || old.Ticket.Request.Target.LibrarySource==expected.Key.Source && old.Ticket.Request.Target.PersistentId==expected.Key.PersistentId))return old.Ticket;
        string id=Guid.NewGuid().ToString("N");
        var request=new TranslationJobRequest(1,id,mode,root,new(track,binding.Id,TranslationAlignment.Hash(doc.Raw),doc.Raw,member?.Source,member?.PersistentId,groups),active?.Revision,DateTimeOffset.UtcNow,binding.Source,userInstructions,includeExistingTranslation?active?.Record.Translation.Lines:null){AlbumContext=albumContext};
        string json=JsonSerializer.Serialize(request,TranslationJobFiles.Json),hash=TranslationAlignment.Hash(json);
        string task=TranslationJobFiles.PathFor(root,id,"task.md"),result=TranslationJobFiles.PathFor(root,id,"translation-result.json");
        string markdown=TranslationJobMarkdown.Render(request,hash,result+".tmp",result,null);
        if(System.Text.Encoding.UTF8.GetByteCount(json)>TranslationJobFiles.MaximumBytes || System.Text.Encoding.UTF8.GetByteCount(markdown)>TranslationJobFiles.MaximumBytes)
            throw new InvalidDataException("专辑参考超过单文件 8 MiB 安全上限；未截断专辑语境或登记任务，请缩小资料范围后重新准备。");
        Execute(db,"ATTACH DATABASE $path AS originals",("$path",Path.Combine(root,"lyrics.db")));
        using(var tx=db.BeginTransaction(deferred:false)){
        var fresh=Scalar(db,"SELECT d.Raw FROM originals.TrackLyricsBindings b JOIN originals.LyricsDocuments d ON d.Id=b.DocumentId WHERE b.Id=$id",("$id",binding.Id));
        var rev=Scalar(db,"SELECT Revision FROM Translations WHERE Fingerprint=$f AND SourceHash=$h",("$f",track.Fingerprint),("$h",request.Target.SourceHash));
        if(member is not null && Scalar(db,"SELECT l.PersistentId FROM originals.LibraryTracks l JOIN originals.LibraryMembership m ON m.Source=l.Source AND m.PersistentId=l.PersistentId WHERE l.Active=1 AND l.Source=$s AND l.PersistentId=$p AND l.Fingerprint=$f",("$s",member.Source),("$p",member.PersistentId),("$f",track.Fingerprint)) is null)throw new InvalidDataException("登记前成员已变化。");
        if(fresh!=doc.Raw||rev!=active?.Revision)throw new InvalidDataException("注册前资料已变化，请重新检查。");
        Execute(db,"INSERT INTO TranslationJobs(Id,Request,RequestHash,State,Receipt) VALUES($id,$r,$h,'Exporting',NULL)",("$id",id),("$r",json),("$h",hash));tx.Commit();}
        Directory.CreateDirectory(Path.GetDirectoryName(task)!);
        TranslationJobFiles.Write(TranslationJobFiles.PathFor(root,id,"request.json"),json);
        TranslationJobFiles.Write(task,markdown);
        Execute(db,"UPDATE TranslationJobs SET State='AwaitingResult' WHERE Id=$id",("$id",id));return new(request,hash,task,result);
    }
    public static TranslationJobBatchResult CreateMissingBatch(string root,IReadOnlyList<Track> selectedTracks)=>TranslationBatchExchange.Create(root,selectedTracks.Select(t=>new TranslationBatchSelection(t,TranslationJobMode.FillMissing)).ToArray());
    public static string Summary(string root)
    {
        using var db=Open(root,true);using var c=Command(db,"SELECT Id,State FROM TranslationJobs");using var r=c.ExecuteReader();int total=0,applied=0,pending=0,submitted=0,attention=0;
        while(r.Read()){total++;string state=r.GetString(1);if(state is "Applied" or "AppliedPartial")applied++;else if(state=="AwaitingResult"){if(File.Exists(TranslationJobFiles.PathFor(root,r.GetString(0),"translation-result.json")))submitted++;else pending++;}else if(state is "Conflict" or "Stale" or "Rejected" or "PartialReady")attention++;}
        return $"任务 {total} · 已接收 {applied} · 待制作 {pending} · 已提交待接收 {submitted} · 需处理 {attention}";
    }
    public static IReadOnlyList<TranslationJobSnapshot> ReadJobs(string root,CancellationToken token=default,bool includeAlbumContext=true)
        =>ReadJobsCore(root,token,includeAlbumContext,false,null);
    internal static IReadOnlyList<TranslationJobSnapshot> ReadPendingJobs(string root,string? bindingId=null,bool includeAlbumContext=false,CancellationToken token=default)
        =>ReadJobsCore(root,token,includeAlbumContext,true,bindingId);
    static IReadOnlyList<TranslationJobSnapshot> ReadJobsCore(string root,CancellationToken token,bool includeAlbumContext,bool pendingOnly,string? bindingId)
    {
        // List views and inbox scans do not need the large, immutable album reference.
        // Project it in SQLite so it never becomes a managed string/object graph.
        token.ThrowIfCancellationRequested();
        using var db=Open(root,true);using var c=Command(db,$"SELECT {(includeAlbumContext?"Request":"json_remove(Request,'$.AlbumContext')")},RequestHash,State,Receipt FROM TranslationJobs WHERE ($pending=0 OR State='AwaitingResult') AND ($binding IS NULL OR json_extract(Request,'$.Target.BindingId')=$binding) ORDER BY rowid DESC",("$pending",pendingOnly),("$binding",bindingId));using var r=c.ExecuteReader();var rows=new List<TranslationJobSnapshot>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();var request=JsonSerializer.Deserialize<TranslationJobRequest>(r.GetString(0),TranslationJobFiles.Json)!;
            var state=Enum.Parse<TranslationJobState>(r.GetString(2));
            var receipt=r.IsDBNull(3)?new(request.JobId,state,state.ToString(),state.ToString(),0,request.Target.Groups.Count(g=>g.NeedsTranslation),null,request.CreatedUtc):JsonSerializer.Deserialize<TranslationJobReceipt>(r.GetString(3),TranslationJobFiles.Json)!;
            if(state is (TranslationJobState.AwaitingResult or TranslationJobState.PartialReady or TranslationJobState.Exporting) && !Path.GetFullPath(request.ProfileRoot).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase))receipt=receipt with{State=TranslationJobState.Stale,Code="ProfileRelocated",Message="个人目录已迁移，请重新生成任务。"};
            rows.Add(new(new(request,r.GetString(1),TranslationJobFiles.PathFor(root,request.JobId,"task.md"),TranslationJobFiles.PathFor(root,request.JobId,"translation-result.json")),receipt));
        }return rows;
    }
    public static TranslationJobValidation Validate(string root,string resultPath)
    {
        string id=Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(resultPath)))!;
        string expected=TranslationJobFiles.PathFor(root,id,Path.GetFileName(resultPath));
        if(!expected.Equals(Path.GetFullPath(resultPath),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("结果路径超出登记任务。");
        var result=TranslationJobFiles.Read<TranslationJobResult>(resultPath,out var resultHash);using var db=Open(root,true);var request=Request(db,id);
        if(!Path.GetFullPath(root).Equals(request.ProfileRoot,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("任务目录已迁移，请重新生成。");
        if(result.RequestSha256!=Scalar(db,"SELECT RequestHash FROM TranslationJobs WHERE Id=$id",("$id",id)))throw new InvalidDataException("任务请求哈希不一致。");
        var count=TranslationJobProtocol.ValidateShape(request,result);
        return new(request,result,resultHash,count.TranslatedCount,count.RequiredCount);
    }
    public static Task<TranslationJobReceipt> ImportAsync(string root,string path,CancellationToken token=default)=>Task.Run(()=>Apply(root,path,null,token),token);
    static TranslationJobReceipt Apply(string root,string path,string? partialRevision,CancellationToken token,LibraryPreparationTarget? expected=null)
    {
        var validation=Validate(root,path);var request=validation.Request;
        if(Path.GetFileName(path)!="translation-result.json")throw new InvalidDataException("只接收已最终化的 translation-result.json。");
        using var db=Open(root);Execute(db,"ATTACH DATABASE $p AS originals",("$p",Path.Combine(root,"lyrics.db")));
        using var tx=db.BeginTransaction(deferred:false);token.ThrowIfCancellationRequested();if(expected is not null)LibrarySongActions.CheckAtWrite(db,expected);
        string state=Scalar(db,"SELECT State FROM TranslationJobs WHERE Id=$id",("$id",request.JobId))!;
        var previous=Scalar(db,"SELECT Receipt FROM TranslationJobs WHERE Id=$id",("$id",request.JobId));
        if(state is not ("AwaitingResult" or "PartialReady"))return previous is null?new(request.JobId,Enum.Parse<TranslationJobState>(state),state,state,0,validation.RequiredCount,null,DateTimeOffset.UtcNow):JsonSerializer.Deserialize<TranslationJobReceipt>(previous,TranslationJobFiles.Json)!;
        string? raw=Scalar(db,"SELECT d.Raw FROM originals.TrackLyricsBindings b JOIN originals.LyricsDocuments d ON d.Id=b.DocumentId JOIN originals.Tracks t ON t.Id=b.TrackId WHERE b.Id=$id AND t.Fingerprint=$f AND d.Instrumental=0 AND d.Plain=0 AND ($duration IS NULL OR t.Duration IS NULL OR abs(t.Duration-$duration)<=5000)",("$id",request.Target.BindingId),("$f",request.Target.Track.Fingerprint),("$duration",request.Target.Track.DurationMs));
        if(partialRevision is not null && (state!="PartialReady" || Scalar(db,"SELECT ResultHash FROM TranslationJobs WHERE Id=$id",("$id",request.JobId))!=validation.ResultSha256))throw new InvalidDataException("部分结果已变化，请重新生成任务。");
        if(request.Target.LibrarySource is { } library && Scalar(db,"SELECT PersistentId FROM originals.LibraryMembership WHERE Source=$s AND PersistentId=$p",("$s",library),("$p",request.Target.PersistentId)) is null)raw=null;
        string? revision=Scalar(db,"SELECT Revision FROM Translations WHERE Fingerprint=$f AND SourceHash=$h",("$f",request.Target.Track.Fingerprint),("$h",request.Target.SourceHash));
        bool machineOnly=Scalar(db,$"SELECT '1' FROM Translations WHERE Fingerprint=$f AND SourceHash=$h AND Manual=0 AND (json_extract(Content,'$.SourceUrl') IN {ArgosLanguages.MachineUrlsSql} OR COALESCE(json_extract(Content,'$.PlatformMachine'),0)=1)",("$f",request.Target.Track.Fingerprint),("$h",request.Target.SourceHash))=="1";
        TranslationJobState next;string message;string? applied=null;
        if(raw is null||TranslationAlignment.Hash(raw)!=request.Target.SourceHash){next=TranslationJobState.Stale;message="原词或录音已变化，原译文保留。";}
        else if(request.Mode==TranslationJobMode.FillMissing?revision is not null&&!machineOnly:revision!=(partialRevision??request.ExpectedRevision)){next=TranslationJobState.Conflict;message="当前译文已变化，未覆盖。";}
        else if((request.Mode==TranslationJobMode.ReplaceExpected||machineOnly)&&validation.TranslatedCount<validation.RequiredCount&&partialRevision is null){next=TranslationJobState.PartialReady;message="有未译行，原译文已保留；可明确采用部分稿。";}
        else
        {
            applied=Guid.NewGuid().ToString("N");var t=request.Target.Track;
            var translation=new ChineseTranslation(request.Target.SourceHash,validation.Result.Lines.Where(l=>request.Target.Groups[l.GroupIndex].NeedsTranslation&&!string.IsNullOrWhiteSpace(l.Chinese)).Select(l=>new TranslationLine(l.GroupIndex,l.Chinese!)).ToArray(),"本地 agent · "+validation.Result.DraftEngine,"local:agent",$"AI 译稿 · {validation.TranslatedCount}/{validation.RequiredCount} 行 · 原词哈希及逐组对应已检查；语义未人工核实",DateTimeOffset.UtcNow,true);
            TranslationRepository.Validate(translation);token.ThrowIfCancellationRequested();
            Execute(db,"INSERT INTO Translations(Fingerprint,SourceHash,Duration,Title,Artist,Album,Content,Manual,Revision) VALUES($f,$h,$d,$t,$a,$al,$c,0,$r) ON CONFLICT(Fingerprint,SourceHash) DO UPDATE SET Content=excluded.Content,Manual=0,Revision=excluded.Revision",("$f",t.Fingerprint),("$h",translation.SourceHash),("$d",t.DurationMs),("$t",t.Title),("$a",t.Artist),("$al",t.Album),("$c",JsonSerializer.Serialize(translation)),("$r",applied));
            Execute(db,"UPDATE PreparationQueue SET State='Draft',OriginalHash=$h,Detail='本地 agent 译文',RetryUtc=NULL WHERE Active=1 AND Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR abs(Duration-$d)<=5000)",("$h",translation.SourceHash),("$f",t.Fingerprint),("$d",t.DurationMs));
            next=validation.TranslatedCount<validation.RequiredCount?TranslationJobState.AppliedPartial:TranslationJobState.Applied;message="已接收中文译稿。";
        }
        var receipt=new TranslationJobReceipt(request.JobId,next,next.ToString(),message,validation.TranslatedCount,validation.RequiredCount,applied,DateTimeOffset.UtcNow);
        Execute(db,"UPDATE TranslationJobs SET State=$s,Receipt=$r,ResultHash=$hash WHERE Id=$id",("$hash",validation.ResultSha256),("$s",next.ToString()),("$r",JsonSerializer.Serialize(receipt,TranslationJobFiles.Json)),("$id",request.JobId));tx.Commit();
        try{TranslationJobFiles.Write(TranslationJobFiles.PathFor(root,request.JobId,"receipt.json"),JsonSerializer.Serialize(receipt,TranslationJobFiles.Json),true);}catch(IOException){}return receipt;
    }
    public static Task<TranslationJobReceipt> ApprovePartialAsync(string root,string jobId,string expectedRevision,CancellationToken token=default,LibraryPreparationTarget? expected=null)=>Task.Run(()=>Apply(root,TranslationJobFiles.PathFor(root,jobId,"translation-result.json"),expectedRevision,token,expected),token);
    public static void Cancel(string root,string jobId){using var db=Open(root);Execute(db,"UPDATE TranslationJobs SET State='Cancelled',Receipt=NULL WHERE Id=$id AND State IN ('AwaitingResult','PartialReady','Exporting')",("$id",jobId));}
    public static Task<bool> RestoreHistoryAsync(string root,Track track,string sourceHash,string historyRevision,string expectedRevision,CancellationToken token=default,LibraryPreparationTarget? expected=null)=>Task.Run(()=>
    {
        using var db=Open(root);Execute(db,"ATTACH DATABASE $p AS originals",("$p",Path.Combine(root,"lyrics.db")));using var tx=db.BeginTransaction(deferred:false);token.ThrowIfCancellationRequested();if(expected is not null)LibrarySongActions.CheckAtWrite(db,expected);
        string? content=Scalar(db,"SELECT Content FROM TranslationHistory WHERE Revision=$r AND Fingerprint=$f AND SourceHash=$h",("$r",historyRevision),("$f",track.Fingerprint),("$h",sourceHash));
        if(content is null)return false;
        var restored=JsonSerializer.Deserialize<ChineseTranslation>(content)??throw new InvalidDataException("历史译文为空。");TranslationRepository.Validate(restored);if(restored.SourceHash!=sourceHash)throw new InvalidDataException("历史原词哈希不一致。");
        using var c=Command(db,"UPDATE Translations SET Content=$c,Manual=(SELECT Manual FROM TranslationHistory WHERE Revision=$old),Revision=$r WHERE Fingerprint=$f AND SourceHash=$h AND Revision=$expected AND EXISTS(SELECT 1 FROM originals.TrackLyricsBindings b JOIN originals.LyricsDocuments d ON d.Id=b.DocumentId JOIN originals.Tracks t ON t.Id=b.TrackId WHERE t.Fingerprint=$f AND lower(d.Hash)=$h)",("$c",content),("$old",historyRevision),("$r",Guid.NewGuid().ToString("N")),("$f",track.Fingerprint),("$h",sourceHash),("$expected",expectedRevision));bool changed=c.ExecuteNonQuery()==1;tx.Commit();return changed;
    },token);
}
