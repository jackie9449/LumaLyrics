using System.Globalization;
using System.Text.Json;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
namespace LumaLyrics.Infrastructure;

public sealed record TranslationQueueItem(string Key,Track Track,string OriginalHash,int Priority);
public sealed record TranslationProgress(int Total,int Prepared,int Chinese,int Instrumental,int MissingOriginal,int MissingTranslation,int Mismatch,int Errors,int Pending,bool Running,string Message)
{
    public int Drafts {get;init;}
    public override string ToString()=>$"资料库 {Total} 首 · 来源译文 {Prepared} · AI 译文 {Drafts}\n中文原词 {Chinese} · 纯音乐 {Instrumental} · 待处理 {Pending}\n原词待确认 {MissingOriginal} · 暂无完整译文 {MissingTranslation} · 对应待核 {Mismatch} · 网络待重试 {Errors}\n{Message}";
}
public sealed record StoredTranslation(Track Track,ChineseTranslation Translation,bool Manual);

public sealed partial class TranslationRepository : IDisposable
{
    readonly SqliteConnection db;
    public TranslationRepository(string root,bool readOnly=false)
    {
        if(!readOnly){PersonalLibraryArchive.EnsureOutsideSoftware(root);Directory.CreateDirectory(root);DataDirectoryConfiguration.ProtectFromGit(root);}
        db=new(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"translations.db"),Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString());
        try
        {
        db.Open();using(var version=Command("PRAGMA user_version")){int v=Convert.ToInt32(version.ExecuteScalar());if(v>2 || readOnly&&v is not (1 or 2)){db.Dispose();throw new InvalidDataException("中文译文资料库版本不兼容，请升级浮光歌词。");}}
        if(!readOnly){
            Execute("PRAGMA foreign_keys=ON");
            lock (RepositorySchemaStamp.InitializationGate)
            {
            if (!RepositorySchemaStamp.IsCurrent(db, 2, "translation-1"))
            {
            Execute("""
            PRAGMA foreign_keys=ON;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS Translations(Fingerprint TEXT,SourceHash TEXT,Duration REAL,Title TEXT,Artist TEXT,Album TEXT,Content TEXT NOT NULL,Manual INTEGER DEFAULT 0,PRIMARY KEY(Fingerprint,SourceHash));
            CREATE TABLE IF NOT EXISTS PreparationQueue(Id TEXT PRIMARY KEY,Fingerprint TEXT,Title TEXT,Artist TEXT,Album TEXT,Duration REAL,OriginalHash TEXT,Priority INTEGER,State TEXT DEFAULT 'Pending',Detail TEXT DEFAULT '',RetryUtc TEXT,Active INTEGER DEFAULT 1);
            CREATE INDEX IF NOT EXISTS IX_TranslationQueue ON PreparationQueue(Active,State,Priority);

            """);
            TranslationJobRepository.Migrate(db);
            Execute(AlbumSchema);
            RepositorySchemaStamp.MarkCurrent(db, "translation-1");
            }
            }
        }
        albumsAvailable = !readOnly || LyricsSchemaLookup.HasTable(db,"AlbumSourcePreferences");
        appliedAvailable = !readOnly || LyricsSchemaLookup.HasTable(db,"AlbumAppliedTranslations");
        }
        catch { db.Dispose(); throw; }
    }
    SqliteCommand Command(string sql,params (string,object?)[] parameters)
    {var c=db.CreateCommand();c.CommandText=sql;foreach(var (key,value) in parameters)c.Parameters.AddWithValue(key,value??DBNull.Value);return c;}
    void Execute(string sql,params (string,object?)[] p){using var c=Command(sql,p);c.ExecuteNonQuery();}
    public static void Validate(ChineseTranslation translation)
    {
        if(!PersonalLibraryArchive.IsHash(translation.SourceHash) || translation.Lines is null || translation.Lines.Count is <1 or >20000 || string.IsNullOrWhiteSpace(translation.Source) || translation.Source.Length>2000 || translation.SourceUrl is null || translation.SourceUrl.Length>4000 || string.IsNullOrWhiteSpace(translation.Review))throw new InvalidDataException("中文译文记录不完整。");
        var indexes=new HashSet<int>();
        foreach(var line in translation.Lines)if(line is null || line.GroupIndex<0 || line.GroupIndex>20000 || !indexes.Add(line.GroupIndex) || string.IsNullOrWhiteSpace(line.Text) || line.Text.Length>4000)throw new InvalidDataException("中文译文的逐行对应无效。");
    }
    public ChineseTranslation? Find(Track input,LyricsDocument document)=>Find(input,document,null);
    internal ChineseTranslation? Find(Track input,LyricsDocument document,string? precomputedHash)
    {
        if(document.Instrumental || !document.IsSynced)return null;
        var track=TrackMetadata.FromAppleSession(input);
        var hash=precomputedHash??TranslationAlignment.Hash(document.Raw);
        using var c=Command("SELECT Content FROM Translations WHERE Fingerprint=$f AND SourceHash=$h AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000)",("$f",track.Fingerprint),("$h",hash),("$d",track.DurationMs));
        if(c.ExecuteScalar() is not string content)return null;
        var translation=Read(content);
        return translation.SourceHash==hash && translation.Lines.All(l=>l.GroupIndex<document.Groups.Count && TranslationAlignment.IsLyricText(document.Groups[l.GroupIndex].Text))?translation:null;
    }
    internal static ChineseTranslation Read(string content)
    {if(content.Length>4*1024*1024)throw new InvalidDataException("中文译文记录过大。");var t=JsonSerializer.Deserialize<ChineseTranslation>(content)??throw new InvalidDataException("中文译文为空。");Validate(t);return t;}
    public void Save(Track input,ChineseTranslation translation,bool manual=false)
        => SaveCore(input,translation,manual,skipIdentical:false);

    public int RequeueMachineTranslations()
    {
        using var command = Command($"""
            UPDATE PreparationQueue AS q SET State='Pending',RetryUtc=NULL,Detail=''
            WHERE Active=1 AND State IN ('Prepared','Draft') AND EXISTS(
                SELECT 1 FROM Translations t WHERE t.Fingerprint=q.Fingerprint AND t.SourceHash=q.OriginalHash
                AND (t.Duration IS NULL OR q.Duration IS NULL OR ABS(t.Duration-q.Duration)<=5000)
                AND t.Manual=0 AND (json_extract(t.Content,'$.SourceUrl') IN {ArgosLanguages.MachineUrlsSql}
                OR COALESCE(json_extract(t.Content,'$.PlatformMachine'),0)=1))
            """);
        return command.ExecuteNonQuery();
    }

    public bool SaveManualSelectionChecked(Track track, LyricsDocument original, ChineseTranslation translation,
        string? expectedRevision, LibraryQueueItem? expectedLibrary, string expectedBindingId)
    {
        var path = Path.Combine(Path.GetDirectoryName(db.DataSource)!, "lyrics.db");
        if (!File.Exists(path)) return false;
        track = TrackMetadata.FromAppleSession(track);
        Execute("ATTACH DATABASE $path AS originals", ("$path", path));
        try
        {
            using var tx = db.BeginTransaction(deferred:false);
            using var check = Command("""
                SELECT d.Raw FROM originals.TrackLyricsBindings b JOIN originals.Tracks t ON t.Id=b.TrackId
                JOIN originals.LyricsDocuments d ON d.Id=b.DocumentId WHERE b.Id=$id AND t.Fingerprint=$f
                AND ($d IS NULL OR t.Duration IS NULL OR abs(t.Duration-$d)<=5000) AND d.Plain=0 AND d.Instrumental=0
                """, ("$id",expectedBindingId),("$f",track.Fingerprint),("$d",track.DurationMs));
            if (check.ExecuteScalar() is not string raw || raw != original.Raw ||
                !MatchesAttachedMember(track,expectedLibrary) ||
                !SelectManual(track,new LrcParser().Parse(raw),translation,expectedRevision)) return false;
            tx.Commit();
            return true;
        }
        finally { Execute("DETACH DATABASE originals"); }
    }

    public bool SaveManualSelection(Track track,LyricsDocument original,ChineseTranslation translation,string? expectedRevision)
    {
        using var transaction=db.BeginTransaction(deferred:false);
        if(!SelectManual(track,original,translation,expectedRevision))return false;
        transaction.Commit();
        return true;
    }

    bool SelectManual(Track track,LyricsDocument original,ChineseTranslation translation,string? expectedRevision)
    {
        if(!original.IsSynced || original.Instrumental || translation.SourceHash!=TranslationAlignment.Hash(original.Raw) ||
            translation.Lines.Any(line=>line.GroupIndex<0 || line.GroupIndex>=original.Groups.Count ||
                !TranslationAlignment.IsLyricText(original.Groups[line.GroupIndex].Text)))return false;
        if(FindActive(track,original)?.Revision!=expectedRevision)return false;
        SaveCore(track,translation,manual:true,skipIdentical:true);
        RemoveAlbumTranslation(track,translation.SourceHash);
        return true;
    }

    internal bool MergeDesktop(Track track,ChineseTranslation translation,bool manual)
        => SaveCore(track,translation,manual,skipIdentical:true);

    private bool SaveCore(Track input,ChineseTranslation translation,bool manual,bool skipIdentical)
    {
        Validate(translation);var track=TrackMetadata.FromAppleSession(input);
        using var command=Command("""
            INSERT INTO Translations(Fingerprint,SourceHash,Duration,Title,Artist,Album,Content,Manual) VALUES($f,$h,$d,$t,$a,$al,$c,$m)
            ON CONFLICT(Fingerprint,SourceHash) DO UPDATE SET Content=excluded.Content,Manual=excluded.Manual,Duration=excluded.Duration
            WHERE (Translations.Manual=0 OR excluded.Manual=1)
              AND (excluded.Manual=1 OR COALESCE(json_extract(excluded.Content,'$.PlatformMachine'),0)=0)
              AND (NOT $skip OR Translations.Manual<>excluded.Manual OR Translations.Content<>excluded.Content)
            """,("$f",track.Fingerprint),("$h",translation.SourceHash),("$d",track.DurationMs),("$t",track.Title),("$a",track.Artist),("$al",track.Album),("$c",JsonSerializer.Serialize(translation)),("$m",manual),("$skip",skipIdentical));
        return command.ExecuteNonQuery()==1;
    }
    public bool SaveMissing(Track input,ChineseTranslation translation,bool replaceMachine=true)
    {
        Validate(translation);var track=TrackMetadata.FromAppleSession(input);
        using var command=Command($"INSERT INTO Translations(Fingerprint,SourceHash,Duration,Title,Artist,Album,Content,Manual) VALUES($f,$h,$d,$t,$a,$al,$c,0) ON CONFLICT(Fingerprint,SourceHash) DO UPDATE SET Content=excluded.Content,Duration=excluded.Duration WHERE $replaceMachine AND Translations.Manual=0 AND (json_extract(Translations.Content,'$.SourceUrl') IN {ArgosLanguages.MachineUrlsSql} OR COALESCE(json_extract(Translations.Content,'$.PlatformMachine'),0)=1)",("$f",track.Fingerprint),("$h",translation.SourceHash),("$d",track.DurationMs),("$t",track.Title),("$a",track.Artist),("$al",track.Album),("$c",JsonSerializer.Serialize(translation)),("$replaceMachine",replaceMachine && !OfflineTranslationWorkflow.IsMachine(translation)));
        return command.ExecuteNonQuery()==1;
    }
    public void MarkPrepared(Track track,ChineseTranslation translation)=>Execute("UPDATE PreparationQueue SET State='Prepared',Detail=$review,OriginalHash=$h,RetryUtc=NULL WHERE Active=1 AND Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000)",("$review",translation.Review),("$f",track.Fingerprint),("$h",translation.SourceHash),("$d",track.DurationMs));
    public IReadOnlyList<StoredTranslation> ReadAll()
    {
        using var c=Command("SELECT Title,Artist,Album,Duration,Content,Manual FROM Translations ORDER BY Fingerprint,SourceHash");using var r=c.ExecuteReader();var records=new List<StoredTranslation>();
        while(r.Read())records.Add(new(new(r.GetString(0),r.GetString(1),r.GetString(2),r.IsDBNull(3)?null:r.GetDouble(3)),Read(r.GetString(4)),r.GetBoolean(5)));return records;
    }
    public void Sync(IReadOnlyList<(string Key,Track Track,string Hash,int Priority)> rows)
    {
        using var tx=db.BeginTransaction();Execute("UPDATE PreparationQueue SET Active=0");
        using var upsert=Command("""
            INSERT INTO PreparationQueue(Id,Fingerprint,Title,Artist,Album,Duration,OriginalHash,Priority,Active) VALUES($id,$f,$t,$a,$al,$d,$h,$p,1)
            ON CONFLICT(Id) DO UPDATE SET
            State=CASE WHEN PreparationQueue.Fingerprint<>excluded.Fingerprint OR PreparationQueue.OriginalHash<>excluded.OriginalHash OR ABS(COALESCE(PreparationQueue.Duration,0)-COALESCE(excluded.Duration,0))>5000 THEN 'Pending' ELSE PreparationQueue.State END,
            RetryUtc=CASE WHEN PreparationQueue.Fingerprint<>excluded.Fingerprint OR PreparationQueue.OriginalHash<>excluded.OriginalHash THEN NULL ELSE PreparationQueue.RetryUtc END,
            Fingerprint=excluded.Fingerprint,Title=excluded.Title,Artist=excluded.Artist,Album=excluded.Album,Duration=excluded.Duration,OriginalHash=excluded.OriginalHash,Priority=excluded.Priority,Active=1
            """);
        upsert.Transaction=tx;
        var id=upsert.Parameters.Add("$id",SqliteType.Text);
        var fingerprint=upsert.Parameters.Add("$f",SqliteType.Text);
        var title=upsert.Parameters.Add("$t",SqliteType.Text);
        var artist=upsert.Parameters.Add("$a",SqliteType.Text);
        var album=upsert.Parameters.Add("$al",SqliteType.Text);
        var duration=upsert.Parameters.Add("$d",SqliteType.Real);
        var originalHash=upsert.Parameters.Add("$h",SqliteType.Text);
        var order=upsert.Parameters.Add("$p",SqliteType.Integer);
        upsert.Prepare();
        foreach(var (key,track,hash,priority) in rows)
        {
            id.Value=key;
            fingerprint.Value=track.Fingerprint;
            title.Value=track.Title;
            artist.Value=track.Artist;
            album.Value=track.Album;
            duration.Value=(object?)track.DurationMs??DBNull.Value;
            originalHash.Value=hash;
            order.Value=priority;
            upsert.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public IReadOnlyList<TranslationQueueItem> Queue()
    {
        using var c=Command("SELECT Id,Title,Artist,Album,Duration,OriginalHash,Priority FROM PreparationQueue WHERE Active=1 AND State NOT IN ('Prepared','Draft','Chinese','Instrumental') AND (RetryUtc IS NULL OR RetryUtc<$now) ORDER BY Priority,Id",("$now",DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)));using var r=c.ExecuteReader();var list=new List<TranslationQueueItem>();
        while(r.Read())list.Add(new(r.GetString(0),new(r.GetString(1),r.GetString(2),r.GetString(3),r.IsDBNull(4)?null:r.GetDouble(4)),r.GetString(5),r.GetInt32(6)));return list;
    }
    public void SetState(TranslationQueueItem item,string state,string detail,string? hash=null)
    {
        if(state is not ("Prepared" or "Draft" or "Chinese" or "Instrumental" or "MissingOriginal" or "MissingTranslation" or "Mismatch" or "Error" or "Pending"))throw new ArgumentException("Unknown translation preparation state",nameof(state));
        Execute("UPDATE PreparationQueue SET State=$s,Detail=$detail,OriginalHash=COALESCE($h,OriginalHash),RetryUtc=$retry WHERE Id=$id",("$s",state),("$detail",detail),("$h",hash),("$retry",state is "Prepared" or "Draft" or "Chinese" or "Instrumental" or "Pending"?null:DateTimeOffset.UtcNow.Add(state=="Error"?TimeSpan.FromMinutes(15):TimeSpan.FromDays(7)).ToString("O",CultureInfo.InvariantCulture)),("$id",item.Key));
    }
    public void MarkDraft(Track track,string hash)=>Execute("UPDATE PreparationQueue SET State='Draft',Detail='AI 译稿 · 待校对',OriginalHash=$h,RetryUtc=NULL WHERE Active=1 AND Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000)",("$f",track.Fingerprint),("$h",hash),("$d",track.DurationMs));
    public void ResetRetries()=>Execute("UPDATE PreparationQueue SET RetryUtc=NULL WHERE State NOT IN ('Prepared','Draft','Chinese','Instrumental')");
    public TranslationProgress Progress(string message="",bool running=false)
    {
        using var c=Command("SELECT State,COUNT(*) FROM PreparationQueue WHERE Active=1 GROUP BY State");using var r=c.ExecuteReader();var counts=new Dictionary<string,int>();while(r.Read())counts[r.GetString(0)]=r.GetInt32(1);
        return new(counts.Values.Sum(),counts.GetValueOrDefault("Prepared"),counts.GetValueOrDefault("Chinese"),counts.GetValueOrDefault("Instrumental"),counts.GetValueOrDefault("MissingOriginal"),counts.GetValueOrDefault("MissingTranslation"),counts.GetValueOrDefault("Mismatch"),counts.GetValueOrDefault("Error"),counts.GetValueOrDefault("Pending"),running,message){Drafts=counts.GetValueOrDefault("Draft")};
    }
    public static void CheckDatabase(string path)
    {
        using var db=PersonalLibrarySnapshot.Open(path);using var c=db.CreateCommand();c.CommandText="PRAGMA quick_check";if(c.ExecuteScalar() is not "ok")throw new InvalidDataException("中文译文数据库校验失败。");
        c.CommandText="PRAGMA user_version";if(Convert.ToInt32(c.ExecuteScalar()) is not (1 or 2))throw new InvalidDataException("中文译文数据库版本不受支持。");
        c.CommandText="SELECT Content FROM Translations";using var r=c.ExecuteReader();while(r.Read())Read(r.GetString(0));
    }
    public ActiveTranslationRevision? FindActive(Track track,LyricsDocument document)
    {
        if(document.Instrumental||!document.IsSynced)return null;track=TrackMetadata.FromAppleSession(track);
        var hash=TranslationAlignment.Hash(document.Raw);
        using var c=Command("SELECT Content,Revision,Manual FROM Translations WHERE Fingerprint=$f AND SourceHash=$h AND ($d IS NULL OR Duration IS NULL OR abs(Duration-$d)<=5000)",("$f",track.Fingerprint),("$h",hash),("$d",track.DurationMs));
        using var r=c.ExecuteReader();if(!r.Read())return null;var translation=Read(r.GetString(0));return translation.SourceHash==hash && translation.Lines.All(l=>l.GroupIndex<document.Groups.Count&&TranslationAlignment.IsLyricText(document.Groups[l.GroupIndex].Text))?new(r.GetString(1),new(track,translation,r.GetBoolean(2))):null;
    }

    public IReadOnlyList<TranslationHistoryEntry> ReadHistory(Track track,string hash)
    {
        var rows=new List<TranslationHistoryEntry>();
        using var version=Command("PRAGMA user_version");if(Convert.ToInt32(version.ExecuteScalar())<2)return rows;
        using var c=Command("SELECT Revision,Title,Artist,Album,Duration,Content,Manual,ReplacedUtc FROM TranslationHistory WHERE Fingerprint=$f AND SourceHash=$h ORDER BY rowid DESC",("$f",TrackMetadata.FromAppleSession(track).Fingerprint),("$h",hash));
        using var r=c.ExecuteReader();while(r.Read())rows.Add(new(r.GetString(0),new(new(r.GetString(1),r.GetString(2),r.GetString(3),r.IsDBNull(4)?null:r.GetDouble(4)),Read(r.GetString(5)),r.GetBoolean(6)),"替换前版本",DateTimeOffset.Parse(r.GetString(7)),null));return rows;
    }
    public void Dispose()=>db.Dispose();
}
