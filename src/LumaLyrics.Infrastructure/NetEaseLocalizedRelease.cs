using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record ApplePublishedRecording(long ReleaseId,long SongId);

public sealed partial record NetEaseReleaseEvidence(long AppleReleaseId,long AppleSongId,long SourceAlbumId,long SourceSongId,
    int TrackCount,Track Published,Track Japanese,Track Source)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseTranslatedTitleEvidence? TranslatedTitle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseReleaseCreditEvidence? CreditDisplay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplePublishedRecording? ApplePublished { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseLiveCastReleaseEvidence? LiveCast { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseBilingualAlbumEvidence? BilingualAlbum { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseFeaturedReleaseEvidence? FeaturedTrack { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseSoundtrackCastEvidence? SoundtrackCast { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetEaseTrackAliasEvidence? TrackAlias { get; init; }

    internal CatalogRecordingMatch? Confirm(LyricsCandidate candidate,long? albumId)
    {
        if(AppleReleaseId<=0 || AppleSongId<=0 || SourceAlbumId<=0 || SourceSongId<=0 || TrackCount<=0
            || SourceAlbumId!=albumId || candidate.Id!=SourceSongId || candidate.Track!=Source
            || !ValidNames(Published) || !ValidNames(Japanese) || !ValidNames(Source))return null;
        if(TrackAlias is {} trackAlias)
            return PersonalLabel is null && ApplePublished is null && TranslatedTitle is null && CreditDisplay is null
                && LiveCast is null && BilingualAlbum is null && FeaturedTrack is null && SoundtrackCast is null
                && trackAlias.Confirms(this)?new(candidate.ProviderName,candidate.Id,Source,Published,Japanese):null;
        if(ApplePublished is { } apple && (apple.ReleaseId<=0 || apple.ReleaseId==AppleReleaseId || apple.SongId<=0
            || Published.DurationMs!=Japanese.DurationMs))return null;
        if(PersonalLabel is {} label)
            return ApplePublished is null && TranslatedTitle is null && CreditDisplay is null && LiveCast is null
                && BilingualAlbum is null && FeaturedTrack is null && SoundtrackCast is null && label.Confirms(this)
                ?new(candidate.ProviderName,candidate.Id,Source,Published,Japanese):null;
        bool namesMatch=(TranslatedTitle,CreditDisplay,LiveCast,BilingualAlbum,FeaturedTrack,SoundtrackCast) switch
        {
            (null,null,null,null,null,null)=>SameReleasedTrack(Japanese,Source),
            ({ } translated,null,null,null,null,null)=>translated.Confirms(Japanese,Source,TrackCount,ApplePublished is null?Published:null),
            (null,{ } credits,null,null,null,null)=>credits.Confirms(Japanese,Source,TrackCount),
            (null,null,{ } cast,null,null,null)=>cast.Confirms(Japanese,Source,TrackCount),
            (null,null,null,{ } bilingual,null,null)=>bilingual.Confirms(Published,Japanese,Source,TrackCount),
            (null,null,null,null,{ } featured,null)=>featured.Confirms(Japanese,Source,TrackCount),
            (null,null,null,null,null,{ } soundtrack)=>soundtrack.Confirms(Japanese,Source,TrackCount),
            _=>false
        };
        if(!namesMatch
            || !MatchRules.SameRecordingVersion(Published,Japanese)
            || !CatalogRecordingMatch.PlausibleDuration(Published.DurationMs,Japanese.DurationMs)
            || !CatalogRecordingMatch.PlausibleDuration(Japanese.DurationMs,Source.DurationMs)
            || TrackCount==1 && !MatchRules.ArtistCreditsCover(Japanese.Artist,Source.Artist,0)
                && !MatchRules.ArtistCreditsCover(Published.Artist,Source.Artist,0))return null;
        return new(candidate.ProviderName,candidate.Id,Source,Published,Japanese);
    }

    static bool ValidNames(Track? track)=>track is not null
        && !string.IsNullOrWhiteSpace(track.Title) && !string.IsNullOrWhiteSpace(track.Artist) && !string.IsNullOrWhiteSpace(track.Album);

    internal static bool SameReleasedTrack(Track localized,Track source)
        =>MatchRules.CatalogAlbumMatches(localized.Album,source.Album) && MatchRules.SameRecordingVersion(localized,source)
            && (CatalogRecordingMatch.SameName(localized.Title,source.Title)
                || TitleCreditMatches(localized,source) || TitleCreditMatches(source,localized)
                || BilingualTitleMatches(localized,source));

    [GeneratedRegex(@"\A(?<left>[^()（）]+)(?:\((?<right>[^()（）]+)\)|（(?<right>[^()（）]+)）)\s*\z")]
    private static partial Regex BilingualTitle();

    static bool BilingualTitleMatches(Track localized,Track source)
    {
        if(!CatalogRecordingMatch.SameName(localized.Album,source.Album))return false;
        var match=BilingualTitle().Match(source.Title);
        return match.Success && CatalogRecordingMatch.SameName(localized.Title,match.Groups["left"].Value)
            && MatchRules.SplitBilingualTitle(source.Title) is not null;
    }

    [GeneratedRegex(@"^(?<title>.+?)\s*\(\s*(?:with|feat\.?|featuring|ft\.?)\s+(?<artist>[^()]+)\)\s*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex TitleCredit();

    static bool TitleCreditMatches(Track labelled,Track credited)
    {
        var match=TitleCredit().Match(labelled.Title);
        return match.Success && CatalogRecordingMatch.SameName(match.Groups["title"].Value,credited.Title)
            && MatchRules.ArtistCreditsCover(labelled.Artist+" & "+match.Groups["artist"].Value,credited.Artist,0);
    }
}

public sealed partial class NetEaseTranslationProvider
{
    const int AlbumSearchLimit=24;
    const int ReleaseCacheCapacity=64;
    readonly AppleReleaseCatalog? appleCatalog;
    readonly SemaphoreSlim releaseGate=new(1,1);

    sealed record CachedRelease(DateTimeOffset Expires,IReadOnlyList<CatalogSong> Songs);
    sealed record ParsedAlbumDetail(CatalogAlbum Album,IReadOnlyList<CatalogSong> Songs,bool HasDiscNumbers,DateTimeOffset Expires);
    sealed record CachedTrackAlias(CatalogSong? Song,DateTimeOffset Expires);
    sealed record CatalogAlbum(long Id,string Name,string Artist,int Count,DateOnly? Released);
    readonly record struct ReleaseLookup(CatalogSong? Song,bool Unavailable,AppleLocalizedRelease? VerifiedRelease=null);

    internal async Task<AppleLocalizedRelease?> TryFindVerifiedReleaseAsync(Track input,CancellationToken token,TimeSpan? maxBudget=null)
    {
        var track=TrackMetadata.FromAppleSession(input);
        if(appleCatalog is null || !MayNeedLocalizedRelease(track,[],out bool preferChinese))return null;
        return await appleCatalog.FindAsync(track,token,preferChinese,maxBudget);
    }

    async Task<ReleaseLookup> FindLocalizedSongAsync(Track track,IReadOnlyList<CatalogSong> hints,CancellationToken token,
        bool requireMemberAlbumName=false,TimeSpan? appleBudget=null)
    {
        if(appleCatalog is null || !MayNeedLocalizedRelease(track,hints,out bool preferChinese))return default;
        long started=Environment.TickCount64;
        var cache=Volatile.Read(ref sessionCache);
        var checkedReleases=cache.CheckedReleases;
        AppleLocalizedRelease? apple=null;
        try
        {
            await releaseGate.WaitAsync(token);
            try
            {
                try{apple=await appleCatalog.FindAsync(track,token,preferChinese,appleBudget);}
                catch(OperationCanceledException) when(!token.IsCancellationRequested){return new(null,true);}
                if(apple is null)return default;
                if(!apple.WholeAlbumVerified && requireMemberAlbumName)return new(null,false,apple);
                if(requireMemberAlbumName && UniformLocalAlbumName(apple.Localized) is null
                    && AppleReleaseCatalog.BilingualReleaseName(apple.Localized.Name) is null
                    && MatchRules.CatalogAlbumMatches(apple.Published.Name,apple.Localized.Name))return new(null,false,apple);

                using var neteaseBudget=CancellationTokenSource.CreateLinkedTokenSource(token);
                neteaseBudget.CancelAfter(TimeSpan.FromSeconds(20));
                if(apple.WholeAlbumVerified)
                {
                    if(!checkedReleases.TryGetValue(apple,out var cached) || cached.Expires<=DateTimeOffset.UtcNow)
                    {
                        var songs=await MatchReleaseAsync(apple,cache,neteaseBudget.Token);
                        neteaseBudget.Token.ThrowIfCancellationRequested();
                        if(!checkedReleases.ContainsKey(apple) && checkedReleases.Count>=ReleaseCacheCapacity)
                            checkedReleases.Remove(checkedReleases.MinBy(pair=>pair.Value.Expires).Key);
                        cached=new(DateTimeOffset.UtcNow+(songs.Count>0?TimeSpan.FromHours(1):TimeSpan.FromMinutes(5)),songs);
                        checkedReleases[apple]=cached;
                    }
                    var result=FromSongs(cached.Songs);
                    if(result.Song is not null || requireMemberAlbumName)return result;
                }
                return await FindTrackAliasSongAsync(apple,track,cache,neteaseBudget.Token);
            }
            finally{releaseGate.Release();}
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            log?.Warn("NetEase","Localized release lookup timed out.");
            return new(null,true,apple);
        }
        catch(Exception ex) when(ex is HttpRequestException or JsonException or LyricsProviderException)
        {
            token.ThrowIfCancellationRequested();
            return new(null,true,apple);
        }

        ReleaseLookup FromSongs(IReadOnlyList<CatalogSong> songs)
        {
            var chosen=FindSong(track,songs);
            if (log?.VerboseEnabled == true)
                LyricsLookupDiagnosis.Trace(log,"NetEase","NetEase localized-release",started,track,
                    songs.Select(song=>song.Candidate).ToArray(),chosen?.Candidate);
            return new(chosen,false,apple);
        }
    }

    static bool MayNeedLocalizedRelease(Track track,IReadOnlyList<CatalogSong> hints,out bool preferChinese)
    {
        preferChinese=false;
        string[] fields=[track.Title,track.Artist,track.Album];
        if(track.DurationMs is not >0 || !double.IsFinite(track.DurationMs.Value)
            || fields.Any(name=>string.IsNullOrWhiteSpace(name) || name.Length>250))return false;
        var plausible=hints.Select(song=>song.Candidate.Track)
            .Where(hint=>CatalogRecordingMatch.PlausibleDuration(track.DurationMs,hint.DurationMs)).ToArray();
        preferChinese=plausible.Any(hint=>(AppleReleaseCatalog.HasHan(hint.Album) || AppleReleaseCatalog.HasHan(hint.Artist))
            && !new[]{hint.Title,hint.Artist,hint.Album}.Any(AppleReleaseCatalog.HasJapaneseKana));
        return preferChinese || fields.Any(HasLocalizedCue) || NetEaseReleaseCreditEvidence.WithoutFeaturing(track.Album)!=track.Album
            || plausible.Any(hint=>HasNativeText(hint.Title) || HasNativeText(hint.Artist) || HasNativeText(hint.Album))
            || fields.Count(value=>JapaneseKana.SearchKatakana(value) is not null)>=2 || HasSharedWithCredit(track)
            || NetEaseLiveCastReleaseEvidence.IsFullLiveRelease(track.Album) || AppleReleaseCatalog.HasExtendedPlaySuffix(track.Album)
            || NetEaseReleaseCreditEvidence.WithoutFeaturing(track.Title)!=track.Title;
    }

    static bool HasSharedWithCredit(Track track)
    {
        NetEaseReleaseCreditEvidence.WithoutWithCredit(AppleReleaseCatalog.AlbumSearchName(track.Album),out string albumGuest);
        if(albumGuest.Length==0)return false;
        NetEaseReleaseCreditEvidence.WithoutWithCredit(track.Title,out string titleGuest);
        return CatalogRecordingMatch.SameName(albumGuest,titleGuest);
    }

    static bool HasNativeText(string value)=>AppleReleaseCatalog.HasHan(value) || AppleReleaseCatalog.HasJapaneseKana(value);

    static bool HasLocalizedCue(string value)
        =>HasNativeText(value) || JapaneseKana.HasMarkedVowel(value)
            || value.Split([' ','-','\t','/','(',')'],StringSplitOptions.RemoveEmptyEntries)
                .Any(word=>word.Length>=5 && JapaneseKana.SearchKatakana(word) is not null);

    static CatalogSong? FindSong(Track track,IReadOnlyList<CatalogSong> songs)
    {
        var matches=songs.Where(song=>song.Candidate.CatalogMatch?.Confirms(track,song.Candidate)==true).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    async Task<IReadOnlyList<CatalogSong>> MatchReleaseAsync(AppleLocalizedRelease apple,SessionCache cache,CancellationToken token)
    {
        var localized=apple.Localized;
        string queryAlbum=AppleReleaseCatalog.AlbumSearchName(localized.Name);
        var choices=await SearchReleaseNameAsync(apple,queryAlbum,token);
        string baseAlbum=NetEaseReleaseCreditEvidence.WithoutFeaturing(queryAlbum);
        if((choices is null or {Length:0}) && baseAlbum!=queryAlbum)
            choices=await SearchReleasesAsync(apple,baseAlbum,token,allowOverLimit:false);
        var verified=await ConfirmReleaseChoicesAsync(apple,choices,cache,token);
        if(verified is {Count:0} && AppleReleaseCatalog.BilingualReleaseName(localized.Name) is {} names)
        {
            choices=await SearchReleaseNameAsync(apple,AppleReleaseCatalog.AlbumSearchName(names.Native),token);
            verified=await ConfirmReleaseChoicesAsync(apple,choices,cache,token);
        }
        if(verified is {Count:0} && localized.Count>=5 && !MatchRules.CatalogAlbumMatches(apple.Published.Name,localized.Name))
        {
            choices=await SearchReleaseNameAsync(apple,AppleReleaseCatalog.AlbumSearchName(apple.Published.Name),token);
            verified=await ConfirmReleaseChoicesAsync(apple,choices,cache,token);
        }
        if(verified is null or {Count:>0} || UniformLocalAlbumName(localized) is not {} memberAlbum)return verified??[];

        // The album header can be romanized even when every member gives the same local name.
        apple=apple with {Localized=localized with {Name=memberAlbum}};
        string memberQuery=AppleReleaseCatalog.AlbumSearchName(memberAlbum);
        memberQuery=NetEaseReleaseCreditEvidence.WithoutWithCredit(memberQuery,out _);
        choices=await SearchReleaseNameAsync(apple,memberQuery,token);
        return await ConfirmReleaseChoicesAsync(apple,choices,cache,token)??[];
    }

    // Null represents an ambiguous result. It cannot be rescued by trying another spelling.
    async Task<IReadOnlyList<CatalogSong>?> ConfirmReleaseChoicesAsync(AppleLocalizedRelease apple,CatalogAlbum[]? choices,
        SessionCache cache,CancellationToken token)
    {
        if(choices is null or {Length:0})return [];
        if(choices.Length>3)return null;
        IReadOnlyList<CatalogSong> verified=[];
        foreach(var choice in choices)
        {
            // Some legacy values are release positions rather than track numbers within the disc.
            bool needsDiscNumbers=SameLiveCastRelease(apple.Localized,choice) || SameBilingualRelease(apple.Localized,choice)
                || SamePublishedAlbumRelease(apple,choice)
                || SameOrdinaryRelease(apple,choice) && AppleReleaseCatalog.HasExtendedPlaySuffix(apple.Localized.Name)
                    && !AppleReleaseCatalog.HasExtendedPlaySuffix(choice.Name);
            var detail=await ReadParsedAlbumAsync(cache,choice.Id,needsDiscNumbers,token);
            if(detail is null || !SameRelease(apple,detail.Album))continue;
            var album=detail.Album;
            var songs=detail.Songs;
            var matches=ConfirmAlbum(apple,album,songs);
            if(matches.Count==0 && SameOrdinaryRelease(apple,album))matches=ConfirmFeaturedAlbum(apple,album,songs);
            if(matches.Count==0)continue;
            if(verified.Count>0)return null;
            verified=matches;
        }
        return verified;
    }

    // Both caches are scoped to the session captured before entering releaseGate.
    async Task<ParsedAlbumDetail?> ReadParsedAlbumAsync(SessionCache cache,long id,bool needsDiscNumbers,CancellationToken token)
    {
        var details=cache.CheckedAlbumDetails;
        if(details.TryGetValue(id,out var saved) && saved.Expires>DateTimeOffset.UtcNow
            && (!needsDiscNumbers || saved.HasDiscNumbers))return saved;

        bool fromV1=needsDiscNumbers;
        using var document=needsDiscNumbers
            ?await GetAsync($"api/v1/album/{id}",token)
            :await GetAlbumDetailAsync(id,token,requireTrackPositions:true,onV1:()=>fromV1=true);
        var root=document.RootElement;
        if(!root.TryGetProperty("album",out var node) || ReadAlbum(node) is not {} album || album.Id!=id)return null;
        var parent=AlbumSongsParent(root,node);
        if(!parent.TryGetProperty("songs",out var rows) || rows.ValueKind!=JsonValueKind.Array
            || rows.GetArrayLength()!=album.Count)return null;
        var songs=ParseSongs(parent,album.Count,node);
        if(songs.Count!=album.Count || songs.Any(s=>s.AlbumId!=id)
            || songs.Select(s=>s.Candidate.Id).Distinct().Count()!=album.Count)return null;
        token.ThrowIfCancellationRequested();
        if(details.Count>=64 && !details.ContainsKey(id))details.Remove(details.MinBy(p=>p.Value.Expires).Key);
        return details[id]=new(album,songs,fromV1,DateTimeOffset.UtcNow.AddHours(1));
    }

    async Task<ReleaseLookup> FindTrackAliasSongAsync(AppleLocalizedRelease apple,Track track,SessionCache cache,CancellationToken token)
    {
        if(apple.VerifiedTrackAlias(track) is not {} pair)return new(null,false,apple);
        var (display,alias)=pair;
        var aliases=cache.CheckedTrackAliases;
        var key=(display.AlbumId,alias.Id);
        var now=DateTimeOffset.UtcNow;
        if(aliases.TryGetValue(key,out var cached) && cached.Expires>now &&
            (cached.Song is null || cached.Song.ReleaseEvidence is {} proof && proof.Published==display.Track
                && proof.Japanese==alias.Track && cached.Song.Candidate.CatalogMatch?.Confirms(track,cached.Song.Candidate)==true))
            return new(cached.Song,false,apple);

        var matches=new List<CatalogSong>();
        foreach(var detail in cache.CheckedAlbumDetails.Values)
            if(detail.Expires>now)Check(detail);
        if(matches.Count==0)
        {
            var ids=await Search(alias.Track.Title,alias.Track.Artist);
            if(ids.Length==0 && AppleReleaseCatalog.HasHan(alias.Track.Title))
            {
                string simplified=ChineseScript.Convert(alias.Track.Title,"simplified");
                if(simplified!=alias.Track.Title)ids=await Search(simplified,ChineseScript.Convert(alias.Track.Artist,"simplified"));
            }
            if(ids.Length<=4)
            {
                foreach(long id in ids)
                {
                    var detail=await ReadParsedAlbumAsync(cache,id,false,token);
                    if(detail is null)return new(null,true,apple);
                    Check(detail);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        var selected=matches.Count==1?matches[0]:null;
        if(aliases.Count>=128 && !aliases.ContainsKey(key))aliases.Remove(aliases.MinBy(p=>p.Value.Expires).Key);
        aliases[key]=new(selected,DateTimeOffset.UtcNow+(selected is null?TimeSpan.FromMinutes(5):TimeSpan.FromHours(1)));
        return new(selected,false,apple);

        async Task<long[]> Search(string title,string artist)
        {
            var hits=await SearchSongsAsync(title+" "+artist,token);
            return hits.Where(s=>s.AlbumId is >0 && NetEaseTrackAliasEvidence.Allows(alias.Track,s.Candidate.Track))
                .DistinctBy(s=>s.Candidate.Id).Select(s=>s.AlbumId!.Value).Distinct().Take(5).ToArray();
        }

        void Check(ParsedAlbumDetail detail)
        {
            var album=detail.Album;
            // A native-only member label cannot replace the bilingual header's whole-release proof.
            if(AppleReleaseCatalog.BilingualReleaseName(apple.Localized.Name) is not null
                && !MatchRules.CatalogAlbumMatches(apple.Localized.Name,album.Name))return;
            if(!MatchRules.CatalogAlbumMatches(alias.Track.Album,album.Name)
                || !(MatchRules.ArtistCreditsCover(alias.Track.Artist,album.Artist,0)
                    || MatchRules.ArtistCreditsCover(display.Track.Artist,album.Artist,0)))return;
            var sameTitle=detail.Songs.Where(s=>CatalogRecordingMatch.SameName(alias.Track.Title,s.Candidate.Track.Title))
                .Take(2).ToArray();
            if(sameTitle.Length!=1)return;
            var song=sameTitle[0];
            var source=song.Candidate;
            if(!NetEaseTrackAliasEvidence.Allows(alias.Track,source.Track,apple.Localized.Released,album.Released)
                || album.Count==apple.Localized.Count && song.Disc>0 && song.Number>0
                    && (song.Disc!=alias.Disc || song.Number!=alias.Number))return;
            var evidence=new NetEaseReleaseEvidence(alias.AlbumId,alias.Id,album.Id,source.Id,album.Count,
                display.Track,alias.Track,source.Track)
            {
                TrackAlias=new(display.AlbumId,display.Id,alias.AlbumId,alias.Id,alias.Disc,alias.Number,
                    apple.Localized.Count,album.Count,apple.Localized.Released,album.Released)
            };
            if(evidence.Confirm(source,song.AlbumId) is {} match && match.Confirms(track,source))
                matches.Add(song with { Candidate=source with { CatalogMatch=match },ReleaseEvidence=evidence });
        }
    }

    static string? UniformLocalAlbumName(AppleCatalogAlbum album)
    {
        if(album.Songs.Count<2 || HasNativeText(album.Name))return null;
        string name=album.Songs[0].Track.Album;
        return HasNativeText(name) && album.Songs.All(song=>CatalogRecordingMatch.SameName(song.Track.Album,name))?name:null;
    }

    async Task<CatalogAlbum[]?> SearchReleaseNameAsync(AppleLocalizedRelease apple,string name,CancellationToken token)
    {
        var choices=await SearchReleasesAsync(apple,name,token,allowOverLimit:false);
        if(choices is {Length:>0})return choices;
        choices=await SearchReleasesAsync(apple,name+" "+apple.Localized.Artist,token,allowOverLimit:true);
        return (choices is null or {Length:0}) && !CatalogRecordingMatch.SameName(apple.Localized.Artist,apple.Published.Artist)
            ?await SearchReleasesAsync(apple,name+" "+apple.Published.Artist,token,allowOverLimit:true):choices;
    }

    async Task<CatalogAlbum[]?> SearchReleasesAsync(AppleLocalizedRelease apple,string term,CancellationToken token,bool allowOverLimit)
    {
        string query=Uri.EscapeDataString(term);
        using var search=await GetAsync($"api/search/get?s={query}&type=10&limit={AlbumSearchLimit}",token);
        if(!search.RootElement.TryGetProperty("result",out var result) || result.ValueKind!=JsonValueKind.Object)return [];
        if(!allowOverLimit && Integer(result,"albumCount")>AlbumSearchLimit)return null;
        if(!result.TryGetProperty("albums",out var albums) || albums.ValueKind!=JsonValueKind.Array)return [];
        return albums.EnumerateArray().Select(ReadAlbum).OfType<CatalogAlbum>()
            .Where(album=>SameRelease(apple,album)).DistinctBy(album=>album.Id).Take(4).ToArray();
    }

    static bool SameRelease(AppleLocalizedRelease apple,CatalogAlbum other)
        =>other.Count==apple.Localized.Count && (SameOrdinaryRelease(apple,other) || SameReleaseWithCredits(apple,other)
            || SameLiveCastRelease(apple.Localized,other) || SameBilingualRelease(apple.Localized,other)
            || SameSoundtrackCastRelease(apple.Localized,other) || SameDigitalRelease(apple.Localized,other)
            || SamePublishedAlbumRelease(apple,other));

    static bool SamePublishedAlbumRelease(AppleLocalizedRelease apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseBilingualAlbumEvidence.HasCompatiblePublishedAlbum(apple.Published.Name,apple.Localized.Name,
            other.Name,apple.Localized.Artist,other.Artist,apple.Localized.Released,other.Released);

    static bool SameDigitalRelease(AppleCatalogAlbum apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseReleaseCreditEvidence.HasCompatibleDigitalAlbum(apple.Name,other.Name,apple.Artist,other.Artist,
            apple.Released,other.Released);

    static bool SameSoundtrackCastRelease(AppleCatalogAlbum apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseSoundtrackCastEvidence.HasCompatibleAlbum(apple.Name,other.Name,apple.Artist,other.Artist,
            apple.Released,other.Released);

    static bool SameBilingualRelease(AppleCatalogAlbum apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseBilingualAlbumEvidence.HasCompatibleAlbum(apple.Name,other.Name,apple.Artist,other.Artist,
            apple.Released,other.Released);

    static bool SameLiveCastRelease(AppleCatalogAlbum apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseLiveCastReleaseEvidence.HasCompatibleAlbum(apple.Name,other.Name,
            other.Artist,apple.Released,other.Released);

    static bool SameOrdinaryRelease(AppleLocalizedRelease apple,CatalogAlbum other)
        =>MatchRules.CatalogAlbumMatches(apple.Localized.Name,other.Name)
            && (MatchRules.ArtistCreditsCover(apple.Localized.Artist,other.Artist,0)
                || MatchRules.ArtistCreditsCover(apple.Published.Artist,other.Artist,0))
            && (ReleaseDatesClose(apple.Localized,other) || other.Count>=3);

    static bool SameReleaseWithCredits(AppleLocalizedRelease apple,CatalogAlbum other)
        =>other.Count>=5 && NetEaseReleaseCreditEvidence.HasCompatibleAlbum(apple.Localized.Name,other.Name,
            apple.Localized.Artist,other.Artist,apple.Localized.Released,other.Released);

    static bool ReleaseDatesClose(AppleCatalogAlbum apple,CatalogAlbum other)
        =>apple.Released is not {} date || other.Released is not {} issued || Math.Abs(date.DayNumber-issued.DayNumber)<=7;

    static IReadOnlyList<CatalogSong> ConfirmAlbum(AppleLocalizedRelease apple,CatalogAlbum album,IReadOnlyList<CatalogSong> songs)
    {
        if(songs.Count!=album.Count || songs.Count!=apple.Localized.Count
            || songs.Select(s=>s.Candidate.Id).Distinct().Count()!=songs.Count)return [];
        var ordered=songs.OrderBy(s=>s.Disc).ThenBy(s=>s.Number).ToArray();
        var appleSongs=apple.Localized.Songs;
        bool exactPositions=ordered.Zip(appleSongs)
            .All(pair=>pair.First.Disc==pair.Second.Disc && pair.First.Number==pair.Second.Number);
        if(!exactPositions && !HasFlattenedPositions(ordered,appleSongs))return [];
        if(apple.VerifiedCompanionEp && (apple.Localized.Released is null || album.Released is null || !ReleaseDatesClose(apple.Localized,album)
            || ConfirmNumberedTimings(apple.Localized,album,ordered,NetEaseReleaseEvidence.SameReleasedTrack) is null))return [];
        bool differentAlbumCredits=!SameOrdinaryRelease(apple,album);
        if(differentAlbumCredits && !exactPositions)return [];
        if(differentAlbumCredits && SameLiveCastRelease(apple.Localized,album))return ConfirmLiveCastAlbum(apple,album,ordered);
        if(differentAlbumCredits && SameSoundtrackCastRelease(apple.Localized,album))return ConfirmSoundtrackCastAlbum(apple,album,ordered);
        bool publishedAlbum=differentAlbumCredits && SamePublishedAlbumRelease(apple,album);
        bool bilingualAlbum=differentAlbumCredits && (publishedAlbum || SameBilingualRelease(apple.Localized,album));
        bool digitalAlbum=differentAlbumCredits && SameDigitalRelease(apple.Localized,album);
        bool closeDates=ReleaseDatesClose(apple.Localized,album);
        int durationTolerance=exactPositions && closeDates?2000:1000;
        var durationDifferences=new double[ordered.Length];
        var translatedTitles=new bool[ordered.Length];

        for(int i=0;i<ordered.Length;i++)
        {
            var source=ordered[i];
            var localized=appleSongs[i];
            var recording=source.Candidate.Track;
            if(source.AlbumId!=album.Id || string.IsNullOrWhiteSpace(recording.Artist)
                || recording.DurationMs is not >0 || !double.IsFinite(recording.DurationMs.Value))return [];
            if(bilingualAlbum || digitalAlbum)
            {
                if(!NetEaseBilingualAlbumEvidence.SameTrack(localized.Track,recording))return [];
            }
            else if(differentAlbumCredits)
            {
                if(!NetEaseReleaseCreditEvidence.HasCompatibleTitle(localized.Track,recording))return [];
            }
            else if(!NetEaseReleaseEvidence.SameReleasedTrack(localized.Track,recording))
            {
                var publishedAlias=apple.Published.Id==apple.Localized.Id?apple.Published.Songs[i].Track:null;
                if(!exactPositions || !NetEaseTranslatedTitleEvidence.CanCompare(localized.Track,recording,publishedAlias))return [];
                translatedTitles[i]=true;
            }
            durationDifferences[i]=Math.Abs(localized.Track.DurationMs!.Value-recording.DurationMs.Value);
        }

        NetEaseAlbumTrackTiming[]? fullTimings=null;
        bool[]? confirmedSections=null;
        if(differentAlbumCredits || translatedTitles.Contains(true))
        {
            if(!differentAlbumCredits && (!MatchRules.CatalogAlbumMatches(apple.Localized.Name,album.Name)
                || !(CatalogRecordingMatch.SameName(apple.Localized.Artist,album.Artist)
                    || CatalogRecordingMatch.SameName(apple.Published.Artist,album.Artist))))return [];
            fullTimings=appleSongs.Zip(ordered,(a,b)=>new NetEaseAlbumTrackTiming(
                a.Disc,a.Number,a.Track.DurationMs!.Value,b.Candidate.Track.DurationMs!.Value)).ToArray();
            if(!NetEaseAlbumTrackTiming.HasMatchingTimings(fullTimings,differentAlbumCredits?0:1))return [];
        }
        else if(durationDifferences.Any(difference=>difference>durationTolerance))
        {
            if(!exactPositions || !closeDates || apple.Localized.Released is null || album.Released is null
                || !CatalogRecordingMatch.SameName(apple.Localized.Name,album.Name))return [];
            confirmedSections=ConfirmDurationSections(durationDifferences);
        }

        var verified=new List<CatalogSong>();
        for(int i=0;i<ordered.Length;i++)
        {
            if(confirmedSections is not null && !confirmedSections[i])continue;
            var source=ordered[i];
            var localized=appleSongs[i];
            var published=apple.Published.Songs[i];
            if(!apple.HasDistinctRecording(published.Track))continue;
            var proof=new NetEaseReleaseEvidence(apple.Localized.Id,localized.Id,album.Id,source.Candidate.Id,
                album.Count,published.Track,localized.Track,source.Candidate.Track)
            {
                TranslatedTitle=translatedTitles[i]?new(i,fullTimings!):null,
                CreditDisplay=differentAlbumCredits && !bilingualAlbum?new(apple.Localized.Artist,album.Artist,
                    apple.Localized.Released,album.Released,i,fullTimings!){DigitalRelease=digitalAlbum}:null,
                BilingualAlbum=bilingualAlbum?new(apple.Localized.Name,apple.Localized.Artist,album.Artist,
                    apple.Localized.Released,album.Released,i,fullTimings!){PublishedAlbum=publishedAlbum?apple.Published.Name:null}:null,
                ApplePublished=apple.Published.Id==apple.Localized.Id?null:new(apple.Published.Id,published.Id)
            };
            // Edition comparison allows rounding and fades on neighbouring tracks.
            // A track can only be used when its own stricter duration and credit checks pass.
            if(proof.Confirm(source.Candidate,source.AlbumId) is {} match)
                verified.Add(source with{Candidate=source.Candidate with{CatalogMatch=match},ReleaseEvidence=proof});
        }
        return verified;
    }

    static IReadOnlyList<CatalogSong> ConfirmFeaturedAlbum(AppleLocalizedRelease apple,CatalogAlbum album,IReadOnlyList<CatalogSong> songs)
    {
        var localized=apple.Localized;
        if(songs.Count!=localized.Count || songs.Count<5 || songs.Select(song=>song.Candidate.Id).Distinct().Count()!=songs.Count
            || !CatalogRecordingMatch.SameName(localized.Artist,album.Artist)
            || localized.Released is not {} released || album.Released is not {} issued || Math.Abs(released.DayNumber-issued.DayNumber)>7)
            return [];

        var ordered=songs.OrderBy(song=>song.Disc).ThenBy(song=>song.Number).ToArray();
        if(ConfirmNumberedTimings(localized,album,ordered,NetEaseFeaturedReleaseEvidence.SameBaseTitle) is not {} timings)return [];

        var verified=new List<CatalogSong>();
        for(int i=0;i<ordered.Length;i++)
        {
            var source=ordered[i];
            var current=localized.Songs[i];
            var published=apple.Published.Songs[i];
            if(!apple.HasDistinctRecording(published.Track))continue;
            var proof=new NetEaseReleaseEvidence(localized.Id,current.Id,album.Id,source.Candidate.Id,
                album.Count,published.Track,current.Track,source.Candidate.Track)
            {
                FeaturedTrack=new(album.Artist,released,issued,i,timings),
                ApplePublished=apple.Published.Id==localized.Id?null:new(apple.Published.Id,published.Id)
            };
            if(proof.Confirm(source.Candidate,source.AlbumId) is {} match)
                verified.Add(source with{Candidate=source.Candidate with{CatalogMatch=match},ReleaseEvidence=proof});
        }
        return verified;
    }

    static NetEaseAlbumTrackTiming[]? ConfirmNumberedTimings(AppleCatalogAlbum apple,CatalogAlbum album,CatalogSong[] ordered,
        Func<Track,Track,bool> sameTitle)
    {
        var timings=new NetEaseAlbumTrackTiming[ordered.Length];
        for(int i=0;i<ordered.Length;i++)
        {
            var current=apple.Songs[i];
            var source=ordered[i];
            var recording=source.Candidate.Track;
            if(source.AlbumId!=album.Id || source.Disc!=current.Disc || source.Number!=current.Number
                || recording.DurationMs is not >0 || !MatchRules.CatalogAlbumMatches(current.Track.Album,recording.Album)
                || !sameTitle(current.Track,recording))return null;
            timings[i]=new(current.Disc,current.Number,current.Track.DurationMs!.Value,recording.DurationMs.Value);
        }
        return NetEaseAlbumTrackTiming.HasMatchingTimings(timings,allowedOutliers:0)?timings:null;
    }

    static IReadOnlyList<CatalogSong> ConfirmSoundtrackCastAlbum(AppleLocalizedRelease apple,CatalogAlbum album,CatalogSong[] ordered)
    {
        var localized=apple.Localized;
        if(ConfirmNumberedTimings(localized,album,ordered,NetEaseSoundtrackCastEvidence.SameTrack) is not {} timings)return [];
        var anchors=localized.Songs.Zip(ordered).Select((pair,index)=>new NetEaseNamedCastRecording(index,pair.First.Track,pair.Second.Candidate.Track))
            .Where(row=>NetEaseSoundtrackCastEvidence.IsNamedCastTrack(row.Apple,row.Source)
                && NetEaseAlbumTrackTiming.ConfirmsPosition(timings,album.Count,row.Index,row.Apple,row.Source,allowedOutliers:0)).ToArray();
        if(anchors.FirstOrDefault() is not {} first || anchors.Skip(1).FirstOrDefault(row=>
            NetEaseSoundtrackCastEvidence.DistinctCastCredits(first.Apple,row.Apple)) is not {} second)return [];

        var verified=new List<CatalogSong>();
        for(int i=0;i<ordered.Length;i++)
        {
            var source=ordered[i];
            var current=localized.Songs[i];
            var published=apple.Published.Songs[i];
            if(!apple.HasDistinctRecording(published.Track))continue;
            var proof=new NetEaseReleaseEvidence(localized.Id,current.Id,album.Id,source.Candidate.Id,
                album.Count,published.Track,current.Track,source.Candidate.Track)
            {
                SoundtrackCast=new(localized.Artist,album.Artist,localized.Released,album.Released,i,timings,first,second),
                ApplePublished=apple.Published.Id==localized.Id?null:new(apple.Published.Id,published.Id)
            };
            if(proof.Confirm(source.Candidate,source.AlbumId) is {} match)
                verified.Add(source with{Candidate=source.Candidate with{CatalogMatch=match},ReleaseEvidence=proof});
        }
        return verified;
    }

    static IReadOnlyList<CatalogSong> ConfirmLiveCastAlbum(AppleLocalizedRelease apple,CatalogAlbum album,CatalogSong[] ordered)
    {
        var appleSongs=apple.Localized.Songs;
        var timings=new NetEaseAlbumTrackTiming[ordered.Length];
        var verifiedTitles=new bool[ordered.Length];
        NetEaseNamedCastRecording? namedCast=null;
        int unconfirmedTitles=0;
        for(int i=0;i<ordered.Length;i++)
        {
            var source=ordered[i];
            var current=appleSongs[i];
            var recording=source.Candidate.Track;
            if(source.AlbumId!=album.Id || string.IsNullOrWhiteSpace(recording.Artist) || recording.DurationMs is not >0
                || !MatchRules.SameRecordingVersion(current.Track,recording))return [];
            timings[i]=new(current.Disc,current.Number,current.Track.DurationMs!.Value,recording.DurationMs.Value);
            verifiedTitles[i]=NetEaseLiveCastReleaseEvidence.SameTitle(current.Track,recording);
            if(!verifiedTitles[i])
            {
                if(++unconfirmedTitles>1)return [];
                continue;
            }
            if(namedCast is null && NetEaseLiveCastReleaseEvidence.HasNamedCastCredit(current.Track,recording,album.Artist))
                namedCast=new(i,current.Track,recording);
        }
        if(namedCast is null || verifiedTitles.Length-unconfirmedTitles<5 || !NetEaseAlbumTrackTiming.HasMatchingTimings(timings,0))return [];

        var verified=new List<CatalogSong>();
        for(int i=0;i<ordered.Length;i++)
        {
            if(!verifiedTitles[i])continue;
            var source=ordered[i];
            var current=appleSongs[i];
            var published=apple.Published.Songs[i];
            if(!apple.HasDistinctRecording(published.Track))continue;
            var similarTitles=NetEaseAlbumTrackTiming.SimilarDurationPositions(timings,i)
                .Select(index=>new NetEaseLiveCastTrackTitles(index,appleSongs[index].Track.Title,ordered[index].Candidate.Track.Title)).ToArray();
            var proof=new NetEaseReleaseEvidence(apple.Localized.Id,current.Id,album.Id,source.Candidate.Id,
                album.Count,published.Track,current.Track,source.Candidate.Track)
            {
                LiveCast=new(album.Artist,apple.Localized.Released,album.Released,i,timings,namedCast)
                {
                    SimilarTitles=similarTitles.Length==0?null:similarTitles
                },
                ApplePublished=apple.Published.Id==apple.Localized.Id?null:new(apple.Published.Id,published.Id)
            };
            if(proof.Confirm(source.Candidate,source.AlbumId) is {} match)
                verified.Add(source with{Candidate=source.Candidate with{CatalogMatch=match},ReleaseEvidence=proof});
        }
        return verified;
    }

    // Some regional editions change a section of a release but keep its full track list.
    // Require a run of independently matching durations around every track used by this fallback.
    static bool[] ConfirmDurationSections(double[] differences)
    {
        var confirmed=new bool[differences.Length];
        for(int end=0,start=0;end<=differences.Length;end++)
        {
            if(end<differences.Length && differences[end]<=1000)continue;
            if(end-start>=3)Array.Fill(confirmed,true,start,end-start);
            start=end+1;
        }
        return confirmed;
    }

    static bool HasFlattenedPositions(IReadOnlyList<CatalogSong> source,IReadOnlyList<AppleCatalogSong> apple)
    {
        if(apple[^1].Disc<=1)return false;
        int disc=1, number=1;
        for(int i=0;i<source.Count;i++)
        {
            var row=apple[i];
            if (row.Disc==disc+1 && i>0)
            {
                disc++;
                number=1;
            }
            if(row.Disc!=disc || row.Number!=number || source[i].Disc!=1 || source[i].Number!=i+1)return false;
            number++;
        }
        return true;
    }

    static JsonElement AlbumSongsParent(JsonElement root,JsonElement album)
        =>HasSongs(album)?album:root;

    static bool HasSongs(JsonElement node)
        =>node.TryGetProperty("songs",out var songs) && songs.ValueKind==JsonValueKind.Array && songs.GetArrayLength()>0;

    static bool HasAnyTrackPosition(JsonElement parent)
        =>parent.GetProperty("songs").EnumerateArray().Any(song=>song.ValueKind==JsonValueKind.Object
            && (Integer(song,"position")>0 || Integer(song,"no")>0));

    static CatalogAlbum? ReadAlbum(JsonElement node)
    {
        if(Id(node) is not {} id || Integer(node,"size") is not >0 || !node.TryGetProperty("artist",out var artist))return null;
        var name=Text(node,"name");
        var credits=Text(artist,"name");
        if(name.Length==0 || credits.Length==0)return null;
        DateOnly? released=null;
        if(node.TryGetProperty("publishTime",out var time) && time.ValueKind==JsonValueKind.Number
            && time.TryGetInt64(out long millis) && millis is >0 and <=253402300799999)
            released=DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime);
        return new(id,name,credits,Integer(node,"size"),released);
    }
}
