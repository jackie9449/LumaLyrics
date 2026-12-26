using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

public sealed record TranslationCandidate(long Id,Track Track,string Original,string Translated,string SourceUrl,
    NetEaseArtistAliasEvidence? ArtistAliasEvidence=null)
{
    public bool Instrumental {get;init;}
    internal bool Uncollected {get;init;}
    public string? InstrumentalEvidence {get;init;}
    public long? CatalogAlbumId {get;init;}
    public NetEaseReleaseEvidence? ReleaseEvidence {get;init;}
    public NetEaseSameAudioEvidence? SameAudioEvidence {get;init;}
    internal LyricsCandidate CatalogCandidate=>NetEaseTranslationProvider.CatalogCandidate(Id,Track,CatalogAlbumId,ReleaseEvidence,SameAudioEvidence);
    internal LyricsCandidate Recording=>CatalogCandidate with
    {
        SyncedLyrics=Instrumental?null:Original,
        Instrumental=Instrumental
    };
    public LyricsCandidate OriginalCandidate=>Recording with
    {
        RawJson=JsonSerializer.Serialize(new NetEaseOriginal("NetEase",Id,Track,Original,SourceUrl,Instrumental,
            InstrumentalEvidence,CatalogAlbumId,ReleaseEvidence,ArtistAliasEvidence){SameAudioEvidence=SameAudioEvidence})
    };
    public LyricsCandidate OriginalCandidateFor(Track local)=>CompatibleRecording(local,OriginalCandidate);

    internal LyricsCandidate CompatibleRecording(Track local,LyricsCandidate candidate)
    {
        local=TrackMetadata.FromAppleSession(local);
        if(MatchRules.Score(local,candidate).Eligible)return candidate;
        return NetEaseRecording.AdditionalCreditsMatch(local,candidate.Track)
            || ArtistAliasEvidence?.Matches(local,candidate,CatalogAlbumId)==true
            ?candidate with{Track=candidate.Track with{Artist=local.Artist}}:candidate;
    }
}
public sealed record NetEaseOriginal(string Provider,long Id,Track Track,string Original,string SourceUrl,bool Instrumental=false,
    string? InstrumentalEvidence=null,long? CatalogAlbumId=null,NetEaseReleaseEvidence? ReleaseEvidence=null,
    NetEaseArtistAliasEvidence? ArtistAliasEvidence=null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseSameAudioEvidence? SameAudioEvidence {get;init;}
}
public interface ITranslationProvider
{
    Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track,CancellationToken token);
}

public sealed partial class NetEaseTranslationProvider : ITranslationProvider,IManualLyricsSearch,IAutomaticLyricsSearch,IDisposable
{
    const int AlbumHintCapacity=128;
    const int AlbumDirectoryCapacity=64;
    const int AlbumArtistCreditCapacity=128;
    sealed record CatalogSong(LyricsCandidate Candidate,long? AlbumId,int Disc,int Number,NetEaseReleaseEvidence? ReleaseEvidence=null,
        NetEaseArtistAliasEvidence? ArtistAliasEvidence=null)
    {
        public IReadOnlyList<NetEaseArtistCredit> Credits {get;init;}=[];
    }
    internal sealed record RecordingLookup(IReadOnlyList<TranslationCandidate> Candidates,LyricsCatalogStatus CatalogStatus,
        bool CatalogUnavailable=false,AppleLocalizedRelease? VerifiedRelease=null);
    sealed class SessionCache
    {
        public readonly Dictionary<(string Artist,string Album),(long AlbumId,DateTimeOffset Expires)> AlbumHints=new();
        public readonly Dictionary<(string Artist,string Album),(IReadOnlyList<CatalogSong> Songs,DateTimeOffset Expires)> AlbumDirectory=new();
        public readonly Dictionary<long,(IReadOnlyList<NetEaseArtistCredit> Credits,DateTimeOffset Expires)> AlbumArtistCredits=new();
        public readonly Dictionary<AppleLocalizedRelease,CachedRelease> CheckedReleases=new();
        public readonly Dictionary<long,ParsedAlbumDetail> CheckedAlbumDetails=new();
        public readonly Dictionary<(long AppleAlbumId,long AppleSongId),CachedTrackAlias> CheckedTrackAliases=new();
    }
    SessionCache sessionCache=new();
    readonly AsyncLookupFlight<(Track Track, bool PreferTranslation, bool SeekPair, SessionCache Cache),RecordingLookup> recordingFlights=new();
    readonly AppLog? log;
    readonly SemaphoreSlim albumGate=new(1,1);
    readonly HttpClient client;readonly SemaphoreSlim gate=new(1,1);readonly TimeSpan interval;DateTimeOffset next;
    long rateRetryTicks;
    internal bool IsRateLimited=>DateTimeOffset.UtcNow.UtcTicks<Interlocked.Read(ref rateRetryTicks);
    public NetEaseTranslationProvider(HttpMessageHandler? handler=null,TimeSpan? minimumInterval=null,HttpMessageHandler? appleCatalogHandler=null,AppLog? log=null)
    {
        this.log=log;
        interval=minimumInterval??TimeSpan.FromSeconds(1);
        client=handler is null?new():new(handler);client.BaseAddress=new("https://music.163.com/");client.Timeout=TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LumaLyrics/0.15.0 (https://github.com/jackie9449/LumaLyrics)");
        client.DefaultRequestHeaders.Referrer=client.BaseAddress;
        if(handler is null || appleCatalogHandler is not null)appleCatalog=new(appleCatalogHandler,log);
    }
    async Task<JsonDocument> GetAsync(string uri,CancellationToken token)
    {
        string operation=uri.StartsWith("api/song/lyric?",StringComparison.Ordinal)?"lyric":
            uri.StartsWith("api/search/",StringComparison.Ordinal)?"catalog-search":
            uri.StartsWith("api/v1/album/",StringComparison.Ordinal)?"album-v1":
            uri.StartsWith("api/album/",StringComparison.Ordinal)?"album":"other";
        try { await gate.WaitAsync(token); }
        catch(OperationCanceledException)
        {
            log?.Debug("NetEase",$"operation={operation} requestOutcome=cancelled-while-queued");
            throw;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if(IsRateLimited)throw new LyricsProviderException("中文译文来源仍处于限流等待期，继续查询其他来源。",429);
            var delay=next-DateTimeOffset.UtcNow;if(delay>TimeSpan.Zero)await Task.Delay(delay,token);
            var started=DateTimeOffset.UtcNow;
            next=started+interval;
            using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode==HttpStatusCode.TooManyRequests)
            {
                next=response.Headers.RetryAfter?.Date??DateTimeOffset.UtcNow+(response.Headers.RetryAfter?.Delta??TimeSpan.FromMinutes(1));
                Interlocked.Exchange(ref rateRetryTicks,next.UtcTicks);
                log?.Warn("NetEase",$"HTTP 429 rate limit, retry in {Math.Max(0,Math.Ceiling((next-DateTimeOffset.UtcNow).TotalSeconds))} seconds.");
                throw new LyricsProviderException("中文译文来源暂时限流，稍后重试。",429);
            }
            if(!response.IsSuccessStatusCode)
            {
                log?.Warn("NetEase",$"operation={operation} requestOutcome=http-failure status={(int)response.StatusCode}");
                throw new LyricsProviderException($"中文译文来源暂不可用（{(int)response.StatusCode}）。",(int)response.StatusCode);
            }
            if(response.Content.Headers.ContentLength>2*1024*1024)throw new LyricsProviderException("译文响应超过 2 MB。");
            using var input=await response.Content.ReadAsStreamAsync(token);using var output=new MemoryStream();var buffer=new byte[8192];int count;
            while((count=await input.ReadAsync(buffer,token))>0){if(output.Length+count>2*1024*1024)throw new LyricsProviderException("译文响应超过 2 MB。");await output.WriteAsync(buffer.AsMemory(0,count),token);}
            var document=JsonDocument.Parse(output.GetBuffer().AsMemory(0,(int)output.Length));
            // Apply JSON rate limits before the next request can enter the gate.
            try{CheckCode(document.RootElement);return document;}
            catch{document.Dispose();throw;}
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            log?.Warn("NetEase",$"operation={operation} requestOutcome=timeout");
            throw new LyricsProviderException("中文译文查询超时，稍后重试。");
        }
        catch(HttpRequestException)
        {
            log?.Warn("NetEase",$"operation={operation} requestOutcome=network-failure");
            throw new LyricsProviderException("无法连接中文译文来源，稍后重试。");
        }
        catch(IOException)
        {
            log?.Warn("NetEase",$"operation={operation} requestOutcome=response-read-failure");
            throw;
        }
        catch(OperationCanceledException)
        {
            log?.Debug("NetEase",$"operation={operation} requestOutcome=cancelled");
            throw;
        }
        catch(JsonException)
        {
            log?.Warn("NetEase",$"operation={operation} requestOutcome=malformed-json");
            throw;
        }
        finally{gate.Release();}
    }

    async Task<JsonDocument> GetAlbumDetailAsync(long albumId,CancellationToken token,Action<JsonElement>? readIncompleteAlbum=null,
        bool requireTrackPositions=false,Action? onV1=null)
    {
        try
        {
            var detail=await GetAsync($"api/album/{albumId}",token);
            var root=detail.RootElement;
            if(!root.TryGetProperty("album",out var album) || album.ValueKind!=JsonValueKind.Object
                || Integer(album,"size")<=0)return detail;
            var parent=AlbumSongsParent(root,album);
            if(HasSongs(parent) && (!requireTrackPositions || HasAnyTrackPosition(parent)))return detail;

            using(detail)
            {
                readIncompleteAlbum?.Invoke(album);
            }
            log?.Warn("NetEase","Album detail returned no songs or track positions, falling back to api/v1/album/{id}.");
        }
        catch(LyricsProviderException ex) when(ex.StatusCode==-462)
        {
            log?.Warn("NetEase","Album detail returned code -462, falling back to api/v1/album/{id}.");
        }
        onV1?.Invoke();
        return await GetAsync($"api/v1/album/{albumId}",token);
    }

    public static bool RecordingMatches(Track local,Track candidate)
        =>RecordingMatches(local,new LyricsCandidate(0,candidate,null,null,false));

    internal static bool RecordingMatches(Track local,TranslationCandidate candidate)
    {
        if(candidate.SameAudioEvidence?.Reference?.TrackAlias is not null)return false;
        var recording=candidate.CatalogCandidate;
        if(candidate.ReleaseEvidence?.TrackAlias is not null)
            return candidate.SameAudioEvidence is null && candidate.ArtistAliasEvidence is null
                && recording.CatalogMatch?.Confirms(local,recording)==true;
        return RecordingMatches(local,recording,candidate.ArtistAliasEvidence,candidate.CatalogAlbumId);
    }

    internal static bool RecordingMatches(Track local,LyricsCandidate candidate,NetEaseArtistAliasEvidence? alias=null,long? albumId=null)
    {
        local=TrackMetadata.FromAppleSession(local);
        return ScoreConfirmsRecording(local,MatchRules.Score(local,candidate))
            || NetEaseRecording.AdditionalCreditsMatch(local,candidate.Track)
            || alias?.Matches(local,candidate,albumId)==true;
    }

    internal static bool ScoreConfirmsRecording(Track local,ScoredCandidate score)
    {
        var source=score.Candidate.Track;
        return score.Eligible && score.Score+1e-9>=.80 && local.DurationMs is >0 && source.DurationMs is >0
            && (MatchRules.AlbumMatches(local.Album,source.Album) || Math.Abs(local.DurationMs.Value-source.DurationMs.Value)<=2000);
    }
    internal static LyricsCandidate CatalogCandidate(long id,Track track,long? albumId,NetEaseReleaseEvidence? evidence,
        NetEaseSameAudioEvidence? sameAudio=null)
    {
        var candidate=new LyricsCandidate(id,track,null,null,false){ProviderName="NetEase"};
        if(evidence?.TrackAlias is not null && sameAudio is not null || sameAudio?.Reference?.TrackAlias is not null)return candidate;
        var match=sameAudio is null?evidence?.Confirm(candidate,albumId):sameAudio.Confirm(candidate,albumId);
        return match is null?candidate:candidate with{CatalogMatch=match};
    }
    public async Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track input,CancellationToken token)
    {
        var lookup=await LookupRecordingsAsync(input,token);
        if (EnablePersonalLabelLookup && !lookup.Candidates.Any(c => c.Instrumental || AutomaticLyricsMatcher.Assess(c.Recording).Accepted)
            && await FindPersonalLabelAsync(TrackMetadata.FromAppleSession(input), token) is { } related)
            return [related, .. lookup.Candidates];
        if(lookup.CatalogUnavailable && lookup.Candidates.Count==0)throw new LyricsProviderException("发行目录暂不可用，稍后重试。");
        return lookup.Candidates;
    }

    internal Task<RecordingLookup> LookupRecordingsAsync(Track input,CancellationToken token,bool preferTranslation=true,bool seekPair=false)
    {
        var cache=Volatile.Read(ref sessionCache);
        return recordingFlights.RunAsync((input,preferTranslation,seekPair,cache),
            ct=>LookupRecordingsCoreAsync(input,ct,preferTranslation,seekPair,cache),token);
    }

    private async Task<RecordingLookup> LookupRecordingsCoreAsync(Track input,CancellationToken token,bool preferTranslation,bool seekPair,SessionCache cache)
    {
        var track=TrackMetadata.FromAppleSession(input);
        token.ThrowIfCancellationRequested();
        if(track.DurationMs is not >0 || string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist))
            return new([],LyricsCatalogStatus.None);
        bool hasAlbum=!string.IsNullOrWhiteSpace(track.Album);
        var albumKey=hasAlbum?AppleReleaseCatalog.AlbumKey(track.Artist,track.Album):default;
        string route="NetEase album-directory";
        // A catalog hit is evidence of a recording, not necessarily usable lyrics.
        // Keep the strongest negative result while exhausting the bounded routes.
        var payloads=new Dictionary<long,LyricPayload>();
        RecordingLookup? pending=null;
        bool Complete(RecordingLookup? hit)
        {
            if(hit is null)return false;
            if(hit.Candidates.Any(c=>c.Instrumental ||
                AutomaticLyricsMatcher.Select(track,[c.CompatibleRecording(track,c.Recording)]) is not null &&
                (!seekPair || TranslationAlignment.ContainsHan(c.Translated) || IsChineseOriginal(c.Original))))return true;
            pending=MergePending(hit);
            return false;
        }
        RecordingLookup MergePending(RecordingLookup hit)
        {
            if(pending is null)return hit;
            return new(pending.Candidates.Concat(hit.Candidates).DistinctBy(c=>c.Id).ToArray(),
                pending.CatalogStatus==LyricsCatalogStatus.MatchedWithoutLyrics?pending.CatalogStatus:hit.CatalogStatus,
                pending.CatalogUnavailable||hit.CatalogUnavailable,hit.VerifiedRelease??pending.VerifiedRelease);
        }
        long started=Environment.TickCount64;
        try
        {
            if(hasAlbum && await ReadAlbumDirectoryAsync(cache,albumKey,track,token) is {} directory)
            {
                var hit=await CheckCatalogAsync(directory,rememberHint:false);
                if(Complete(hit))return hit!;
                var aliases=VerifiedAliasSongs(track,directory);
                if(aliases.Count>0)
                {
                    var aliasHit=await ReadAliasLyricsAsync(aliases);
                    if(Complete(aliasHit))return aliasHit;
                }
            }
            route="NetEase keyword";
            started=Environment.TickCount64;
            var catalog=await SearchSongsAsync(track.Title+" "+track.Artist,token);
            var keywordHit=await CheckCatalogAsync(catalog,rememberHint:hasAlbum);
            if(Complete(keywordHit))return keywordHit!;
            if(ManualLyricsSearch.KanaQuery(track) is {} kana)
            {
                route="NetEase kana";
                started=Environment.TickCount64;
                var kanaCatalog=await SearchSongsAsync(kana.Text,token);
                var kanaHit=await CheckCatalogAsync(kanaCatalog,rememberHint:hasAlbum);
                if(Complete(kanaHit))return kanaHit!;
                catalog=catalog.Concat(kanaCatalog).ToArray();
            }
            route="NetEase artist-alias";
            started=Environment.TickCount64;
            var aliasMatches=await FindArtistAliasesAsync(cache,albumKey,track,catalog,token);
            if(aliasMatches.Count>0)
            {
                var aliasHit=await ReadAliasLyricsAsync(aliasMatches);
                if(Complete(aliasHit))return aliasHit;
            }
            if(log?.VerboseEnabled==true)
                LyricsLookupDiagnosis.Trace(log,"NetEase",route,started,track,[],null);
            route="NetEase localized-release";
            started=Environment.TickCount64;
            var release=await FindLocalizedSongAsync(track,catalog,token);
            if(await ReadVerifiedReleaseLyricsAsync(release) is {} localizedLyrics)
                return Complete(localizedLyrics)?localizedLyrics:pending!;
            var status=catalog.Count>0 || release.VerifiedRelease is not null?LyricsCatalogStatus.Unconfirmed:LyricsCatalogStatus.None;
            return MergePending(new([],status,release.Unavailable,release.VerifiedRelease));
        }
        catch(Exception error)
        {
            LyricsLookupDiagnosis.TraceFailure(log,"NetEase",route,started,error);
            if(error is JsonException)throw new LyricsProviderException("中文译文来源返回格式异常，未保存内容。");
            throw;
        }

        async Task<RecordingLookup?> CheckCatalogAsync(IReadOnlyList<CatalogSong> songs,bool rememberHint)
        {
            var matches=songs.Where(song=>RecordingMatches(track,song.Candidate)).ToArray();
            RecordingLookup? result=null;
            if(matches.Length>0)
            {
                if(rememberHint)await RememberAlbumHintAsync(cache,albumKey,track,matches,token);
                result=await ReadLyricsAsync(track,matches,token,preferTranslation,route,payloads);
            }
            if (log?.VerboseEnabled == true)
            {
                var returned=result?.Candidates.Select(c=>c.CompatibleRecording(track,c.Recording)).ToArray()??[];
                var chosen=AutomaticLyricsMatcher.Select(track,returned)?.Candidate??AutomaticLyricsMatcher.SelectStatic(track,returned);
                LyricsLookupDiagnosis.Trace(log,"NetEase",route,started,track,
                    songs.Select(song=>song.Candidate).ToArray(),chosen);
            }
            return result is null?null:await WithVerifiedReleaseAsync(result,songs);
        }

        async Task<RecordingLookup> ReadAliasLyricsAsync(IReadOnlyList<CatalogSong> matches)
        {
            route="NetEase artist-alias";
            var result=await ReadLyricsAsync(track,matches,token,preferTranslation,route,payloads);
            if(log?.VerboseEnabled==true)
            {
                var returned=result.Candidates.Select(c=>c.CompatibleRecording(track,c.Recording)).ToArray();
                var chosen=AutomaticLyricsMatcher.Select(track,returned)?.Candidate??AutomaticLyricsMatcher.SelectStatic(track,returned);
                LyricsLookupDiagnosis.Trace(log,"NetEase",route,started,track,returned,chosen);
            }
            return await WithVerifiedReleaseAsync(result,matches);
        }

        async Task<RecordingLookup> WithVerifiedReleaseAsync(RecordingLookup result,IReadOnlyList<CatalogSong> hints)
        {
            if(result.CatalogStatus!=LyricsCatalogStatus.MatchedWithoutLyrics)return result;
            var release=await FindLocalizedSongAsync(track,hints,token,requireMemberAlbumName:true);
            var localizedLyrics=await ReadVerifiedReleaseLyricsAsync(release);
            return localizedLyrics is {Candidates.Count:>0}?localizedLyrics:result with
            {
                VerifiedRelease=release.VerifiedRelease??result.VerifiedRelease,
                CatalogUnavailable=result.CatalogUnavailable || release.Unavailable || localizedLyrics?.CatalogUnavailable==true
            };
        }

        async Task<RecordingLookup?> ReadVerifiedReleaseLyricsAsync(ReleaseLookup release)
        {
            if(release.Song is not {} song)return null;
            long lookupStarted=Environment.TickCount64;
            try
            {
                var lyrics=await ReadLyricsAsync(track,[song],token,preferTranslation,"NetEase localized-release",payloads);
                return lyrics with{VerifiedRelease=release.VerifiedRelease};
            }
            catch(Exception error) when(error is LyricsProviderException or HttpRequestException or JsonException or IOException)
            {
                token.ThrowIfCancellationRequested();
                LyricsLookupDiagnosis.TraceFailure(log,"NetEase","NetEase localized-release",lookupStarted,error);
                return new([],LyricsCatalogStatus.None,true,release.VerifiedRelease);
            }
        }
    }

    async Task<IReadOnlyList<CatalogSong>?> ReadAlbumDirectoryAsync(SessionCache cache,(string Artist,string Album) key,Track track,CancellationToken token)
    {
        await albumGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            if(cache.AlbumDirectory.TryGetValue(key,out var directory) && directory.Expires>now)return directory.Songs;
            cache.AlbumDirectory.Remove(key);
            if(!cache.AlbumHints.TryGetValue(key,out var hint))return null;

            // Hold the gate through promotion so concurrent tracks share this request.
            var songs=hint.Expires>now?await FetchAlbumDirectoryAsync(cache,hint.AlbumId,track,token):null;
            token.ThrowIfCancellationRequested();
            cache.AlbumHints.Remove(key);
            if(songs is null)return null;
            CacheDirectory(cache,key,songs);
            return songs;
        }
        finally{albumGate.Release();}
    }

    static void CacheDirectory(SessionCache cache,(string Artist,string Album) key,IReadOnlyList<CatalogSong> songs)
    {
        if(cache.AlbumDirectory.Count>=AlbumDirectoryCapacity && !cache.AlbumDirectory.ContainsKey(key))
            cache.AlbumDirectory.Remove(cache.AlbumDirectory.MinBy(pair=>pair.Value.Expires).Key);
        cache.AlbumDirectory[key]=(songs,DateTimeOffset.UtcNow.AddHours(1));
    }

    async Task<IReadOnlyList<CatalogSong>?> FetchAlbumDirectoryAsync(SessionCache cache,long albumId,Track track,CancellationToken token)
    {
        try
        {
            IReadOnlyList<NetEaseArtistCredit> primaryCredits=[];
            using var detail=await GetAlbumDetailAsync(albumId,token,primary=>
            {
                if(Id(primary)==albumId && MatchRules.CatalogAlbumMatches(track.Album,Text(primary,"name")))
                    primaryCredits=AlbumCredits(primary,[]);
            });
            if(!detail.RootElement.TryGetProperty("album",out var node) || Id(node)!=albumId
                || !MatchRules.CatalogAlbumMatches(track.Album,Text(node,"name")))return null;
            var parent=AlbumSongsParent(detail.RootElement,node);
            int size=Integer(node,"size");
            var songs=ParseSongs(parent,int.MaxValue,node).Where(song=>song.AlbumId==albumId).ToArray();
            var credits=AlbumCredits(node,songs,primaryCredits);
            token.ThrowIfCancellationRequested();
            if(cache.AlbumArtistCredits.Count>=AlbumArtistCreditCapacity && !cache.AlbumArtistCredits.ContainsKey(albumId))
                cache.AlbumArtistCredits.Remove(cache.AlbumArtistCredits.MinBy(pair=>pair.Value.Expires).Key);
            cache.AlbumArtistCredits[albumId]=(credits,DateTimeOffset.UtcNow.AddHours(1));
            return songs.Length>=2 && (size>=2 || !node.TryGetProperty("size",out _))
                ?WithOfficialCredits(songs,credits).ToArray():null;
        }
        catch(LyricsProviderException ex) when(ex.StatusCode is not (429 or 405)){return null;}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return null;}
        catch(Exception ex) when(ex is JsonException or IOException){return null;}
    }

    async Task RememberAlbumHintAsync(SessionCache cache,(string Artist,string Album) key,Track track,IReadOnlyList<CatalogSong> matches,CancellationToken token)
    {
        var hint=RankSongs(track,matches).FirstOrDefault(song=>song.AlbumId is >0
            && MatchRules.AlbumMatches(song.Candidate.Track.Album,track.Album));
        if(hint?.AlbumId is not {} albumId)return;
        await albumGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            if(cache.AlbumDirectory.TryGetValue(key,out var directory) && directory.Expires>now
                || cache.AlbumHints.TryGetValue(key,out var existing) && existing.Expires>now)return;
            if(cache.AlbumHints.Count>=AlbumHintCapacity && !cache.AlbumHints.ContainsKey(key))
                cache.AlbumHints.Remove(cache.AlbumHints.MinBy(pair=>pair.Value.Expires).Key);
            // The first verified keyword hit only remembers the ID for a later lookup.
            cache.AlbumHints[key]=(albumId,now.AddHours(1));
        }
        finally{albumGate.Release();}
    }

    static IOrderedEnumerable<CatalogSong> RankSongs(Track track,IReadOnlyList<CatalogSong> songs)
        =>songs.OrderByDescending(song=>song.Candidate.CatalogMatch?.Confirms(track,song.Candidate)==true)
            .ThenByDescending(song=>MatchRules.AlbumMatches(song.Candidate.Track.Album,track.Album))
            .ThenBy(song=>MatchRules.Score(track,song.Candidate).UsesJapaneseReading)
            .ThenBy(song=>Math.Abs(song.Candidate.Track.DurationMs!.Value-track.DurationMs!.Value));

    async Task<RecordingLookup> ReadLyricsAsync(Track track,IReadOnlyList<CatalogSong> matches,CancellationToken token,bool preferTranslation=true,string route="NetEase catalog",
        Dictionary<long,LyricPayload>? payloads=null)
    {
        var found=new List<TranslationCandidate>();
        bool hasTimed=false;
        foreach(var song in RankSongs(track,matches).DistinctBy(song=>song.Candidate.Id).Take(preferTranslation?5:3))
        {
            if(await FetchLyricsAsync(song,token,payloads) is not {} lyrics)continue;
            found.Add(lyrics);
            var originalCandidate=lyrics.CompatibleRecording(track,lyrics.Recording);
            var selection=AutomaticLyricsMatcher.Select(track,[originalCandidate]);
            if(log?.VerboseEnabled==true)
            {
                var decision=AutomaticLyricsMatcher.Decide(track,originalCandidate);
                log.Debug("NetEase",FormattableString.Invariant($"route={route} songId={song.Candidate.Id} event=original-assessment accepted={decision.Accepted} timed={decision.Assessment?.Synced} matchScore={decision.MatchScore:0.000} quality={decision.Assessment?.Quality:0.000} reason={decision.Reason}"));
            }
            if(selection is not {Candidate.Instrumental:false})continue;
            hasTimed=true;
            if(!preferTranslation || TranslationAlignment.ContainsHan(lyrics.Translated) || IsChineseOriginal(lyrics.Original))break;
        }
        bool incomplete=false;
        if(!hasTimed && found.All(candidate=>!candidate.Instrumental) && matches is [{ReleaseEvidence:{ } reference}]
            && reference.TrackAlias is null)
        {
            long started=Environment.TickCount64;
            try
            {
                if(await FindIdenticalAudioLyricsAsync(track,reference,token) is { } equivalent)found.Add(equivalent);
            }
            catch(Exception ex) when(ex is LyricsProviderException or HttpRequestException or IOException or JsonException)
            {
                token.ThrowIfCancellationRequested();
                LyricsLookupDiagnosis.TraceFailure(log,"NetEase","identical audio",started,ex);
                incomplete=true;
            }
        }
        if(log?.VerboseEnabled==true)
        {
            var recordings=found.Select(c=>c.CompatibleRecording(track,c.Recording)).ToArray();
            var timed=AutomaticLyricsMatcher.Select(track,recordings);
            var selected=timed?.Candidate??AutomaticLyricsMatcher.SelectStatic(track,recordings);
            string mode=selected is null?"none":selected.Instrumental?"instrumental":timed is null?"static":"timed";
            log.Debug("NetEase",$"route={route} event=recording-selection matched={matches.Count} returned={found.Count} selectedId={selected?.Id} selectionMode={mode} incomplete={incomplete}");
        }
        return new(found,found.Count==0?LyricsCatalogStatus.MatchedWithoutLyrics:LyricsCatalogStatus.None,incomplete);
    }

    static bool IsChineseOriginal(string raw)
    {
        var doc=new LrcParser().Parse(raw);
        return TranslationAlignment.IsChinese(string.Join("\n",doc.Groups.Where(g=>TranslationAlignment.IsLyricText(g.Text)).Select(g=>g.Text)));
    }

    private sealed record LyricPayload(string Original,string Translated,bool NoLyric,bool Uncollected);
    readonly AsyncLookupFlight<(long Id,SessionCache Cache),LyricPayload> lyricFlights=new();
    async Task<LyricPayload> ReadLyricPayloadAsync(long id,CancellationToken token)
    {
        using var json=await GetAsync($"api/song/lyric?id={id}&lv=-1&kv=-1&tv=-1",token);
        var root=json.RootElement;
        return new(Nested(root,"lrc"),Nested(root,"tlyric"),root.TryGetProperty("nolyric",out var nl) && nl.ValueKind==JsonValueKind.True,
            root.TryGetProperty("uncollected",out var uc) && uc.ValueKind==JsonValueKind.True);
    }
    async Task<TranslationCandidate?> FetchLyricsAsync(CatalogSong song,CancellationToken token,Dictionary<long,LyricPayload>? payloads=null)
    {
        var item=song.Candidate;
        try
        {
            // Only share the provider payload. Attach each caller's own album, alias and recording evidence below.
            token.ThrowIfCancellationRequested();
            if(payloads==null || !payloads.TryGetValue(item.Id,out var raw))
            {
                raw=await lyricFlights.RunAsync((item.Id,Volatile.Read(ref sessionCache)),ct=>ReadLyricPayloadAsync(item.Id,ct),token);
                payloads?.Add(item.Id,raw);
            }
            string original=raw.Original;
            bool noLyric=raw.NoLyric;
            bool uncollected=raw.Uncollected;
            bool emptyOriginal=string.IsNullOrWhiteSpace(original);
            bool creditsOnly=!emptyOriginal && NetEaseRecording.IsCreditsOnlyPlaceholder(original);
            bool missingOriginal=emptyOriginal || creditsOnly;
            bool textInstrumental=!string.IsNullOrWhiteSpace(original) && NetEaseRecording.IsExplicitInstrumental(original);
            bool flagInstrumental=noLyric && !uncollected && (missingOriginal || textInstrumental);
            bool instrumental=textInstrumental || flagInstrumental;
            var translated=raw.Translated;
            string outcome=instrumental?(textInstrumental?"instrumental-text":"instrumental-flag"):
                missingOriginal?(uncollected?"uncollected":creditsOnly?"credits-only":"empty-original"):"original-returned";
            log?.Debug("NetEase",$"event=lyric-response songId={item.Id} albumId={song.AlbumId} disc={song.Disc} position={song.Number} outcome={outcome} noLyricFlag={noLyric} uncollectedFlag={uncollected} creditsOnly={creditsOnly} translationPresent={!string.IsNullOrWhiteSpace(translated)} localizedProof={song.ReleaseEvidence is not null} artistAliasProof={song.ArtistAliasEvidence is not null}");
            if (!instrumental && missingOriginal) return null;
            return new(item.Id,item.Track,instrumental?"":original,translated,$"https://music.163.com/#/song?id={item.Id}")
            {
                Instrumental=instrumental,
                Uncollected=uncollected,
                InstrumentalEvidence=textInstrumental?original:flagInstrumental?NetEaseRecording.NoLyricEvidence:null,
                CatalogAlbumId=song.AlbumId,
                ReleaseEvidence=song.ReleaseEvidence,
                ArtistAliasEvidence=song.ArtistAliasEvidence
            };
        }
        catch(LyricsProviderException ex) when(ex.StatusCode==404)
        {
            log?.Debug("NetEase",$"event=lyric-response songId={item.Id} outcome=not-found status=404");
            return null;
        }
        catch(Exception ex)
        {
            // Only fixed event labels, public IDs and exception types; never log URI or provider body.
            log?.Debug("NetEase",$"event=lyric-response songId={item.Id} outcome={(ex is OperationCanceledException?"cancelled":"failed")} error={ex.GetType().Name} status={(ex as LyricsProviderException)?.StatusCode}");
            throw;
        }
    }

    async Task<IReadOnlyList<CatalogSong>> SearchSongsAsync(string query,CancellationToken token)
    {
        using var json=await GetAsync("api/search/get?s="+Uri.EscapeDataString(query)+"&type=1&limit=30",token);
        return json.RootElement.TryGetProperty("result",out var result)?ParseSongs(result):[];
    }

    static IReadOnlyList<CatalogSong> ParseSongs(JsonElement result,int limit=30,JsonElement parentAlbum=default)
    {
        if(result.ValueKind!=JsonValueKind.Object || !result.TryGetProperty("songs",out var songs) || songs.ValueKind!=JsonValueKind.Array)return [];
        var candidates=new List<CatalogSong>();
        foreach(var song in songs.EnumerateArray().Take(limit))
        {
            if(Id(song) is not {} id)continue;
            string title=Text(song,"name");
            if(title.Length==0)continue;
            if(!song.TryGetProperty("artists",out var artists) || artists.ValueKind!=JsonValueKind.Array || artists.GetArrayLength()==0)
                song.TryGetProperty("ar",out artists);
            var credits=ReadCredits(artists,includeAliases:parentAlbum.ValueKind==JsonValueKind.Object);
            string artist=string.Join(" & ",credits.Select(credit=>credit.Name));
            if(!song.TryGetProperty("album",out var album) || album.ValueKind!=JsonValueKind.Object)
                song.TryGetProperty("al",out album);
            double? duration=ReadDuration(song,"duration")??ReadDuration(song,"dt");
            int trackNumber=Integer(song,"no");
            if(trackNumber<=0)trackNumber=Integer(song,"position");
            int disc=Integer(song,"disc");
            int cd=Integer(song,"cd");
            int discNumber=disc>0 && cd>0 && disc!=cd?0:Math.Max(disc,cd);
            var albumId=Id(album)??Id(parentAlbum);
            string albumName=Text(album,"name");
            if(albumName.Length==0)albumName=Text(parentAlbum,"name");
            var candidate=new LyricsCandidate(id,new(title,artist,albumName,duration),null,null,false){ProviderName="NetEase"};
            candidates.Add(new(candidate,albumId,discNumber,trackNumber)
                {Credits=credits});
        }
        return candidates;
    }
    static double? ReadDuration(JsonElement song,string key)
        =>song.TryGetProperty(key,out var duration) && duration.ValueKind==JsonValueKind.Number && duration.TryGetDouble(out var ms)?ms:null;
    static long? Id(JsonElement entry)=>entry.ValueKind==JsonValueKind.Object && entry.TryGetProperty("id",out var id)
        && id.ValueKind==JsonValueKind.Number && id.TryGetInt64(out var number) && number>0?number:null;
    static int Integer(JsonElement entry,string key)
    {
        if(!entry.TryGetProperty(key,out var value))return 0;
        if(value.ValueKind==JsonValueKind.Number && value.TryGetInt32(out int number))return number;
        return value.ValueKind==JsonValueKind.String && int.TryParse(value.GetString(),out number)?number:0;
    }
    static string Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object && e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
    static string Nested(JsonElement e,string name)=>e.TryGetProperty(name,out var child)?Text(child,"lyric"):"";
    void CheckCode(JsonElement e)
    {
        if(e.ValueKind!=JsonValueKind.Object || !e.TryGetProperty("code",out var code)||code.ValueKind!=JsonValueKind.Number||!code.TryGetInt32(out var n))throw new LyricsProviderException("中文译文来源返回格式异常，未保存内容。");
        if(n is 405 or 429)
        {
            next=DateTimeOffset.UtcNow.AddMinutes(1);
            Interlocked.Exchange(ref rateRetryTicks,next.UtcTicks);
            log?.Warn("NetEase",$"JSON rate limit code {n}, retry in 60 seconds.");
        }
        if(n!=200)throw new LyricsProviderException($"歌词与译文来源未返回成功结果（{n}），未保存内容。",n);
    }
    internal void ClearSessionCache()
    {
        // Swap the state so a UI clear can finish while a request owns a gate.
        Interlocked.Exchange(ref sessionCache,new());
        appleCatalog?.ClearCache();
    }
    public void Dispose(){client.Dispose();appleCatalog?.Dispose();} // A cancelled request can still release its gate.
}
