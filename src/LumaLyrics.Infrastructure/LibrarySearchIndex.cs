using System.Globalization;
using LumaLyrics.Core;
namespace LumaLyrics.Infrastructure;

// An immutable metadata snapshot: normalized once per catalog generation; bounded
// query cache and narrowing for successive keystrokes. Preserve input order and
// repeated occurrences (especially in playlists). No personal data is persisted.
public sealed class NormalizedLibrarySearchIndex<T>
{
    readonly T[] rows;
    readonly string[][] searchable;
    readonly List<Entry> recent=[];
    const int Capacity=4;
    sealed record Entry(string[] Terms,int[] Positions,T[] Rows);
    public NormalizedLibrarySearchIndex(IEnumerable<T> items,Func<T,IEnumerable<string>> metadata,bool alreadyNormalized=false,CancellationToken token=default)
    {
        rows=items.ToArray();
        var normalized=new Dictionary<string,string>(StringComparer.Ordinal);
        string Prepare(string text)
        {
            token.ThrowIfCancellationRequested();if(alreadyNormalized)return text;
            if(!normalized.TryGetValue(text,out var value))normalized[text]=value=MatchRules.Normalize(text);
            return value;
        }
        searchable=rows.Select(row=>{token.ThrowIfCancellationRequested();return metadata(row).Select(Prepare).Distinct(StringComparer.Ordinal).ToArray();}).ToArray();
    }
    public int Count=>rows.Length;
    public static string[] Terms(string query)=>query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
        .Select(MatchRules.Normalize).Where(t=>t.Length>0).Distinct(StringComparer.Ordinal).OrderBy(t=>t,StringComparer.Ordinal).ToArray();
    public IReadOnlyList<T> Find(string query)
    {
        var terms=Terms(query);
        if(terms.Length==0)return rows;
        int hit=recent.FindIndex(e=>e.Terms.SequenceEqual(terms));
        if(hit>=0){var cached=recent[hit];recent.RemoveAt(hit);recent.Insert(0,cached);return cached.Rows;}
        // If every earlier term is a substring of some new term, every new hit
        // must also have been an earlier hit, even across multiple fields.
        var prior=recent.Where(e=>e.Terms.All(old=>terms.Any(t=>t.Contains(old,StringComparison.Ordinal)))).MinBy(e=>e.Positions.Length);
        var candidates=prior is null?Enumerable.Range(0,rows.Length):prior.Positions;
        int[] positions=candidates.Where(i=>terms.All(t=>searchable[i].Any(s=>s.Contains(t,StringComparison.Ordinal)))).ToArray();
        var result=new Entry(terms,positions,positions.Select(i=>rows[i]).ToArray());
        recent.Insert(0,result);if(recent.Count>Capacity)recent.RemoveAt(Capacity);
        return result.Rows;
    }
}

public sealed class LibraryWorkspaceSearchIndex
{
    readonly LibraryManagedSong[] rows;
    readonly string[] metadata;
    readonly Dictionary<LibraryOriginalState,int[]> original;
    readonly Dictionary<LibraryChineseState,int[]> chinese;
    readonly Dictionary<LibraryCoverState,int[]> cover;
    readonly Dictionary<int,int[]> quick;
    readonly List<(LibraryWorkspaceFilter Filter,string Culture,int[] Positions)> recent=[];
    public LibraryWorkspaceSearchIndex(IEnumerable<LibraryManagedSong> items,CancellationToken token=default)
    {
        rows=items.ToArray();
        metadata=rows.Select(r=>{token.ThrowIfCancellationRequested();return r.Track.Title+" "+r.Track.Artist+" "+r.Track.Album;}).ToArray();
        var indexed=Enumerable.Range(0,rows.Length).ToArray();
        original=indexed.GroupBy(i=>rows[i].Status.Original).ToDictionary(g=>g.Key,g=>g.ToArray());
        chinese=indexed.GroupBy(i=>rows[i].Status.Chinese).ToDictionary(g=>g.Key,g=>g.ToArray());
        cover=indexed.GroupBy(i=>rows[i].Status.Cover).ToDictionary(g=>g.Key,g=>g.ToArray());
        quick=Enumerable.Range(1,6).ToDictionary(q=>q,q=>indexed.Where(i=>{token.ThrowIfCancellationRequested();return LibraryWorkspaceFilter.MatchesQuick(rows[i].Status,q);}).ToArray());
    }
    public IReadOnlyList<LibraryManagedSong> Find(LibraryWorkspaceFilter filter,DateTimeOffset? now=null)
    {
        // Cooling status changes with the clock even if the underlying library
        // snapshot did not change. Cache the time-independent candidates only.
        var stable=filter with{Cooling=null};string culture=CultureInfo.CurrentCulture.Name;
        int hit=recent.FindIndex(e=>e.Filter==stable && e.Culture==culture);
        int[] positions;
        if(hit>=0)
        {
            var entry=recent[hit];positions=entry.Positions;recent.RemoveAt(hit);recent.Insert(0,entry);
        }
        else
        {
            List<int[]> candidates=[];
            if(stable.Original is {} o)candidates.Add(original.GetValueOrDefault(o)??[]);
            if(stable.Chinese is {} c)candidates.Add(chinese.GetValueOrDefault(c)??[]);
            if(stable.Cover is {} a)candidates.Add(cover.GetValueOrDefault(a)??[]);
            if(quick.TryGetValue(stable.Quick,out var q))candidates.Add(q);
            IEnumerable<int> indices=candidates.Count==0?Enumerable.Range(0,rows.Length):candidates.MinBy(a=>a.Length)!;
            var terms=stable.Search.Split((char[]?)null,StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            positions=indices.Where(i=>stable.MatchesStatus(rows[i].Status) && terms.All(term=>metadata[i].Contains(term,StringComparison.CurrentCultureIgnoreCase))).ToArray();
            recent.Insert(0,(stable,culture,positions));if(recent.Count>4)recent.RemoveAt(4);
        }
        DateTimeOffset instant=now??DateTimeOffset.UtcNow;
        return positions.Where(i=>filter.Cooling is not {} cooling || (rows[i].Status.RetryUtc is {} retry && retry>instant)==cooling).Select(i=>rows[i]).ToArray();
    }
}
