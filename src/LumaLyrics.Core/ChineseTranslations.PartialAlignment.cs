using System.Text.RegularExpressions;

namespace LumaLyrics.Core;

public sealed record PartialTranslationAlignment(ChineseTranslation Translation, int MatchedLineCount, int TotalLineCount);

public static partial class TranslationAlignment
{
    private enum Correspondence { None, Exact, Spelling, Mask }
    private sealed record Row(int Index, double Time, string Key, string[] Words, bool Substantive, bool Masked);
    private readonly record struct Link(int Local, int Start, int End, Correspondence Kind);

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}*]+(?:['’][\p{L}\p{M}\p{N}*]+)*")]
    private static partial Regex WordTokens();

    private static readonly Dictionary<string,string> Spellings = new(StringComparer.Ordinal)
    {
        ["saviour"]="savior", ["colour"]="color", ["honour"]="honor", ["favour"]="favor",
        ["labour"]="labor", ["rumour"]="rumor", ["humour"]="humor", ["neighbour"]="neighbor",
        ["grey"]="gray", ["realise"]="realize", ["apologise"]="apologize"
    };

    private static bool SpellingPair(string a, string b)
    {
        if (a.EndsWith('s') && b.EndsWith('s')) { a=a[..^1]; b=b[..^1]; }
        return Spellings.GetValueOrDefault(a)==b || Spellings.GetValueOrDefault(b)==a;
    }

    private static Row[] Rows(LyricsDocument document) => document.Groups
        .Select((group,index)=>(group,index)).Where(item=>IsLyricText(item.group.Text))
        .Select(item=>
        {
            string text=item.group.Text;
            var words=WordTokens().Matches(text.ToLowerInvariant()).Select(m=>m.Value.Contains('*')
                ? m.Value : MatchRules.Normalize(m.Value)).ToArray();
            return new Row(item.index,item.group.TimeMs+document.FileOffsetMs,MatchRules.Normalize(text),
                words,!IsVocalization(text),text.Contains('*'));
        }).ToArray();

    private static Correspondence WordMatch(Row local, Row source)
    {
        if (local.Words.Length!=source.Words.Length) return Correspondence.None;
        var result=Correspondence.None;
        for (int i=0;i<local.Words.Length;i++)
        {
            string a=local.Words[i], b=source.Words[i];
            if (a==b) continue;
            if (result==Correspondence.None && !source.Masked && a.Length>0 && b.Length>0 &&
                a[0]==b[0] && SpellingPair(a,b)) { result=Correspondence.Spelling; continue; }
            int first=b.IndexOf('*'), last=b.LastIndexOf('*');
            if (result!=Correspondence.None || first<=0 || last>=b.Length-1 || a.Length!=b.Length ||
                !a.All(char.IsAsciiLetter) || b.AsSpan(first,last-first+1).ContainsAnyExcept('*') ||
                !a.AsSpan(0,first).SequenceEqual(b.AsSpan(0,first)) ||
                !a.AsSpan(last+1).SequenceEqual(b.AsSpan(last+1))) return Correspondence.None;
            result=Correspondence.Mask;
        }
        return result;
    }

    // Each edge consumes one entire local group and one or more complete provider groups.
    private static Link Match(Row[] local, Row[] source, int i, int j)
    {
        var row=local[i];
        if (source[j].Masked) return new(i,j,j+1,WordMatch(row,source[j]));
        int length=0;
        for (int end=j;end<source.Length && !source[end].Masked;end++)
        {
            if (!row.Key.AsSpan(length).StartsWith(source[end].Key,StringComparison.Ordinal)) break;
            length+=source[end].Key.Length;
            if (length==row.Key.Length) return new(i,j,end+1,Correspondence.Exact);
        }
        return new(i,j,j+1,WordMatch(row,source[j]));
    }

    private static List<Link>? UniquePath(Row[] local, Row[] source)
    {
        int n=local.Length,m=source.Length;
        // Bound both DP tables even for malformed, densely timestamped documents.
        if ((long)n*m>4_000_000) return null;
        var score=new int[n+1,m+1];
        for (int i=n-1;i>=0;i--)
        for (int j=m-1;j>=0;j--)
        {
            var edge=Match(local,source,i,j);
            int best=Math.Max(score[i+1,j],score[i,j+1]);
            if (edge.Kind!=Correspondence.None) best=Math.Max(best,1+score[i+1,edge.End]);
            score[i,j]=best;
        }

        // Walk the entire optimal DAG. Different orders of skipping a gap are harmless;
        // two different sets of matched edges would have a union larger than the optimum.
        var reachable=new bool[n+1,m+1];
        reachable[0,0]=true;
        var links=new List<Link>();
        for (int i=0;i<n;i++)
        for (int j=0;j<m;j++)
        {
            if (!reachable[i,j] || score[i,j]==0) continue;
            int best=score[i,j];
            if (score[i+1,j]==best) reachable[i+1,j]=true;
            if (score[i,j+1]==best) reachable[i,j+1]=true;
            var edge=Match(local,source,i,j);
            if (edge.Kind==Correspondence.None || 1+score[i+1,edge.End]!=best) continue;
            reachable[i+1,edge.End]=true;
            links.Add(edge);
            if (links.Count>score[0,0]) return null;
        }
        return links;
    }

    private static bool SafeSubstitution(Row local, Row source)
    {
        // A substitution is never translated. Reject contradictory or malformed evidence
        // even when the rest of a long song could absorb it as a single gap.
        if (source.Masked)
        {
            var masks=source.Words.Where(word=>word.Contains('*')).ToArray();
            return masks.Length==1 && masks[0].All(c=>c=='*');
        }
        return Protected(local).SequenceEqual(Protected(source));

        static IEnumerable<string> Protected(Row row) => row.Words.Select(word=>word=="ive" ? "i" : word).Where(word =>
            word.Any(char.IsDigit) || word is "cant" or "wont" or "dont" or "isnt" or "didnt" or "couldnt" or "wouldnt"
                or "shouldnt" or "wasnt" or "werent" or "arent" or "hasnt" or "hadnt" or "havent" or "doesnt"
                or "zero" or "one" or "two" or "three" or "four" or "five" or "six" or "seven" or "eight" or "nine" or "ten" ||
            word is "not" or "no" or "never" or "cannot" or "i" or "me" or "my" or "mine" or "we" or "us" or "our"
                or "you" or "your" or "he" or "him" or "his" or "she" or "her" or "hers" or "they" or "them" or "their");
    }

    private static bool SafeGaps(Row[] local, Row[] source, List<Link> links)
    {
        if (links.Count==0 || links[0].Local>3 || links[0].Start>3 ||
            local.Length-links[^1].Local-1>3 || source.Length-links[^1].End>3) return false;
        if (links[0].Local>0 && links[0].Start>0 ||
            links[^1].Local+1<local.Length && links[^1].End<source.Length) return false;
        var maskedMatches=links.Where(link=>link.Kind==Correspondence.Mask).Select(link=>link.Start).ToHashSet();
        for (int j=0;j<source.Length;j++)
            if (source[j].Masked && !maskedMatches.Contains(j) &&
                source[j].Words.Any(word=>word.Contains('*') && word.Any(c=>c!='*'))) return false;
        int gaps=0;
        for (int k=0;k<links.Count;k++)
        {
            var edge=links[k];
            bool before=k>0 && links[k-1].Local+1==edge.Local && links[k-1].End==edge.Start && links[k-1].Kind==Correspondence.Exact;
            bool after=k+1<links.Count && links[k+1].Local==edge.Local+1 && links[k+1].Start==edge.End && links[k+1].Kind==Correspondence.Exact;
            if (edge.Kind==Correspondence.Mask && !before && !after) return false;
            if (k==0) continue;
            var previous=links[k-1];
            int left=edge.Local-previous.Local-1, right=edge.Start-previous.End;
            if (left==0 && right==0) continue;
            if (++gaps>3 || left>1 || right>1 || previous.Kind!=Correspondence.Exact || edge.Kind!=Correspondence.Exact) return false;
            if (left==1 && right==1 && !SafeSubstitution(local[edge.Local-1],source[edge.Start-1])) return false;
        }
        return true;
    }

    public static PartialTranslationAlignment? AlignPartial(LyricsDocument local,LyricsDocument original,
        LyricsDocument translated,string source,string url,bool exactSourceTimes=false,
        double? maximumOriginalTimeDifferenceMs=null,bool allowUntranslatedSourceLines=false)
    {
        if (!local.IsSynced || local.Instrumental || original.Instrumental || translated.Instrumental) return null;
        // Self-alignment uses the unchanged L1 provider checks, including unused translations,
        // explicit blanks, file offsets, ambiguous neighbours and language/coverage gates.
        var validated=Align(original,original,translated,source,url,exactSourceTimes,
            allowUntranslatedSourceLines:allowUntranslatedSourceLines);
        if (validated is null) return null;
        var a=Rows(local);
        var b=Rows(original);
        int total=a.Count(row=>row.Substantive);
        if (total<10 || a.Any(row=>row.Masked) || original.Groups.Any(g=>g.Text.Contains('*') && !IsLyricText(g.Text))) return null;
        var links=UniquePath(a,b);
        if (links is null || !SafeGaps(a,b,links)) return null;

        var chinese=validated.Lines.ToDictionary(line=>line.GroupIndex,line=>line.Text);
        var lines=new List<TranslationLine>();
        int matched=0,sourceMatched=0,effective=0,characters=0;
        foreach (var edge in links)
        {
            var row=a[edge.Local];
            var texts=new List<string>();
            bool complete=true;
            for (int j=edge.Start;j<edge.End;j++)
            {
                var part=b[j];
                if (maximumOriginalTimeDifferenceMs is { } limit && Math.Abs(row.Time-part.Time)>limit) return null;
                if (part.Substantive) sourceMatched++;
                if (chinese.TryGetValue(part.Index,out string? text) && ContainsHan(text) &&
                    MatchRules.Normalize(text)!=part.Key) texts.Add(text);
                else if (part.Substantive) complete=false;
            }
            if (row.Substantive) { matched++; characters+=row.Key.Length; }
            if (!complete || texts.Count==0) continue;
            string joined=string.Join(Environment.NewLine,texts);
            if (joined.Length>4000 || MatchRules.Normalize(joined)==row.Key) continue;
            lines.Add(new(row.Index,joined));
            if (row.Substantive) effective++;
        }
        if (matched<6 || matched*100<total*90 || sourceMatched*100<b.Count(row=>row.Substantive)*85 ||
            effective*100<total*90 || characters*100L<a.Where(row=>row.Substantive).Sum(row=>row.Key.Length)*95L) return null;
        string review=$"{source} · 局部对应（已对应 {matched}/{total} 组，缺行留空） · 语义未人工逐首校对";
        return new(new(Hash(local.Raw),lines,source,url,review,DateTimeOffset.UtcNow),matched,total);
    }
}
