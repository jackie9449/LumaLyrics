namespace LumaLyrics.Infrastructure;

public sealed record LibraryWorkspaceFilter(string Search="",int Quick=0,LibraryOriginalState? Original=null,LibraryChineseState? Chinese=null,
    LibraryCoverState? Cover=null,bool? Cooling=null)
{
    public bool Matches(LibraryManagedSong row)
    {
        var s=row.Status;
        if(!MatchesStatus(s) || Cooling is {} cooling && s.IsCoolingDown!=cooling)return false;
        var metadata=row.Track.Title+" "+row.Track.Artist+" "+row.Track.Album;
        return Search.Split((char[]?)null,StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .All(term=>metadata.Contains(term,StringComparison.CurrentCultureIgnoreCase));
    }
    internal bool MatchesStatus(LibrarySongStatus s)=>
        (Original is null || s.Original==Original) && (Chinese is null || s.Chinese==Chinese) &&
        (Cover is null || s.Cover==Cover) && MatchesQuick(s,Quick);
    internal static bool MatchesQuick(LibrarySongStatus s,int quick)=>quick switch
    {
        1=>s.Original is not (LibraryOriginalState.Ready or LibraryOriginalState.Instrumental),
        2=>s.Chinese==LibraryChineseState.Missing,3=>s.Chinese==LibraryChineseState.Partial,
        4=>s.Chinese==LibraryChineseState.Outdated,5=>s.Chinese is LibraryChineseState.Complete or LibraryChineseState.Partial,
        6=>s.HasOnlyStaticLyrics,_=>true
    };
}
