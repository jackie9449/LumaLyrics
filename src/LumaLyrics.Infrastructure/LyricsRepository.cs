using LumaLyrics.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
namespace LumaLyrics.Infrastructure;

public sealed class LyricsRepository : ILyricsRepository, IDisposable
{
    readonly SqliteConnection db;
    readonly bool failurePoliciesAvailable;
    public const string PolicyRetryReason="匹配规则已更新，等待重新评估原词。";
    public int RequeuedForPolicy {get;private set;}
    LyricsBinding ILyricsRepository.Save(Track track,string raw,string source,bool manual,bool instrumental,bool plain,string? providerJson)=>Save(track,raw,source,manual,instrumental,plain,providerJson);
    public LyricsRepository(string path,bool readOnly=false)
    {
        db = new(new SqliteConnectionStringBuilder{DataSource=path,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate}.ToString()); db.Open();
        if(readOnly){using var check=db.CreateCommand();check.CommandText="PRAGMA user_version";if(Convert.ToInt32(check.ExecuteScalar())!=5)throw new InvalidDataException("原词库版本不兼容。");using var tables=db.CreateCommand();tables.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='LookupFailurePolicy'";failurePoliciesAvailable=Convert.ToInt32(tables.ExecuteScalar())==1;return;}
        using(var version=db.CreateCommand())
        {
            version.CommandText="PRAGMA user_version";var old=Convert.ToInt32(version.ExecuteScalar());
            if(old is >0 and <5)
            {
                var backup=path+".pre-v5.backup";
                if(!File.Exists(backup)){using var destination=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=backup,Pooling=false}.ToString());destination.Open();db.BackupDatabase(destination);}
            }
        }
        int schemaVersion;using(var version=db.CreateCommand()){version.CommandText="PRAGMA user_version";schemaVersion=Convert.ToInt32(version.ExecuteScalar());if(schemaVersion>5)throw new InvalidDataException("歌词数据库来自更新版本，请升级浮光歌词。");}
        Execute("""
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS Tracks(Id TEXT PRIMARY KEY, Fingerprint TEXT NOT NULL, Title TEXT, Artist TEXT, Album TEXT, Duration REAL);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Fingerprint ON Tracks(Fingerprint);
            CREATE TABLE IF NOT EXISTS LyricsDocuments(Id TEXT PRIMARY KEY, Raw TEXT NOT NULL, Source TEXT, Hash TEXT, FetchedUtc TEXT, Instrumental INTEGER, ParserVersion INTEGER DEFAULT 1, Plain INTEGER DEFAULT 0, ProviderJson TEXT);
            CREATE TABLE IF NOT EXISTS TrackLyricsBindings(Id TEXT PRIMARY KEY, TrackId TEXT REFERENCES Tracks(Id), DocumentId TEXT REFERENCES LyricsDocuments(Id), Manual INTEGER, UNIQUE(TrackId));
            CREATE TABLE IF NOT EXISTS SyncOffsets(BindingId TEXT PRIMARY KEY REFERENCES TrackLyricsBindings(Id) ON DELETE CASCADE, Offset REAL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS LookupFailures(Fingerprint TEXT PRIMARY KEY, ExpiresUtc TEXT);
            CREATE TABLE IF NOT EXISTS LookupFailurePolicy(Fingerprint TEXT PRIMARY KEY,ExpiresUtc TEXT,PolicyVersion INTEGER);
            CREATE TABLE IF NOT EXISTS LyricsPolicyState(Id INTEGER PRIMARY KEY,PolicyVersion INTEGER);
            CREATE TABLE IF NOT EXISTS LibraryTracks(Source TEXT, PersistentId TEXT, Title TEXT, Artist TEXT, Album TEXT, Duration REAL, Fingerprint TEXT, State TEXT DEFAULT 'Pending', Detail TEXT, RetryUtc TEXT, Active INTEGER DEFAULT 1, LyricsKind TEXT DEFAULT '', PRIMARY KEY(Source,PersistentId));
            CREATE INDEX IF NOT EXISTS IX_LibraryTracks_State ON LibraryTracks(Active,State);
            CREATE INDEX IF NOT EXISTS IX_LibraryTracks_Fingerprint ON LibraryTracks(Fingerprint);
            CREATE TABLE IF NOT EXISTS LibraryMembership(Source TEXT NOT NULL, PersistentId TEXT NOT NULL, PRIMARY KEY(Source,PersistentId));
            CREATE TABLE IF NOT EXISTS LibrarySyncState(Id INTEGER PRIMARY KEY CHECK(Id=1), Source TEXT NOT NULL, ContentDigest TEXT NOT NULL, TrackCount INTEGER NOT NULL);
            -- Earlier version-5 writers also replace membership through this delete.
            CREATE TRIGGER IF NOT EXISTS InvalidateLibrarySyncState AFTER DELETE ON LibraryMembership
            WHEN EXISTS(SELECT 1 FROM LibrarySyncState WHERE Id=1)
            BEGIN DELETE FROM LibrarySyncState WHERE Id=1; END;
            """);
        var columns=new HashSet<string>();using(var c=Command("PRAGMA table_info(LyricsDocuments)")){using var r=c.ExecuteReader();while(r.Read())columns.Add(r.GetString(1));}
        var libraryColumns=new HashSet<string>();using(var c=Command("PRAGMA table_info(LibraryTracks)")){using var r=c.ExecuteReader();while(r.Read())libraryColumns.Add(r.GetString(1));}
        using(var migration=db.BeginTransaction())
        {
            if(!columns.Contains("Plain"))Execute("ALTER TABLE LyricsDocuments ADD COLUMN Plain INTEGER DEFAULT 0");
            if(!columns.Contains("ProviderJson"))Execute("ALTER TABLE LyricsDocuments ADD COLUMN ProviderJson TEXT");
            if(!libraryColumns.Contains("LyricsKind"))Execute("ALTER TABLE LibraryTracks ADD COLUMN LyricsKind TEXT DEFAULT ''");
            if(schemaVersion<5)Execute("UPDATE LibraryTracks SET State='Pending',RetryUtc=NULL,LyricsKind='' WHERE State='Cached'");
            if(schemaVersion<5)Execute("PRAGMA user_version=5");
            migration.Commit();
        }
        failurePoliciesAvailable=true;
        using(var policy=db.BeginTransaction(deferred:false))
        {
            using var current=Command("SELECT PolicyVersion FROM LyricsPolicyState WHERE Id=1");int version=Convert.ToInt32(current.ExecuteScalar());
            if(version<AutomaticLyricsMatcher.PolicyVersion)
            {
                using var reset=Command("""
                    UPDATE LibraryTracks SET State='Pending',RetryUtc=NULL,Detail=$reason WHERE Active=1 AND State NOT IN ('Cached','Manual')
                    AND (Fingerprint IN (SELECT Fingerprint FROM LookupFailures) OR Fingerprint IN (SELECT Fingerprint FROM LibraryTracks WHERE State='Incomplete'))
                    AND NOT EXISTS(SELECT 1 FROM Tracks t JOIN TrackLyricsBindings b ON b.TrackId=t.Id WHERE t.Fingerprint=LibraryTracks.Fingerprint AND b.Manual=1)
                    """,("$reason",PolicyRetryReason));RequeuedForPolicy=reset.ExecuteNonQuery();
                Execute("DELETE FROM LookupFailures");Execute("DELETE FROM LookupFailurePolicy");
                Execute("INSERT INTO LyricsPolicyState VALUES(1,$v) ON CONFLICT(Id) DO UPDATE SET PolicyVersion=excluded.PolicyVersion",("$v",AutomaticLyricsMatcher.PolicyVersion));
            }
            policy.Commit();
        }
    }
    SqliteCommand Command(string sql, params (string, object?)[] parameters)
    {
        var c = db.CreateCommand(); c.CommandText = sql;
        foreach (var (key, value) in parameters) c.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return c;
    }
    void Execute(string sql, params (string, object?)[] p) { using var c = Command(sql, p); c.ExecuteNonQuery(); }
    string? FindTrack(Track track)=>FindTrackWithDuration(track)?.Id;
    (string Id,double? Duration)? FindTrackWithDuration(Track track)
    {
        using var c = Command("SELECT Id, Duration FROM Tracks WHERE Fingerprint=$f", ("$f", track.Fingerprint));
        using var r = c.ExecuteReader();
        while(r.Read())
        {
            double? duration=r.IsDBNull(1)?null:r.GetDouble(1);
            if(!track.DurationMs.HasValue || !duration.HasValue || Math.Abs(duration.Value-track.DurationMs.Value)<=5000)
                return (r.GetString(0),duration);
        }
        return null;
    }
    public LyricsBinding? Find(Track track)=>FindCore(track,true);
    public LyricsBinding? FindReadOnly(Track track)=>FindCore(track,false);
    LyricsBinding? FindCore(Track track,bool updateDuration)
    {
        track=TrackMetadata.FromAppleSession(track);
        var match=FindTrackWithDuration(track);
        // Keep bindings created by 0.1's combined GSMTC artist field usable.
        match??=FindTrackWithDuration(track with{Artist=track.Artist+" — "+track.Album,Album=""});
        if(match is not { } found)return null;
        string id=found.Id;
        if(updateDuration && track.DurationMs is { } duration && (found.Duration is null || Math.Abs(found.Duration.Value-duration)>0.001))
            Execute("UPDATE Tracks SET Duration=$d WHERE Id=$id",("$d",duration),("$id",id));
        using var c = Command("SELECT b.Id,b.TrackId,d.Raw,d.Source,b.Manual,COALESCE(o.Offset,0),d.Instrumental,d.Plain,d.ProviderJson FROM TrackLyricsBindings b JOIN LyricsDocuments d ON b.DocumentId=d.Id LEFT JOIN SyncOffsets o ON o.BindingId=b.Id WHERE b.TrackId=$id", ("$id", id));
        using var r = c.ExecuteReader();
        return r.Read() ? new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetDouble(5), r.GetBoolean(6), r.GetBoolean(7),r.IsDBNull(8)?null:r.GetString(8)) : null;
    }
    public bool IsCurrentLibraryMember(LibraryQueueItem member)
    {
        using var check=Command("""
            SELECT Title,Artist,Album,Duration FROM LibraryTracks l
            WHERE l.Source=$source AND l.PersistentId=$id AND l.Active=1
              AND EXISTS(SELECT 1 FROM LibraryMembership m WHERE m.Source=l.Source AND m.PersistentId=l.PersistentId)
            """,("$source",member.Source),("$id",member.PersistentId));
        using var reader=check.ExecuteReader();
        return reader.Read() && member.Track==new Track(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.IsDBNull(3)?null:reader.GetDouble(3));
    }
    void RequireCurrentLibraryMember(Track track,LibraryQueueItem member)
    {
        if(TrackMetadata.FromAppleSession(member.Track)!=track || !IsCurrentLibraryMember(member))
            throw new InvalidDataException("写入前资料库成员已变化，未保存自动歌词。");
    }
    public LyricsBinding? SaveStaticFallback(Track track,IReadOnlyList<LyricsCandidate> candidates,LibraryQueueItem? expectedLibrary=null)
    {
        var selected=AutomaticLyricsMatcher.SelectStatic(track,candidates);
        return selected is null?null:Save(track,selected.Content,selected.SourceLabel+LyricsBinding.StaticFallbackSourceSuffix,false,plain:true,
            providerJson:selected.RawJson,expectedLibrary:expectedLibrary,preserveReliable:true);
    }
    public LyricsBinding Save(Track track, string raw, string source, bool manual, bool instrumental = false, bool plain = false, string? providerJson = null,LibraryQueueItem? expectedLibrary=null,bool onlyIfMissing=false,bool preserveReliable=false,string? expectedBindingId=null)
    {
        track=TrackMetadata.FromAppleSession(track);
        using var tx = db.BeginTransaction(deferred:false);
        if(expectedLibrary is {} member)RequireCurrentLibraryMember(track,member);
        var current=FindReadOnly(track);
        if(manual && expectedLibrary is not null && current?.Id!=expectedBindingId)
            throw new InvalidDataException("所选歌曲的原词已变化，请从歌曲列表重新打开手动查词。");
        if(current?.Manual==true && !manual){tx.Commit();return current;}
        if(!manual && instrumental && current?.StaticFallback==true){tx.Commit();return current;}
        if(!manual&&onlyIfMissing&&current is not null){tx.Commit();return current;}
        if(!manual&&preserveReliable&&current is not null&&(plain&&current.StaticFallback || LibraryPrefetcher.QualityOf(current,track))){tx.Commit();return current;}
        if(!manual && current is not null && current.Source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal)
            && !source.StartsWith("Apple Music · 本机 TTML",StringComparison.Ordinal) && LibraryPrefetcher.QualityOf(current,track)){tx.Commit();return current;}
        string trackId = FindTrack(track) ?? Guid.NewGuid().ToString("N");
        UpsertTrack(trackId,track,updateDuration:true);
        var binding=ReplaceBinding(trackId,raw,source,manual,instrumental,plain,providerJson);
        bool automaticReady=LibraryPrefetcher.QualityOf(binding,track);
        Execute("UPDATE LibraryTracks SET State=$state,LyricsKind=$kind,RetryUtc=NULL,Detail=NULL WHERE Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000)",("$state",manual?"Manual":automaticReady?"Cached":"Incomplete"),("$kind",automaticReady?instrumental?"Instrumental":"Synced":""),("$f",track.Fingerprint),("$d",track.DurationMs));
        tx.Commit(); ClearFailure(track);
        return binding;
    }
    public IReadOnlyList<(LibraryQueueItem Member, LyricsBinding Binding)> SaveManualInstrumentalBatch(
        IReadOnlyList<(LibraryQueueItem Member, string? ExpectedBindingId)> targets)
    {
        if(targets.Count==0)return [];
        using var tx=db.BeginTransaction(deferred:false);
        var validated=new (LibraryQueueItem Member,Track Track)[targets.Count];
        for(int i=0;i<targets.Count;i++)
        {
            var (member,expectedBindingId)=targets[i];
            var track=TrackMetadata.FromAppleSession(member.Track);
            RequireCurrentLibraryMember(track,member);
            if(FindReadOnly(track)?.Id!=expectedBindingId)
                throw new InvalidDataException("所选歌曲的原词已变化，请从歌曲列表重新打开手动查词。");
            validated[i]=(member,track);
        }

        var bindings=new Dictionary<string,LyricsBinding>();
        var saved=new (LibraryQueueItem Member,LyricsBinding Binding)[targets.Count];
        for(int i=0;i<validated.Length;i++)
        {
            var (member,track)=validated[i];
            // FindTrack also sees recordings inserted earlier in this transaction.
            string trackId=FindTrack(track)??Guid.NewGuid().ToString("N");
            if(!bindings.TryGetValue(trackId,out var binding))
            {
                // Keep the stored duration so processing one member cannot move another outside the match window.
                UpsertTrack(trackId,track,updateDuration:false);
                binding=ReplaceBinding(trackId,"","手动标记纯音乐",true,true,false,null);
                bindings.Add(trackId,binding);
                Execute("""
                    UPDATE LibraryTracks SET State='Manual',LyricsKind='Instrumental',RetryUtc=NULL,Detail=NULL
                    WHERE Fingerprint=$f AND (Duration IS NULL OR EXISTS(
                        SELECT 1 FROM Tracks t WHERE t.Id=$id AND (t.Duration IS NULL OR ABS(LibraryTracks.Duration-t.Duration)<=5000)))
                    """,("$f",track.Fingerprint),("$id",trackId));
                ClearFailure(track);
            }
            if(member.Track.Fingerprint!=track.Fingerprint)
                Execute("""
                    UPDATE LibraryTracks SET State='Manual',LyricsKind='Instrumental',RetryUtc=NULL,Detail=NULL
                    WHERE Source=$source AND PersistentId=$id
                    """,("$source",member.Source),("$id",member.PersistentId));
            saved[i]=(member,binding);
        }
        tx.Commit();
        return saved;
    }
    void UpsertTrack(string trackId,Track track,bool updateDuration)
    {
        string conflict=updateDuration?"DO UPDATE SET Duration=COALESCE(excluded.Duration,Tracks.Duration)":"DO NOTHING";
        Execute("INSERT INTO Tracks VALUES($id,$f,$t,$a,$al,$d) ON CONFLICT(Id) "+conflict,
            ("$id",trackId),("$f",track.Fingerprint),("$t",track.Title),("$a",track.Artist),("$al",track.Album),("$d",track.DurationMs));
    }
    LyricsBinding ReplaceBinding(string trackId,string raw,string source,bool manual,bool instrumental,bool plain,string? providerJson)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))); string docId = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO LyricsDocuments(Id,Raw,Source,Hash,FetchedUtc,Instrumental,Plain,ProviderJson) VALUES($id,$raw,$s,$h,$utc,$i,$p,$json)", ("$id", docId), ("$raw", raw), ("$s", source), ("$h", hash), ("$utc", DateTimeOffset.UtcNow.ToString("O")), ("$i", instrumental), ("$p", plain), ("$json", providerJson));
        // A different document gets a fresh offset. Never carry calibration across lyric versions.
        Execute("DELETE FROM TrackLyricsBindings WHERE TrackId=$t", ("$t", trackId));
        string bindingId = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO TrackLyricsBindings VALUES($id,$t,$d,$m)", ("$id", bindingId), ("$t", trackId), ("$d", docId), ("$m", manual));
        return new(bindingId, trackId, raw, source, manual, 0, instrumental, plain,providerJson);
    }
    public void SetOffset(string id, double ms) => Execute("INSERT INTO SyncOffsets VALUES($id,$o) ON CONFLICT(BindingId) DO UPDATE SET Offset=excluded.Offset", ("$id", id), ("$o", ms));
    public void RestoreAutomatic(Track track) { track=TrackMetadata.FromAppleSession(track);var id = FindTrack(track); Execute("DELETE FROM TrackLyricsBindings WHERE TrackId=$id", ("$id", id));Execute("UPDATE LibraryTracks SET State='Pending',LyricsKind='',RetryUtc=NULL WHERE Fingerprint=$f",("$f",track.Fingerprint));ClearFailure(track); }
    public bool HasFailure(Track track)
    {
        track=TrackMetadata.FromAppleSession(track);
        if(!failurePoliciesAvailable)return false;
        using var c = Command("SELECT f.ExpiresUtc FROM LookupFailures f JOIN LookupFailurePolicy p ON p.Fingerprint=f.Fingerprint AND p.ExpiresUtc=f.ExpiresUtc WHERE f.Fingerprint=$f AND p.PolicyVersion=$v", ("$f", track.Fingerprint),("$v",AutomaticLyricsMatcher.PolicyVersion));
        return c.ExecuteScalar() is string s && DateTimeOffset.TryParse(s, out var t) && t > DateTimeOffset.UtcNow;
    }
    public void RememberFailure(Track track)
    {
        track=TrackMetadata.FromAppleSession(track);
        string expires=DateTimeOffset.UtcNow.AddHours(6).ToString("O");
        Execute("INSERT INTO LookupFailures VALUES($f,$e) ON CONFLICT(Fingerprint) DO UPDATE SET ExpiresUtc=excluded.ExpiresUtc",("$f",track.Fingerprint),("$e",expires));
        Execute("INSERT INTO LookupFailurePolicy VALUES($f,$e,$v) ON CONFLICT(Fingerprint) DO UPDATE SET ExpiresUtc=excluded.ExpiresUtc,PolicyVersion=excluded.PolicyVersion",("$f",track.Fingerprint),("$e",expires),("$v",AutomaticLyricsMatcher.PolicyVersion));
    }
    public void ClearFailure(Track track){track=TrackMetadata.FromAppleSession(track);Execute("DELETE FROM LookupFailures WHERE Fingerprint=$f",("$f",track.Fingerprint));Execute("DELETE FROM LookupFailurePolicy WHERE Fingerprint=$f",("$f",track.Fingerprint));}
    public void RecordLookupFailure(Track track,string reason,bool unavailable,bool noCandidates,bool suppress=false,LibraryQueueItem? expectedLibrary=null)
    {
        track=TrackMetadata.FromAppleSession(track);using var tx=db.BeginTransaction(deferred:false);
        if(expectedLibrary is {} member && (TrackMetadata.FromAppleSession(member.Track)!=track || !IsCurrentLibraryMember(member)))return;
        var current=FindReadOnly(track);if(current is not null&&(current.Manual||LibraryPrefetcher.QualityOf(current,track))){tx.Commit();return;}
        string state=unavailable?"Error":noCandidates && current?.StaticFallback!=true?"Missing":"Incomplete";
        string retry=DateTimeOffset.UtcNow.Add(unavailable?TimeSpan.FromMinutes(15):TimeSpan.FromDays(1)).ToString("O");
        const string update="UPDATE LibraryTracks SET State=$state,Detail=$detail,RetryUtc=$retry,LyricsKind='' WHERE Active=1 AND ";
        if(expectedLibrary is {} target)
            Execute(update+"Source=$s AND PersistentId=$p",("$state",state),("$detail",reason),("$retry",retry),("$s",target.Source),("$p",target.PersistentId));
        else
            Execute(update+"Fingerprint=$f AND ($d IS NULL OR Duration IS NULL OR ABS(Duration-$d)<=5000)",("$state",state),("$detail",reason),("$retry",retry),("$f",track.Fingerprint),("$d",track.DurationMs));
        if(suppress&&!unavailable)RememberFailure(track);else ClearFailure(track);tx.Commit();
    }
    public void ClearNetworkCache()
    {
        // Imported lyrics and their calibration are personal data, including automatic imports.
        Execute("DELETE FROM LookupFailures");Execute("DELETE FROM LookupFailurePolicy");
    }
    public void SyncLibrary(LibrarySnapshot snapshot,CancellationToken token=default,Func<bool>? stillCurrent=null)
    {
        // This profile selects one native library. Replace only its derived
        // membership; historical rows, documents and manual bindings survive.
        CheckCurrent();
        var digest=LibraryContentDigest(snapshot,token);
        using var tx=db.BeginTransaction();
        using var current=Command("""
            SELECT 1 FROM LibrarySyncState WHERE Id=1 AND Source=$s AND ContentDigest=$digest AND TrackCount=$count
                AND (SELECT COUNT(*) FROM LibraryTracks WHERE Active=1)=$count
                AND (SELECT COUNT(*) FROM LibraryMembership)=$count
                AND (SELECT COUNT(*) FROM LibraryMembership m JOIN LibraryTracks l ON l.Source=m.Source AND l.PersistentId=m.PersistentId
                     WHERE m.Source=$s AND l.Active=1)=$count
            """,("$s",snapshot.Path),("$digest",digest),("$count",snapshot.Tracks.Count));
        bool unchanged=current.ExecuteScalar() is not null;
        CheckCurrent();
        if(unchanged){tx.Commit();return;}

        Execute("UPDATE LibraryTracks SET Active=0");Execute("DELETE FROM LibraryMembership");
        using var upsert=Command("""
            INSERT INTO LibraryTracks(Source,PersistentId,Title,Artist,Album,Duration,Fingerprint,Active)
            VALUES($s,$id,$t,$ar,$al,$d,$f,1)
            ON CONFLICT(Source,PersistentId) DO UPDATE SET
            State=CASE WHEN LibraryTracks.Fingerprint<>excluded.Fingerprint OR ABS(COALESCE(LibraryTracks.Duration,0)-COALESCE(excluded.Duration,0))>5000 THEN 'Pending' ELSE LibraryTracks.State END,
            RetryUtc=CASE WHEN LibraryTracks.Fingerprint<>excluded.Fingerprint OR ABS(COALESCE(LibraryTracks.Duration,0)-COALESCE(excluded.Duration,0))>5000 THEN NULL ELSE LibraryTracks.RetryUtc END,
            Title=excluded.Title,Artist=excluded.Artist,Album=excluded.Album,Duration=excluded.Duration,Fingerprint=excluded.Fingerprint,Active=1
            """,("$s",snapshot.Path));
        upsert.Transaction=tx;
        var id=upsert.Parameters.Add("$id",SqliteType.Text);
        var title=upsert.Parameters.Add("$t",SqliteType.Text);
        var artist=upsert.Parameters.Add("$ar",SqliteType.Text);
        var album=upsert.Parameters.Add("$al",SqliteType.Text);
        var duration=upsert.Parameters.Add("$d",SqliteType.Real);
        var fingerprint=upsert.Parameters.Add("$f",SqliteType.Text);
        upsert.Prepare();
        using var membership=Command("INSERT INTO LibraryMembership(Source,PersistentId) VALUES($s,$id)",("$s",snapshot.Path));
        membership.Transaction=tx;
        var memberId=membership.Parameters.Add("$id",SqliteType.Text);
        membership.Prepare();
        foreach(var item in snapshot.Tracks)
        {
            token.ThrowIfCancellationRequested();
            var track=item.Track;
            id.Value=item.PersistentId;
            title.Value=track.Title;
            artist.Value=track.Artist;
            album.Value=track.Album;
            duration.Value=(object?)track.DurationMs??DBNull.Value;
            fingerprint.Value=track.Fingerprint;
            upsert.ExecuteNonQuery();
            memberId.Value=item.PersistentId;
            membership.ExecuteNonQuery();
        }
        Execute("""
            INSERT INTO LibrarySyncState(Id,Source,ContentDigest,TrackCount) VALUES(1,$s,$digest,$count)
            ON CONFLICT(Id) DO UPDATE SET Source=excluded.Source,ContentDigest=excluded.ContentDigest,TrackCount=excluded.TrackCount
            """,("$s",snapshot.Path),("$digest",digest),("$count",snapshot.Tracks.Count));
        CheckCurrent();
        tx.Commit();

        void CheckCurrent()
        {
            token.ThrowIfCancellationRequested();
            if(stillCurrent?.Invoke()==false)throw new OperationCanceledException();
        }
    }
    static string LibraryContentDigest(LibrarySnapshot snapshot,CancellationToken token)
    {
        using var hash=SHA256.Create();
        using var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        using var writer=new BinaryWriter(stream,Encoding.UTF8,leaveOpen:true);
        writer.Write(snapshot.Path);
        writer.Write(snapshot.Tracks.Count);
        foreach(var item in snapshot.Tracks)
        {
            token.ThrowIfCancellationRequested();
            var track=item.Track;
            writer.Write(item.PersistentId);
            writer.Write(track.Fingerprint);
            writer.Write(track.Title);
            writer.Write(track.Artist);
            writer.Write(track.Album);
            writer.Write(track.DurationMs.HasValue);
            if(track.DurationMs is {} duration)writer.Write(duration);
        }
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }
    public IReadOnlyList<LibraryQueueItem> GetLibraryQueue(bool includeDeferred=false,bool cachedOnly=false)
    {
        using var c=Command("""
            SELECT Source,PersistentId,Title,Artist,Album,Duration FROM LibraryTracks
            WHERE Active=1 AND EXISTS(SELECT 1 FROM LibraryMembership m WHERE m.Source=LibraryTracks.Source AND m.PersistentId=LibraryTracks.PersistentId)
                AND (State NOT IN ('Cached','Manual') OR $all=1 OR $cached=1) AND ($cached=0 OR State='Cached') AND ($all=1 OR RetryUtc IS NULL OR RetryUtc<$now)
            ORDER BY CASE WHEN Detail=$policy THEN -1 WHEN State='Pending' THEN 0 WHEN State='Error' THEN 2 ELSE 1 END,
                LOWER(Artist),LOWER(Album),Source,PersistentId
            """,("$all",includeDeferred),("$cached",cachedOnly),("$now",DateTimeOffset.UtcNow.ToString("O")),("$policy",PolicyRetryReason));
        using var r=c.ExecuteReader();var result=new List<LibraryQueueItem>();
        while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),new(r.GetString(2),r.GetString(3),r.GetString(4),r.IsDBNull(5)?null:r.GetDouble(5))));return result;
    }
    public LibraryProgress GetLibraryProgress(string message="",bool running=false)
    {
        using var c=Command("SELECT State,LyricsKind,COUNT(*) FROM LibraryTracks WHERE Active=1 AND EXISTS(SELECT 1 FROM LibraryMembership m WHERE m.Source=LibraryTracks.Source AND m.PersistentId=LibraryTracks.PersistentId) GROUP BY State,LyricsKind");using var r=c.ExecuteReader();var counts=new Dictionary<string,int>();int synced=0,instrumental=0;
        while(r.Read()){var state=r.GetString(0);int count=r.GetInt32(2);counts[state]=counts.GetValueOrDefault(state)+count;if(state=="Cached"){if(r.GetString(1)=="Instrumental")instrumental+=count;else if(r.GetString(1)=="Synced")synced+=count;}}
        return new(counts.Values.Sum(),counts.GetValueOrDefault("Cached"),counts.GetValueOrDefault("Missing")+counts.GetValueOrDefault("Incomplete"),counts.GetValueOrDefault("Error"),running,message){Synced=synced,Instrumental=instrumental,Manual=counts.GetValueOrDefault("Manual")};
    }
    public void SetLibraryState(LibraryQueueItem item,string state,string detail,string kind="")
    {
        Execute("UPDATE LibraryTracks SET State=$state,Detail=$detail,LyricsKind=$kind,RetryUtc=$retry WHERE Active=1 AND Fingerprint=$f AND Source=$s AND PersistentId=$id",("$f",item.Track.Fingerprint),("$state",state),("$detail",detail),("$kind",kind),("$retry",state is "Cached" or "Manual" or "Pending"?null:DateTimeOffset.UtcNow.Add(state=="Error"?TimeSpan.FromMinutes(15):TimeSpan.FromDays(1)).ToString("O")),("$s",item.Source),("$id",item.PersistentId));
    }
    public void ResetLibraryRetries()
    {
        using var transaction=db.BeginTransaction();
        Execute("UPDATE LibraryTracks SET RetryUtc=NULL,State='Pending' WHERE Active=1 AND State NOT IN ('Cached','Manual')");
        Execute("DELETE FROM LookupFailures WHERE Fingerprint IN (SELECT Fingerprint FROM LibraryTracks WHERE Active=1 AND State='Pending')");Execute("DELETE FROM LookupFailurePolicy WHERE Fingerprint NOT IN (SELECT Fingerprint FROM LookupFailures)");transaction.Commit();
    }
    public void Dispose() => db.Dispose();
}
