using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text;
using System.Text.RegularExpressions;
namespace LumaLyrics.Core;

public sealed record TranslationLine(int GroupIndex,string Text);
public sealed record ChineseTranslation(string SourceHash,IReadOnlyList<TranslationLine> Lines,string Source,string SourceUrl,string Review,DateTimeOffset PreparedUtc,bool Draft=false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlatformMachine { get; init; }

    public string TextAt(int groupIndex)=>Lines.FirstOrDefault(l=>l.GroupIndex==groupIndex)?.Text??"";
}

public enum TranslationAlignmentFailure { None, InvalidDocument, Timing, Coverage, Text, AmbiguousRepetition, TruncatedOriginal }

public static partial class TranslationAlignment
{
    const string ChineseCredits =
        "作[词詞]|作曲|[编編]曲|翻[译譯訳]|[译譯]者|[词詞]曲|[词詞曲]|(?:[联聯]合|[执執]行)?[制製]作人|(?:附加|协力|協力)?[制製]作|[监監][制製]|" +
        "音[频頻](?:助理|工程[师師])|母[带帶](?:工程[师師]?|[处處]理)?|混音(?:工程[师師]?|助理|[师師])?|" +
        "[录錄]音(?:工程[师師]?|[师師]|助理|棚|室|[制製]作)?|主人[声聲]|人[声聲](?:[制製]作|[编編][辑輯])?|主唱|伴唱|配唱|合[声聲]|和[声聲](?:[编編][写寫])?|" +
        "音[乐樂][总總][监監]|[监監]唱|[声聲][乐樂]指[导導]|演奏|伴奏|" +
        "[键鍵][盘盤]|合成器|[钢鋼]琴|(?:[电電]|木|原[声聲]|低音)?吉他|[贝貝]斯|鼓手?|弦[乐樂](?:[编編][写寫])?|小提琴|大提琴|打[击擊][乐樂]|[萨薩]克斯|管弦[乐樂]|" +
        "[编編]程|程序|[统統][筹籌]|企[划劃]|出品|[发發]行|版[权權]|翻唱|[译譯][词詞]|[润潤]色|校[对對]|[时時][轴軸]|歌手|[专專][辑輯]|演唱|작사|작곡|편곡";
    const string EnglishCredits =
        @"OP|SP|(?:Co-|Executive\s+)?Producer|(?:(?:Lead(?:\s*&\s*Backing)?|Backing|Background|Additional)\s+)?Vocals?(?:\s+by)?|Vocals?\s+Produced\s+by|" +
        @"(?:(?:Mastering|Mixing|Recording|Assistant|Audio|Vocal)\s+)?Engineer|Mixer|Studio\s+Personnel|Composer|Lyricist|" +
        @"Piano|Keyboards?|Synth(?:esizer)?|(?:(?:12-\s*&\s*6-String|12-String|Electric|Acoustic|Lead|Rhythm)\s+)*Guitars?|" +
        @"Bass|Drums?(?:\s*&\s*Percussion)?|Percussion|Strings|Violin|Cello|Saxophone|Programming|Copyright|Lyrics?(?:\s+by)?|" +
        @"(?:Written|Co-Written|Produced|Published|Translated|Arranged|Mixed|Mastered|Recorded|Engineered|Distributed)\s+by|" +
        @"Recorded\s+at|Repertoire\s+Owner|Licensed\s+to|Translation";
    const string VocalizationToken =
        "(?:o|oh|ooh|oooh|ooooh|a|ah|aah|aaah|uh|uhh|um|mm|mmm|hm|hmm|ha|haha|hey|yeah|yea|ya|yo|woah|whoa|la|na|da|ba|do|du|sha|ay|ayy|eh|ey|woo|wooo|huh|ow)";

    [GeneratedRegex(@"^\s*(?:(?:" + ChineseCredits + "|" + EnglishCredits + @")\s*[:：]|\[(?:verse|chorus|bridge|intro|outro|refrain)[^\]]*\]\s*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Credits();
    [GeneratedRegex(@"\A[\s\p{P}]*" + VocalizationToken + @"(?:[\s\p{P}]+" + VocalizationToken + @")*[\s\p{P}]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Vocalizations();
    public static bool IsVocalization(string text) => Vocalizations().IsMatch(text);
    [GeneratedRegex(@"(?i)暂无|暫無|没有翻译|無翻譯|纯音乐|純音樂|lyrics?\s+(?:unavailable|not available)|translation\s+(?:unavailable|not available)|<html|<!doctype")]
    private static partial Regex Placeholder();
    public static string Hash(string raw)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    public static bool ContainsHan(string text)=>text.Any(c=>c is >= '\u3400' and <= '\u9fff');
    private static bool ContainsKanaOrHangul(string text)=>text.Any(c=>c is
        >= '\u3040' and <= '\u30ff' or >= '\u31f0' and <= '\u31ff' or >= '\uff66' and <= '\uff9f'
        or >= '\u1100' and <= '\u11ff' or >= '\u3130' and <= '\u318f' or >= '\uac00' and <= '\ud7af');
    public static bool IsChinese(string text)
    {
        int han=0,latin=0;
        foreach(char c in text.Normalize(NormalizationForm.FormKC))
        {
            if(c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af')return false;
            if(c is >= '\u3400' and <= '\u9fff')han++;
            else if(char.IsLetter(c))latin++;
        }
        return han>=5 && han>latin*2;
    }
    public static bool IsLyricText(string text)=>!string.IsNullOrWhiteSpace(text) && !Credits().IsMatch(text.Trim()) && text.Any(char.IsLetter);
    public static bool NeedsChineseTranslation(LyricsDocument document,string line)=>NeedsChineseTranslation(line,document.Groups.Any(g=>g.Text.Any(c=>c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af')));
    public static bool NeedsChineseTranslation(string line,bool containsJapaneseOrKorean)
    {
        if(!IsLyricText(line))return false;
        // Han-only Japanese lines still need translation when the original contains kana.
        if(containsJapaneseOrKorean)return true;
        int han=line.Count(c=>c is >= '\u3400' and <= '\u9fff');int other=line.Count(c=>char.IsLetter(c) && c is not (>= '\u3400' and <= '\u9fff'));
        return !(han>=2 && han>other*2);
    }
    public static ChineseTranslation? Align(LyricsDocument local,LyricsDocument original,LyricsDocument translated,string source,string url,
        bool exactSourceTimes=false,double? maximumOriginalTimeDifferenceMs=null,bool allowUntranslatedSourceLines=false)
        => Align(local,original,translated,source,url,out _,exactSourceTimes,maximumOriginalTimeDifferenceMs,allowUntranslatedSourceLines);

    public static ChineseTranslation? Align(LyricsDocument local,LyricsDocument original,LyricsDocument translated,string source,string url,
        out TranslationAlignmentFailure failure,bool exactSourceTimes=false,double? maximumOriginalTimeDifferenceMs=null,bool allowUntranslatedSourceLines=false)
    {
        failure=TranslationAlignmentFailure.InvalidDocument;
        if(local.Instrumental || !local.IsSynced || !original.IsSynced || !translated.IsSynced)return null;
        failure=TranslationAlignmentFailure.Coverage;
        if(Placeholder().IsMatch(translated.Raw))return null;
        var a=local.Groups.Select((g,i)=>(Group:g,Index:i)).Where(x=>IsLyricText(x.Group.Text)).ToArray();
        var b=original.Groups.Where(g=>IsLyricText(g.Text)).ToArray();
        var oBlank=original.Groups.Where(g=>string.IsNullOrWhiteSpace(g.Text)).ToArray();
        var rawTText=translated.Groups.Where(g=>IsLyricText(g.Text)).ToArray();
        var tText=rawTText.Where((_,index)=>!IsDuplicateAtOriginalBlank(index)).ToArray();
        var tBlank=translated.Groups.Where(g=>string.IsNullOrWhiteSpace(g.Text)).ToArray();
        if(a.Length<1 || b.Length<3 || tText.Length<3 || !ContainsHan(string.Join("\n",tText.Select(g=>g.Text))))return null;
        var paired=new string[b.Length];var used=new HashSet<int>();
        int substantiveCount=0,translatedSubstantiveCount=0,hanLineCount=0;
        double sourceTolerance=exactSourceTimes?0:250;
        failure=TranslationAlignmentFailure.Timing;
        for(int i=0;i<b.Length;i++)
        {
            // The provider pair must agree on time before its translation can be mapped
            // onto the local original. Never borrow the other recording's timestamps.
            double time=b[i].TimeMs+original.FileOffsetMs;
            bool vocalization=IsVocalization(b[i].Text);
            if(!vocalization)substantiveCount++;
            var matches=tText.Select((g,j)=>(g,j)).Where(x=>Math.Abs(x.g.TimeMs+translated.FileOffsetMs-time)<=sourceTolerance).ToArray();
            if(matches.Length>1)return null;
            if(matches.Length==0)
            {
                if(!vocalization && !allowUntranslatedSourceLines &&
                    tBlank.Count(g=>Math.Abs(g.TimeMs+translated.FileOffsetMs-time)<=sourceTolerance)!=1)return null;
                paired[i]="";
                continue;
            }
            if(!used.Add(matches[0].j))return null;
            var text=matches[0].g.Text.Trim();
            if(text.Length>4000){failure=TranslationAlignmentFailure.InvalidDocument;return null;}
            bool hasHan=ContainsHan(text);
            if(!hasHan && MatchRules.Normalize(text)!=MatchRules.Normalize(b[i].Text)
                && !(text.Length<=80 && ContainsKanaOrHangul(b[i].Text) && !ContainsKanaOrHangul(text)
                    && text.Any(MatchRules.IsLatinLetter))){failure=TranslationAlignmentFailure.Coverage;return null;}
            paired[i]=text;
            if(hasHan)hanLineCount++;
            if(!vocalization)translatedSubstantiveCount++;
        }
        if(used.Count!=tText.Length)return null;
        failure=TranslationAlignmentFailure.Coverage;
        if(translatedSubstantiveCount<3 || translatedSubstantiveCount*100<substantiveCount*85
            || hanLineCount<3 || hanLineCount*100<tText.Length*70)return null;
        // Providers may break one local multiline group into several timed lines.
        // Only merge complete source groups after every original character agrees;
        // never split a Chinese sentence or transfer the provider's timestamps.
        var lines=new List<TranslationLine>();int position=0;
        foreach(var item in a)
        {
            failure=TranslationAlignmentFailure.Timing;
            if(maximumOriginalTimeDifferenceMs is { } limit && (position<b.Length &&
                Math.Abs(item.Group.TimeMs+local.FileOffsetMs-b[position].TimeMs-original.FileOffsetMs)>limit))return null;
            string expected=MatchRules.Normalize(item.Group.Text),actual="";var translatedLines=new List<string>();
            while(position<b.Length && actual.Length<expected.Length)
            {
                actual+=MatchRules.Normalize(b[position].Text);
                if(paired[position].Length>0)translatedLines.Add(paired[position]);
                position++;
            }
            if(actual!=expected){failure=ContentFailure();return null;}
            if(translatedLines.Count>0)lines.Add(new(item.Index,string.Join(Environment.NewLine,translatedLines)));
        }
        if(position!=b.Length || lines.Count<1){failure=ContentFailure();return null;}
        failure=TranslationAlignmentFailure.None;
        return new(Hash(local.Raw),lines,source,url,"社区译文 · 原文及逐行对应已检查 · 语义未人工逐首校对",DateTimeOffset.UtcNow);

        // Diagnose a missing contiguous block without choosing between repeated occurrences.
        TranslationAlignmentFailure ContentFailure()
        {
            if(a.Length==b.Length)return TranslationAlignmentFailure.Text;
            var left=a.Select(x=>MatchRules.Normalize(x.Group.Text)).ToArray();
            var right=b.Select(x=>MatchRules.Normalize(x.Text)).ToArray();
            int common=Math.Min(left.Length,right.Length),prefix=0,suffix=0;
            while(prefix<common && left[prefix]==right[prefix])prefix++;
            while(suffix<common && left[^(suffix+1)]==right[^(suffix+1)])suffix++;
            if(prefix+suffix>common)return TranslationAlignmentFailure.AmbiguousRepetition;
            if(left.Length>right.Length && (prefix==common || suffix==common))return TranslationAlignmentFailure.TruncatedOriginal;
            return TranslationAlignmentFailure.Text;
        }

        bool IsDuplicateAtOriginalBlank(int index)
        {
            double time=rawTText[index].TimeMs+translated.FileOffsetMs;
            if(!oBlank.Any(g=>Math.Abs(g.TimeMs+original.FileOffsetMs-time)<=10)
                || b.Any(g=>Math.Abs(g.TimeMs+original.FileOffsetMs-time)<=10))return false;

            string text=MatchRules.Normalize(rawTText[index].Text);
            for(int other=0;other<rawTText.Length;other++)
            {
                if(other==index)continue;
                double otherTime=rawTText[other].TimeMs+translated.FileOffsetMs;
                if(Math.Abs(otherTime-time)<=5000 && MatchRules.Normalize(rawTText[other].Text)==text
                    && b.Any(g=>Math.Abs(g.TimeMs+original.FileOffsetMs-otherTime)<=50))return true;
            }
            return false;
        }
    }
}
