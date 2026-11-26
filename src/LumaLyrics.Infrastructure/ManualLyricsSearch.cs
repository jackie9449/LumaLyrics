using System.Text;
using System.Text.RegularExpressions;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public interface IManualLyricsSearch
{
    Task<IReadOnlyList<LyricsCandidate>> SearchManualAsync(Track query,CancellationToken token);
}

public sealed record ManualLyricsQuery(string Title,string Artist,bool Keywords=false)
{
    public string Text=>string.Join(" ",new[]{Title,Artist}.Where(s=>s.Length>0));
}

// Query cleanup and ranking improve discovery; they never establish recording identity.
public static partial class ManualLyricsSearch
{
    [GeneratedRegex(@"\((?!\s*CV\s*:)[^)]*\)|\[(?!\s*CV\s*:)[^\]]*\]|【[^】]*】",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]private static partial Regex Brackets();
    [GeneratedRegex(@"\s+(?:feat(?:uring)?|ft)(?:\.\s*|\s+)[^()\[\]]+\z",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]private static partial Regex Featured();
    [GeneratedRegex(@"\s+[-–—]\s*live\s*\z",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]private static partial Regex DashLiveSuffix();
    [GeneratedRegex(@"\s*(?:原声|原聲|原唱|官方音源)\s*$")]private static partial Regex ArtistLabel();
    [GeneratedRegex(@"\s+")]private static partial Regex Spaces();
    static string Text(string value)=>Spaces().Replace(value.Normalize(NormalizationForm.FormKC)," ").Trim();
    public static string CleanTitle(string title)
    {
        var original=Text(title);
        var cleaned=Text(DashLiveSuffix().Replace(Featured().Replace(Brackets().Replace(original," "),""),""));
        return cleaned.Length>0?cleaned:original;
    }
    public static string CleanArtist(string artist)
    {
        string first=MatchRules.SplitArtistCredits(Text(artist)).FirstOrDefault() ?? "";
        return Text(ArtistLabel().Replace(Brackets().Replace(first," "),""));
    }
    internal static ManualLyricsQuery StructuredQuery(Track track)=>new(Text(track.Title),Text(track.Artist));
    public static IReadOnlyList<ManualLyricsQuery> Queries(Track input,bool includeKana=true)
    {
        var track=TrackMetadata.FromAppleSession(input);
        var primary=StructuredQuery(track);
        if(primary.Title.Length==0)return [];
        var title=CleanTitle(primary.Title);
        var artist=CleanArtist(primary.Artist);
        var queries=new List<ManualLyricsQuery>{primary,new(title,artist,true),new(title,"")};
        if(MatchRules.SplitBilingualTitle(primary.Title) is {} bilingual)
        {
            var native=new ManualLyricsQuery(bilingual.Native,artist,Keywords:true);
            if(!queries.Any(query=>query.Title==native.Title && query.Artist==native.Artist))queries.Add(native);
        }
        if(includeKana && KanaQuery(track) is {} kana)queries.Add(kana);
        return queries.Distinct().ToArray();
    }
    internal static ManualLyricsQuery? KanaQuery(Track track)
    {
        string title=CleanTitle(track.Title),artist=CleanArtist(track.Artist);
        string? kanaTitle=JapaneseKana.SearchKatakana(title),kanaArtist=JapaneseKana.SearchKatakana(artist);
        bool plausible=kanaTitle is not null && kanaArtist is not null
            || new[]{title,artist,track.Album}.Any(value=>JapaneseKana.HasKana(value) || JapaneseKana.HasMarkedVowel(value));
        if(!plausible || kanaTitle is null && kanaArtist is null || title.Length==0)return null;
        return new(kanaTitle??title,kanaArtist??artist,Keywords:true);
    }
    static int TitleRank(Track query,Track candidate)
    {
        var title=MatchRules.Normalize(query.Title);var other=MatchRules.Normalize(candidate.Title);
        var clean=MatchRules.Normalize(CleanTitle(query.Title));var otherClean=MatchRules.Normalize(CleanTitle(candidate.Title));
        if(title.Length==0 || other.Length==0)return 0;
        if(title==other)return 4;
        if(clean==otherClean)return 4;
        if(JapaneseKana.SameReading(query.Title,candidate.Title) || JapaneseKana.SameReading(CleanTitle(query.Title),CleanTitle(candidate.Title)))return 3;
        if(clean.Length>1 && otherClean.Contains(clean,StringComparison.Ordinal))return 2;
        return otherClean.Length>1 && clean.Contains(otherClean,StringComparison.Ordinal)?1:0;
    }
    static int ArtistRank(Track query,Track candidate)
    {
        var artist=MatchRules.Normalize(CleanArtist(query.Artist));var other=MatchRules.Normalize(CleanArtist(candidate.Artist));
        return artist.Length==0?0:artist==other || JapaneseKana.SameReading(artist,other)?2:other.Contains(artist,StringComparison.Ordinal)
            || MatchRules.Normalize(candidate.Title+" "+candidate.Album).Contains(artist,StringComparison.Ordinal)?1:0;
    }
    public static IEnumerable<LyricsCandidate> Rank(Track query,IEnumerable<LyricsCandidate> candidates)=>candidates
        .OrderByDescending(c=>c.CatalogMatch?.Confirms(query,c)==true)
        .ThenByDescending(c=>TitleRank(query,c.Track)).ThenByDescending(c=>ArtistRank(query,c.Track))
        .ThenByDescending(c=>MatchRules.Score(query,c).Score).ThenByDescending(c=>!string.IsNullOrWhiteSpace(c.SyncedLyrics));
    public static IReadOnlyList<LyricsCandidate> Candidates(Track query,IEnumerable<LyricsCandidate> candidates)=>Rank(query,candidates
        .Where(c=>c.Id>0 && (c.Instrumental || !string.IsNullOrWhiteSpace(c.Content)))
        .GroupBy(c=>(c.ProviderName,c.Id)).Select(g=>g.OrderByDescending(c=>!string.IsNullOrWhiteSpace(c.SyncedLyrics)).First())).Take(100).ToArray();
    internal static string Unavailable(string source,Exception error)=>error is LyricsProviderException{StatusCode:{ } status}?$"{source}（{status}）":source;
}
