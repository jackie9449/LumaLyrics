using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

internal sealed record AppleCatalogSong(long Id,long AlbumId,int Disc,int Number,Track Track);
internal sealed record AppleCatalogAlbum(long Id,long ArtistId,string Name,string Artist,int Count,DateOnly? Released,IReadOnlyList<AppleCatalogSong> Songs);
internal sealed record AppleLocalizedRelease(AppleCatalogAlbum Published,AppleCatalogAlbum Localized)
{
    internal bool VerifiedCompanionEp { get; init; }
    internal bool WholeAlbumVerified { get; init; } = true;
    internal bool ExhaustedStorefronts { get; init; }

    internal (AppleCatalogSong Display, AppleCatalogSong Alias)? VerifiedTrackAlias(Track input)
    {
        if(Published.Id!=Localized.Id || Published.ArtistId!=Localized.ArtistId)return null;
        var pairs=(from a in Published.Songs join b in Localized.Songs on a.Id equals b.Id
                   where a.Id>0 && a.AlbumId==Published.Id && b.AlbumId==Localized.Id
                       && a.Disc==b.Disc && a.Number==b.Number
                       && CatalogRecordingMatch.PlausibleDuration(a.Track.DurationMs,b.Track.DurationMs)
                       && MatchRules.SameStrictRecordingVersion(a.Track,b.Track)
                       && CatalogRecordingMatch.MatchesLocal(input,a.Track,b.Track)
                   select (a,b)).Take(2).ToArray();
        if(pairs.Length!=1)return null;
        var (display,alias)=pairs[0];
        if(SameNames(display.Track) && SameNames(alias.Track))return null;
        var title=MatchRules.Normalize(alias.Track.Title);
        if(Localized.Songs.Any(s=>s.Id!=alias.Id && MatchRules.Normalize(s.Track.Title)==title
            && CatalogRecordingMatch.PlausibleDuration(s.Track.DurationMs,alias.Track.DurationMs)))return null;
        return (display,alias);

        bool SameNames(Track t)=>CatalogRecordingMatch.SameName(input.Title,t.Title)
            && CatalogRecordingMatch.SameName(input.Artist,t.Artist)
            && CatalogRecordingMatch.SameName(input.Album,t.Album);
    }

    internal bool HasDistinctRecording(Track track)
        => Published.Id==Localized.Id || Published.Songs.Count(song=>song.Track.DurationMs==track.DurationMs
            && (!VerifiedCompanionEp || AppleReleaseCatalog.IsOffVocal(song.Track.Title)==AppleReleaseCatalog.IsOffVocal(track.Title)))==1;

    internal (Track Published,Track Localized)? FindDistinctRecording(Track track)
    {
        if(!WholeAlbumVerified)return null;
        var matches=Published.Songs.Zip(Localized.Songs)
            .Where(pair=>CatalogRecordingMatch.MatchesLocal(track,pair.First.Track,pair.Second.Track)).Take(2).ToArray();
        if(matches.Length!=1 || !HasDistinctRecording(matches[0].First.Track))return null;
        var (published,localized)=matches[0];
        return MatchesPlaybackNames(published.Track) && MatchesPlaybackNames(localized.Track)
            ?null:(published.Track,localized.Track);

        bool MatchesPlaybackNames(Track edition)=>CatalogRecordingMatch.SameName(track.Title,edition.Title)
            && CatalogRecordingMatch.SameName(track.Artist,edition.Artist)
            && CatalogRecordingMatch.SameName(track.Album,edition.Album);
    }
}

// Uses the public iTunes Search API. Only metadata is read, including when checking an album.
internal sealed partial class AppleReleaseCatalog : IDisposable
{
    const string Us = "country=us", Japan = "country=jp&lang=ja_jp", Taiwan = "country=tw&lang=zh_tw", HongKong = "country=hk&lang=zh_hk";
    static readonly string[] JapaneseStorefronts = [Japan];
    static readonly string[] ChineseStorefronts = [Taiwan, HongKong, Japan];
    static readonly string[] FeaturedReleaseStorefronts = [Japan, Taiwan, HongKong];
    const int SearchLimit=24;
    const int MaximumTracks=200;
    const int ReleaseCacheCapacity=64;
    const int MissCacheCapacity=128;
    static readonly RequestLimiter LiveRequests=new(TimeSpan.FromSeconds(3.2));
    readonly RequestLimiter requests;
    readonly HttpClient client;
    readonly AppLog? log;
    readonly SemaphoreSlim cacheGate=new(1,1);
    Cache cache=new();

    enum AlbumFetchStatus { Found, EmptyOrHeaderOnly, Invalid }
    readonly record struct AlbumFetch(AlbumFetchStatus Status, AppleCatalogAlbum? Album);
    readonly record struct CachedAlbum(AlbumFetchStatus Status, AppleCatalogAlbum? Album, DateTimeOffset Expires);
    readonly record struct SearchOutcome(AppleLocalizedRelease? Release, bool CacheMiss);

    sealed class Cache
    {
        public readonly Dictionary<(long AlbumId, string Storefront), CachedAlbum> Albums = new();
        public readonly Dictionary<((string Artist,string Album) Album,bool Chinese),(AppleLocalizedRelease Release,DateTimeOffset Expires)> Releases=new();
        public readonly Dictionary<(string Fingerprint,double? DurationMs,bool Chinese),DateTimeOffset> Misses=new();
    }

    internal AppleReleaseCatalog(HttpMessageHandler? handler,AppLog? log=null)
    {
        this.log=log;
        requests=handler is null?LiveRequests:new(TimeSpan.Zero);
        client=handler is null?new HttpClient():new HttpClient(handler);
        client.BaseAddress=new("https://itunes.apple.com/");
        client.Timeout=TimeSpan.FromSeconds(12);
        client.MaxResponseContentBufferSize=2*1024*1024;
    }

    internal async Task<AppleLocalizedRelease?> FindAsync(Track track,CancellationToken token,bool preferChinese=false,TimeSpan? maxBudget=null)
    {
        track=TrackMetadata.FromAppleSession(track);
        string[] fields=[track.Title,track.Album,track.Artist];
        bool chinese=!fields.Any(HasJapaneseKana) && !fields.Any(JapaneseKana.HasMarkedVowel)
            && (preferChinese || IsLatinArtist(track.Artist) && fields.Any(HasHan)
                || HasHan(track.Artist) && !HasHan(track.Title) && track.Title.Any(MatchRules.IsLatinLetter));
        bool featured=NetEaseReleaseCreditEvidence.WithoutFeaturing(track.Album)!=track.Album;
        long started=Environment.TickCount64;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(maxBudget??TimeSpan.FromSeconds(chinese || featured?45:25));
        try
        {
            var release=await FindWithinBudgetAsync(track,chinese,featured,budget.Token,token);
            token.ThrowIfCancellationRequested();
            if (log?.VerboseEnabled == true)
            {
                string outcome=release is null?"candidates=0 reason=no verified release chosen=(none)"
                    :$"candidates=1 reason=verified release chosen=Apple #{release.Published.Id} tracks={release.Published.Count}";
                string storefronts=chinese?"US+TW/HK/JP":featured?"US+JP/TW/HK":"US+JP";
                log.Debug("AppleCatalog",$"route=Apple {storefronts} elapsedMs={Environment.TickCount64-started} {outcome}");
            }
            return release;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            log?.Warn("AppleCatalog",budget.IsCancellationRequested?"Localized release lookup timed out.":"Catalog request timed out.");
            throw;
        }
        catch(HttpRequestException ex)
        {
            string message=ex.StatusCode switch
            {
                HttpStatusCode.TooManyRequests=>"HTTP 429 rate limit.",
                {} status=>$"Request returned HTTP {(int)status}.",
                null=>"Network request failed."
            };
            log?.Warn("AppleCatalog",message);
            throw;
        }
        catch(JsonException)
        {
            log?.Warn("AppleCatalog","Invalid catalog JSON response.");
            throw;
        }
        catch(IOException)
        {
            log?.Warn("AppleCatalog","Failed to read the network response.");
            throw;
        }
    }

    internal async Task<AppleCatalogAlbum?> FindVerifiedAlbumAsync(Track track, CancellationToken token)
    {
        track = TrackMetadata.FromAppleSession(track);
        var release = await FindAsync(track, token);
        if (release is { WholeAlbumVerified: true })
        {
            var (published, localized) = (release.Published, release.Localized);
            var recording = published.Songs.Zip(localized.Songs)
                .FirstOrDefault(pair => CatalogRecordingMatch.MatchesLocal(track, pair.First.Track, pair.Second.Track));
            if (recording.First is null) return published;

            bool nativeArtist = HasNativeText(track.Artist);
            bool localizedIntroducesNativeArtist =
                (HasNativeText(localized.Artist) && !HasNativeText(published.Artist)) ||
                localized.Songs.Zip(published.Songs).Any(pair =>
                    HasNativeText(pair.First.Track.Artist) && !HasNativeText(pair.Second.Track.Artist));
            if (!nativeArtist && localizedIntroducesNativeArtist) return published;

            bool localizedAlbumMatches = CatalogRecordingMatch.SameName(track.Album, localized.Name);
            bool publishedAlbumMatches = CatalogRecordingMatch.SameName(track.Album, published.Name);
            var publishedSong = recording.First.Track;
            var localizedSong = recording.Second.Track;
            int publishedScore = MetadataMatches(publishedAlbumMatches, published.Artist, publishedSong.Artist, publishedSong.Title);
            int localizedScore = MetadataMatches(localizedAlbumMatches, localized.Artist, localizedSong.Artist, localizedSong.Title);
            if (!nativeArtist)
            {
                bool nativeTitle = HasNativeText(track.Title), nativeAlbum = HasNativeText(track.Album);
                if (!nativeTitle && !nativeAlbum)
                    return localizedAlbumMatches && !publishedAlbumMatches ? localized : published;

                bool chooseLocalized = localizedScore > publishedScore || localizedScore == publishedScore &&
                    (nativeAlbum && HasNativeText(localized.Name) || nativeTitle && HasNativeText(localizedSong.Title));
                return chooseLocalized ? localized : published;
            }

            return localizedScore > publishedScore || localizedScore >= publishedScore &&
                (HasNativeText(localized.Artist) || HasNativeText(localizedSong.Artist) ||
                    HasNativeText(localized.Name) || HasNativeText(localizedSong.Title))
                ? localized : published;

            int MetadataMatches(bool albumMatches, string albumArtist, string songArtist, string title) =>
                (albumMatches ? 1 : 0) + (MatchRules.ArtistCreditsCover(albumArtist, track.Artist, 0) ||
                    MatchRules.ArtistCreditsCover(songArtist, track.Artist, 0) ? 1 : 0) +
                (CatalogRecordingMatch.SameName(track.Title, title) ? 1 : 0);
        }

        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist) ||
            string.IsNullOrWhiteSpace(track.Album)) return null;

        var songTerm = Uri.EscapeDataString(track.Title + " " + track.Artist);
        var usSongs = await SearchSongsAsync(songTerm, Us, token);
        var singles = usSongs.Where(s => CatalogRecordingMatch.MatchesLocal(track, s.Track, s.Track)).ToArray();
        if (singles.Length > 1)
        {
            var exactAlbum = singles.Where(s => CatalogRecordingMatch.SameName(track.Album, s.Track.Album)).ToArray();
            if (exactAlbum.Length > 0) singles = exactAlbum;
        }

        var albumIds = singles.Select(s => s.AlbumId).Distinct().ToArray();
        if (albumIds.Length != 1) return null;

        var album = await GetAlbumAsync(albumIds[0], Us, token);
        return album is not null && album.Songs.Count(s => CatalogRecordingMatch.MatchesLocal(track, s.Track, s.Track)) == 1
            ? album : null;
    }

    async Task<AppleLocalizedRelease?> FindWithinBudgetAsync(Track track,bool chinese,bool featured,CancellationToken token,CancellationToken caller)
    {
        var current=Volatile.Read(ref cache);
        var songKey=(track.Fingerprint,track.DurationMs,chinese);
        var albumKey=AlbumKey(track.Artist,track.Album);
        await cacheGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            if(current.Misses.TryGetValue(songKey,out var missUntil) && missUntil>now)return null;
            current.Misses.Remove(songKey);
            if(current.Releases.TryGetValue((albumKey,chinese),out var cached) && cached.Expires>now)
            {
                var matched=cached.Release.Published.Songs.Zip(cached.Release.Localized.Songs)
                    .Where(pair=>CatalogRecordingMatch.MatchesLocal(track,pair.First.Track,pair.Second.Track)).Take(2).ToArray();
                if(cached.Release.WholeAlbumVerified && matched.Length>0)
                {
                    if(matched.Length!=1 || !cached.Release.HasDistinctRecording(matched[0].First.Track))return null;
                    if(cached.Release.ExhaustedStorefronts || cached.Release.FindDistinctRecording(track) is not null)
                        return cached.Release;
                }
                if(cached.Release.VerifiedTrackAlias(track) is not null)return cached.Release;
            }

            var outcome=await SearchAsync(track,chinese,featured,current,token,caller);
            var release=outcome.Release;
            caller.ThrowIfCancellationRequested();
            if(release is not { ExhaustedStorefronts:false })token.ThrowIfCancellationRequested();
            if(release is null)
            {
                if(!outcome.CacheMiss)return null;
                if(current.Misses.Count>=MissCacheCapacity)current.Misses.Remove(current.Misses.MinBy(pair=>pair.Value).Key);
                current.Misses[songKey]=DateTimeOffset.UtcNow.AddMinutes(5);
                return null;
            }

            var expires=DateTimeOffset.UtcNow.AddHours(1);
            foreach(var key in new[]{albumKey,AlbumKey(release.Published.Artist,release.Published.Name),
                AlbumKey(release.Localized.Artist,release.Localized.Name),AlbumKey(release.Published.Artist,release.Localized.Name)}.Distinct())
            {
                if(current.Releases.Count>=ReleaseCacheCapacity && !current.Releases.ContainsKey((key,chinese)))
                    current.Releases.Remove(current.Releases.MinBy(pair=>pair.Value.Expires).Key);
                current.Releases[(key,chinese)]=(release,expires);
            }
            return release;
        }
        finally{cacheGate.Release();}
    }

    internal void ClearCache()=>Interlocked.Exchange(ref cache,new());

    internal static (string Artist,string Album) AlbumKey(string artist,string album)
        =>(MatchRules.Normalize(artist),MatchRules.Normalize(album));

    [GeneratedRegex(@"\s+[-–—]\s*(?:EP|Single)\s*\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseSuffix();

    [GeneratedRegex(@"(?:\(\s*off[\s-]*vocal\s*\)|\[\s*off[\s-]*vocal\s*\])\s*\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex OffVocalSuffix();

    internal static string AlbumSearchName(string album)=>ReleaseSuffix().Replace(album,"");

    internal static bool HasExtendedPlaySuffix(string album)
        =>ReleaseSuffix().Match(album).Value.TrimEnd().EndsWith("EP",StringComparison.OrdinalIgnoreCase);

    internal static bool IsOffVocal(string title)=>OffVocalSuffix().IsMatch(title.Normalize(NormalizationForm.FormKC));

    internal static (string Native,string Latin)? BilingualReleaseName(string album)
    {
        if(string.IsNullOrWhiteSpace(album))return null;
        string title=AlbumSearchName(album);
        bool delimitedReading=title.EndsWith('-') && title.Contains(" -",StringComparison.Ordinal);
        if(MatchRules.SplitBilingualTitle(title,allowWhitespace:delimitedReading) is not {} names)return null;
        string suffix=album[title.Length..];
        return (names.Native+suffix,names.Latin.Trim('-')+suffix);
    }

    sealed record AlbumAnchor(long AlbumId, AppleCatalogSong? Published=null, AppleCatalogSong? Localized=null)
    {
        public AppleCatalogSong? Song => Published ?? Localized;
    }

    async Task<SearchOutcome> SearchAsync(Track track,bool chinese,bool featured,Cache current,CancellationToken token,CancellationToken caller)
    {
        bool hadInvalidAlbum=false;
        AppleLocalizedRelease? fallbackSameName=null;
        async Task<AppleCatalogAlbum?> Lookup(long id,string region)
        {
            var result=await FetchAlbumAsync(current,id,region,token);
            if(result.Status==AlbumFetchStatus.Invalid)hadInvalidAlbum=true;
            return result.Album;
        }

        bool Prefer(AppleLocalizedRelease release)
        {
            if(release.FindDistinctRecording(track) is not null || release.VerifiedTrackAlias(track) is not null)return true;
            fallbackSameName??=release;
            return false;
        }

        static SearchOutcome Complete(AppleLocalizedRelease release)=>new(release with { ExhaustedStorefronts=true },false);
        bool trackGuest=NetEaseReleaseCreditEvidence.WithoutFeaturing(track.Title)!=track.Title;
        string songTerm=Uri.EscapeDataString(track.Title+" "+track.Artist);
        var usSongs=await SearchSongsAsync(songTerm,Us,token);
        var singles=usSongs.Where(s=>CatalogRecordingMatch.MatchesLocal(track,s.Track,s.Track)).ToArray();
        if(singles.Length>1)
        {
            // CatalogAlbumMatches also accepts release suffixes. Prefer the literal album name when it is unique.
            var exactAlbum=singles.Where(s=>CatalogRecordingMatch.SameName(track.Album,s.Track.Album)).ToArray();
            if(exactAlbum.Length==1)singles=exactAlbum;
        }
        bool hasNativeText=new[]{track.Title,track.Artist,track.Album}.Any(s=>HasHan(s) || HasJapaneseKana(s));
        if(!chinese && !hasNativeText && singles.Length>1)return new(null,true);

        AlbumAnchor? anchor=singles.Length==1?new(singles[0].AlbumId,singles[0]):null;
        AppleCatalogAlbum? published=null;
        string? missingStorefront=null;
        var storefronts=chinese && !trackGuest?ChineseStorefronts:featured || chinese?FeaturedReleaseStorefronts:JapaneseStorefronts;
        bool checkedUs=false;
        try
        {
            foreach(string storefront in storefronts)
            {
                AppleCatalogSong? displayName=null;
                if(anchor is null)
                {
                    string? nativeSearch=chinese || hasNativeText?storefront:null;
                    var choices=await DiscoverAlbumAsync(track,songTerm,usSongs,nativeSearch,token);
                    if(choices.Length>1)return new(null,!hadInvalidAlbum);
                    anchor=choices.SingleOrDefault();
                    if(anchor is null)continue;
                    displayName=anchor.Localized;
                }
                if(!checkedUs)
                {
                    checkedUs=true;
                    var lookup=await Lookup(anchor.AlbumId,Us);
                    published=WithSearchNames(lookup,anchor.Published);
                    if(lookup is not null && published is null)return new(null,!hadInvalidAlbum);
                }

                var native=await Lookup(anchor.AlbumId,storefront);
                var localized=WithSearchNames(native,displayName);
                if(published is null)
                {
                    published=localized;
                    continue;
                }
                if(native is null)missingStorefront??=storefront;
                var release=VerifyRelease(track,published,localized,anchor.Song)
                    ?? VerifyTrackOnlyRelease(track,published,localized,anchor.Song);
                if(release is not null)
                {
                    if(Prefer(release))return Complete(release);
                    continue;
                }
                if(native is null && trackGuest && storefront==Japan && published is {Count:>=5,Released:not null})
                {
                    var alternate=await FindAlternateStorefrontEditionAsync(track,published,anchor.Published,storefront,Lookup,token);
                    if(alternate is not null && Prefer(alternate))return Complete(alternate);
                    missingStorefront=null;
                }

                // A fallback storefront can also have a different name in search and lookup.
                if(native is not null && displayName is null && (chinese || hasNativeText) && anchor.Song is {} song
                    && published.Songs.SingleOrDefault(s=>s.Id==song.Id) is {} row)
                {
                    var songs=await SearchSongsAsync(songTerm,storefront,token);
                    var hits=songs.Where(s=>SamePosition(row,s) && CatalogRecordingMatch.MatchesLocal(track,row.Track,s.Track)).ToArray();
                    if(hits.Length==1)
                    {
                        var renamed=WithSearchNames(native,hits[0]);
                        var named=VerifyRelease(track,published,renamed,song) ?? VerifyTrackOnlyRelease(track,published,renamed,song);
                        if(named is not null && Prefer(named))return Complete(named);
                    }
                }
            }
            if(published is {Count:>=5,Released:not null} && missingStorefront is not null)
            {
                var alternate=await FindAlternateStorefrontEditionAsync(track,published,anchor?.Published,missingStorefront,Lookup,token);
                if(alternate is not null && Prefer(alternate))return Complete(alternate);
            }
            token.ThrowIfCancellationRequested();
            return fallbackSameName is not null?Complete(fallbackSameName):new(null,!hadInvalidAlbum);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested && !caller.IsCancellationRequested && fallbackSameName is not null)
        {
            return new(fallbackSameName with { ExhaustedStorefronts=false },false);
        }
    }

    async Task<AppleLocalizedRelease?> FindAlternateStorefrontEditionAsync(Track track,AppleCatalogAlbum published,
        AppleCatalogSong? anchor,string storefront,Func<long,string,Task<AppleCatalogAlbum?>> lookup,CancellationToken token)
    {
        var albums=await SearchAlbumsAsync(Uri.EscapeDataString(AlbumSearchName(published.Name)),storefront,token);
        var choices=albums.Where(album=>album.Id!=published.Id && SameAlternateHeader(published,album))
            .DistinctBy(album=>album.Id).Take(3).ToArray();
        if(choices.Length>0)return await ConfirmAlternateEditionsAsync(track,published,anchor,storefront,choices,lookup);
        if(storefront!=Japan || !IsLatinArtist(published.Name) || !HasExtendedPlaySuffix(published.Name)
            || !published.Songs.GroupBy(song=>song.Track.DurationMs).Any(group=>group.Count()==2
                && group.Count(song=>IsOffVocal(song.Track.Title))==1))return null;

        using var catalog=await ReadAsync($"lookup?id={published.ArtistId}&entity=album&limit={MaximumTracks}&{storefront}",token);
        var companionEps=Headers(catalog).Where(album=>album.Id!=published.Id && SameCompanionEpHeader(published,album))
            .DistinctBy(album=>album.Id).Take(3).ToArray();
        return await ConfirmAlternateEditionsAsync(track,published,anchor,storefront,companionEps,lookup,companionEp:true);
    }

    async Task<AppleLocalizedRelease?> ConfirmAlternateEditionsAsync(Track track,AppleCatalogAlbum published,
        AppleCatalogSong? anchor,string storefront,AppleCatalogAlbum[] choices,Func<long,string,Task<AppleCatalogAlbum?>> lookup,bool companionEp=false)
    {
        if(choices.Length>2)return null;

        AppleLocalizedRelease? match=null;
        foreach(var choice in choices)
        {
            var candidate=await lookup(choice.Id,storefront);
            if(VerifyRelease(track,published,candidate,anchor,companionEp) is not {} verified)continue;
            if(match is not null)return null;
            match=verified;
        }
        return match;
    }

    static bool SameAlternateHeader(AppleCatalogAlbum published,AppleCatalogAlbum localized)
        =>SameAlternateArtistAndDate(published,localized)
            && (CatalogRecordingMatch.SameName(published.Name,localized.Name) || HasBilingualAlternateName(published,localized));

    static bool SameAlternateArtistAndDate(AppleCatalogAlbum published,AppleCatalogAlbum localized)
        =>published.ArtistId==localized.ArtistId && published.Count==localized.Count && published.Count>=5
            && published.Released is {} date && date==localized.Released;

    static bool SameCompanionEpHeader(AppleCatalogAlbum published,AppleCatalogAlbum localized)
        =>SameAlternateArtistAndDate(published,localized) && HasExtendedPlaySuffix(localized.Name)
            && (HasHan(localized.Name) || HasJapaneseKana(localized.Name));

    static bool HasBilingualAlternateName(AppleCatalogAlbum published,AppleCatalogAlbum localized)
        =>BilingualReleaseName(localized.Name) is {} alias && MatchRules.CatalogAlbumMatches(published.Name,alias.Latin);

    async Task<AlbumAnchor[]> DiscoverAlbumAsync(Track track,string songTerm,AppleCatalogSong[] us,string? storefront,CancellationToken token)
    {
        bool chinese=storefront is Taiwan or HongKong;
        if(storefront is not null)
        {
            var native=await SearchSongsAsync(songTerm,storefront,token);
            var paired=(from a in us join b in native on (a.Id,a.AlbumId) equals (b.Id,b.AlbumId)
                        where CatalogRecordingMatch.MatchesLocal(track,a.Track,b.Track)
                        select new AlbumAnchor(a.AlbumId,a,b)).ToArray();
            if(paired.Length>0)return paired;
            var singles=native.Where(s=>CatalogRecordingMatch.MatchesLocal(track,s.Track,s.Track)).ToArray();
            var hits=(singles.Length>0?singles:native.Where(s=>chinese
                && CatalogRecordingMatch.SameName(track.Title,s.Track.Title)
                && MatchRules.CatalogAlbumMatches(track.Album,s.Track.Album)
                && CatalogRecordingMatch.PlausibleDuration(track.DurationMs,s.Track.DurationMs)))
                .Select(s=>new AlbumAnchor(s.AlbumId,Localized:s)).ToArray();
            if(hits.Length>0)return hits;
        }

        string term=Uri.EscapeDataString(AlbumSearchName(track.Album)+" "+track.Artist);
        var albums=new List<AppleCatalogAlbum>();
        if(storefront is null or Taiwan)albums.AddRange(await SearchAlbumsAsync(term,Us,token));
        if(storefront is not null)albums.AddRange(await SearchAlbumsAsync(term,storefront,token));
        var credited=albums.Where(a=>MatchRules.ArtistCreditsCover(track.Artist,a.Artist,0)).ToArray();
        IEnumerable<AppleCatalogAlbum> choices=chinese?albums:credited;
        var exact=choices.Where(a=>MatchRules.CatalogAlbumMatches(track.Album,a.Name)).ToArray();
        if(exact.Length>0)choices=exact;
        else if(credited.Length>0)choices=credited;
        return choices.Select(a=>new AlbumAnchor(a.Id)).Distinct().Take(2).ToArray();
    }

    async Task<AppleCatalogSong[]> SearchSongsAsync(string term,string storefront,CancellationToken token)
    {
        using var document=await ReadAsync($"search?term={term}&media=music&entity=song&limit={SearchLimit}&{storefront}",token);
        return Songs(document).Distinct().ToArray();
    }

    async Task<AppleCatalogAlbum[]> SearchAlbumsAsync(string term,string storefront,CancellationToken token)
    {
        using var document=await ReadAsync($"search?term={term}&media=music&entity=album&limit={SearchLimit}&{storefront}",token);
        return Headers(document).ToArray();
    }

    static AppleCatalogAlbum? WithSearchNames(AppleCatalogAlbum? album,AppleCatalogSong? anchor)
    {
        if(album is null || anchor is null)return album;
        var row=album.Songs.SingleOrDefault(s=>s.Id==anchor.Id);
        if(row is null || !SamePosition(row,anchor) || !MatchRules.SameRecordingVersion(row.Track,anchor.Track))return null;
        if(album.Name==anchor.Track.Album && row.Track.Title==anchor.Track.Title)return album;
        var songs=album.Songs.Select(s=>s with { Track=s.Track with
            { Album=anchor.Track.Album, Title=s.Id==anchor.Id?anchor.Track.Title:s.Track.Title } }).ToArray();
        return album.Songs.Zip(songs).All(p=>MatchRules.SameRecordingVersion(p.First.Track,p.Second.Track))
            ?album with { Name=anchor.Track.Album,Songs=songs }:null;
    }

    static bool SamePosition(AppleCatalogSong a,AppleCatalogSong b)
        =>a.Id==b.Id && a.AlbumId==b.AlbumId && a.Disc==b.Disc && a.Number==b.Number
            && CatalogRecordingMatch.PlausibleDuration(a.Track.DurationMs,b.Track.DurationMs);

    static AppleLocalizedRelease? VerifyTrackOnlyRelease(Track track,AppleCatalogAlbum published,AppleCatalogAlbum? localized,AppleCatalogSong? anchor)
    {
        if(localized is null || published.Id!=localized.Id || published.ArtistId!=localized.ArtistId)return null;
        var release=new AppleLocalizedRelease(published,localized){WholeAlbumVerified=false};
        return release.VerifiedTrackAlias(track) is {} pair && (anchor is null || SamePosition(pair.Display,anchor))
            ?release:null;
    }

    static AppleLocalizedRelease? VerifyRelease(Track track,AppleCatalogAlbum published,AppleCatalogAlbum? localized,AppleCatalogSong? anchor,
        bool companionEp=false)
    {
        if(localized is null || published.ArtistId!=localized.ArtistId || published.Count!=localized.Count)return null;
        bool differentIds=published.Id!=localized.Id;
        var release=new AppleLocalizedRelease(published,localized){VerifiedCompanionEp=companionEp};
        if(companionEp)
        {
            if(!differentIds || !SameCompanionEpHeader(published,localized)
                || published.Songs.Any(song=>!release.HasDistinctRecording(song.Track)))return null;
        }
        else if(differentIds)
        {
            int distinctDurations=published.Songs.Select(song=>song.Track.DurationMs).Distinct().Count();
            if(!SameAlternateHeader(published,localized) || distinctDurations!=published.Count
                && (distinctDurations<5 || !HasBilingualAlternateName(published,localized)))return null;
        }
        int matched=0;
        for(int i=0;i<published.Count;i++)
        {
            var display=published.Songs[i];
            var actual=localized.Songs[i];
            bool samePosition=differentIds
                ?display.Disc==actual.Disc && display.Number==actual.Number && display.Track.DurationMs==actual.Track.DurationMs
                :SamePosition(display,actual);
            if(!samePosition || !MatchRules.SameRecordingVersion(display.Track,actual.Track))return null;
            if(companionEp && IsOffVocal(display.Track.Title)!=IsOffVocal(actual.Track.Title))return null;
            if(CatalogRecordingMatch.MatchesLocal(track,display.Track,actual.Track))
            {
                if(anchor is not null && !SamePosition(display,anchor)
                    || !release.HasDistinctRecording(display.Track))return null;
                matched++;
            }
        }
        return matched==1?release:null;
    }

    internal static bool HasHan(string text)
        =>text.Any(c=>c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff');
    internal static bool HasJapaneseKana(string text)=>JapaneseKana.HasKana(text);
    private static bool HasNativeText(string text) => HasHan(text) || HasJapaneseKana(text);
    internal static bool IsLatinArtist(string artist)
        =>artist.Any(MatchRules.IsLatinLetter) && !HasHan(artist) && !HasJapaneseKana(artist);

    async Task<AppleCatalogAlbum?> GetAlbumAsync(long id,string storefront,CancellationToken token)
        =>(await FetchAlbumAsync(Volatile.Read(ref cache),id,storefront,token)).Album;

    async Task<AlbumFetch> FetchAlbumAsync(Cache current,long id,string storefront,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key=(id,storefront);
        lock(current.Albums)
        {
            if(current.Albums.TryGetValue(key,out var cached) && cached.Expires>DateTimeOffset.UtcNow)
                return new(cached.Status,cached.Album);
        }
        using var document=await ReadAsync($"lookup?id={id}&entity=song&limit={MaximumTracks}&{storefront}",token);
        token.ThrowIfCancellationRequested();
        var rawRows=Rows(document).ToArray();
        if(rawRows.Length!=document.RootElement.GetProperty("results").GetArrayLength())return new(AlbumFetchStatus.Invalid,null);
        var headers=Headers(document).Where(a=>a.Id==id).Take(2).ToArray();
        var songs=Songs(document).Where(s=>s.AlbumId==id).OrderBy(s=>s.Disc).ThenBy(s=>s.Number).ToArray();
        AlbumFetch result;
        if(headers.Length==1 && rawRows.Length==songs.Length+1 && songs.Length==headers[0].Count
            && songs.Select(s=>s.Id).Distinct().Count()==songs.Length
            && songs.Select(s=>(s.Disc,s.Number)).Distinct().Count()==songs.Length)
            result=new(AlbumFetchStatus.Found,headers[0] with{Songs=songs});
        else if(rawRows.Length==0 || rawRows.Length==1 && headers.Length==1 && songs.Length==0)
            result=new(AlbumFetchStatus.EmptyOrHeaderOnly,null);
        else return new(AlbumFetchStatus.Invalid,null);

        var ttl=result.Status==AlbumFetchStatus.Found?TimeSpan.FromHours(1):TimeSpan.FromMinutes(5);
        lock(current.Albums)
        {
            token.ThrowIfCancellationRequested();
            if(current.Albums.Count>=128 && !current.Albums.ContainsKey(key))
                current.Albums.Remove(current.Albums.MinBy(pair=>pair.Value.Expires).Key);
            current.Albums[key]=new(result.Status,result.Album,DateTimeOffset.UtcNow+ttl);
        }
        return result;
    }

    static IEnumerable<AppleCatalogAlbum> Headers(JsonDocument document)
    {
        foreach(var row in Rows(document).Where(row=>Text(row,"wrapperType")=="collection"))
        {
            long id=Number(row,"collectionId"),artistId=Number(row,"artistId"),count=Number(row,"trackCount");
            string name=Text(row,"collectionName"),artist=Text(row,"artistName");
            if(id<=0 || artistId<=0 || count is <1 or >MaximumTracks || name.Length==0 || artist.Length==0)continue;
            DateOnly? released=DateTimeOffset.TryParse(Text(row,"releaseDate"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
                ?DateOnly.FromDateTime(date.UtcDateTime):null;
            yield return new(id,artistId,name,artist,(int)count,released,[]);
        }
    }

    static IEnumerable<AppleCatalogSong> Songs(JsonDocument document)
    {
        foreach(var row in Rows(document).Where(row=>Text(row,"kind")=="song"))
        {
            long id=Number(row,"trackId"),albumId=Number(row,"collectionId"),disc=Number(row,"discNumber"),number=Number(row,"trackNumber");
            long ms=Number(row,"trackTimeMillis");
            string title=Text(row,"trackName"),artist=Text(row,"artistName"),album=Text(row,"collectionName");
            if(id<=0 || albumId<=0 || disc is <1 or >int.MaxValue || number is <1 or >int.MaxValue || ms<=0
                || title.Length==0 || artist.Length==0 || album.Length==0)continue;
            yield return new(id,albumId,(int)disc,(int)number,new(title,artist,album,ms));
        }
    }

    static IEnumerable<JsonElement> Rows(JsonDocument document)
    {
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("results",out var rows) || rows.ValueKind!=JsonValueKind.Array)
            throw new JsonException("Invalid Apple catalogue response.");
        return rows.EnumerateArray().Where(row=>row.ValueKind==JsonValueKind.Object);
    }
    static string Text(JsonElement row,string key)
        =>row.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()?.Trim()??"":"";
    static long Number(JsonElement row,string key)
        =>row.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out var n)?n:0;

    Task<JsonDocument> ReadAsync(string path,CancellationToken token)=>requests.ReadAsync(client,path,token);
    public void Dispose()=>client.Dispose();

    sealed class RequestLimiter(TimeSpan interval)
    {
        readonly SemaphoreSlim gate=new(1,1);
        DateTimeOffset next;

        public async Task<JsonDocument> ReadAsync(HttpClient client,string path,CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                var delay=next-DateTimeOffset.UtcNow;
                if(delay>TimeSpan.Zero)await Task.Delay(delay,token);
                next=DateTimeOffset.UtcNow+interval;
                using var response=await client.GetAsync(path,token);
                if(response.StatusCode==HttpStatusCode.TooManyRequests)
                    next=response.Headers.RetryAfter?.Date??DateTimeOffset.UtcNow+(response.Headers.RetryAfter?.Delta??TimeSpan.FromMinutes(1));
                response.EnsureSuccessStatusCode();
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            }
            finally{gate.Release();}
        }
    }
}
