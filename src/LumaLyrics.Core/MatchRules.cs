using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace LumaLyrics.Core;
public static partial class MatchRules
{
    enum NameMatch { None, Exact, JapaneseReading }

    const RegexOptions LabelOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string RemasterLabel = @"(?:[0-9]{4}\s+)?remaster(?:ed)?";
    const string AlbumEditionLabel = RemasterLabel
        + @"|[0-9]+(?:st|nd|rd|th)\s+anniversary(?:\s*/\s*deluxe)?|bonus\s+track\s+(?:edition|version)|deluxe(?:\s+(?:edition|version))?|(?:special|expanded)\s+edition|super\s+deluxe(?:\s+edition)?";
    const string TitleRemasterLabel = "(?:" + RemasterLabel + "|リマスター|rimasutā|rimasuta)";
    const string FeatureMarker = @"(?:feat(?:uring)?|ft)(?:\.\s*|\s+)";
    const string BracketedFeatureMarker = @"(?:" + FeatureMarker + @"|(?:feat|ft)(?=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]))";
    const string OutsideCreditNote = @"(?![^()\[\]]*[)\]])";
    const string LatinBackingTrackLabel = @"instrumental|off[\s–—-]*vocal|karaoke|without[\s-]+vocal|no[\s-]+vocal|minus[\s-]+one|inst\.?";
    const string ChineseBackingTrackLabel = @"伴奏|纯音乐|純音樂";
    const string JapaneseBackingTrackLabel = @"インストゥルメンタル|インスト|カラオケ|オフボーカル";
    internal const string BackingTrackLabel = LatinBackingTrackLabel + "|" + ChineseBackingTrackLabel + "|" + JapaneseBackingTrackLabel;
    const string AdditionalRecordingLabel = @"radio[\s-]+edit|extended|demo|unplugged";
    const string BracketedLiveLabel = @"live(?:\s+at\s+(?<venue>[^()（）\[\]［］]+))?|ライヴ|ライブ";
    const string BenignVersionLabel = @"(?:album|film|single|soundtrack|original|studio|cast)\s+version";
    const string BenignEditionLabel = BenignVersionLabel + @"|main\s+title";

    [GeneratedRegex(@"[\p{P}\p{Z}\s]+")]
    private static partial Regex Punctuation();
    [GeneratedRegex(@"\b(?:live|remix|acoustic|rerecord(?:ed)?|" + LatinBackingTrackLabel + "|" + ChineseBackingTrackLabel + @")(?!\w)|现场|現場|伴奏|重录|重錄", LabelOptions)]
    private static partial Regex Version();
    [GeneratedRegex(@"(?:[(\[【]|\s+[-–—])\s*(?:[0-9]{4}\s+)?(" + AdditionalRecordingLabel + @")\b", LabelOptions)]
    private static partial Regex RecordingAnnotation();
    [GeneratedRegex(@"(?:\b" + FeatureMarker + @"|\s*[,&;/、×✕]\s*)" + OutsideCreditNote, LabelOptions)]
    public static partial Regex ArtistSeparator();
    [GeneratedRegex(@"[(\[]\s*" + BracketedFeatureMarker + @"(?<guests>[^()\[\]]+)[)\]]", LabelOptions)]
    private static partial Regex BracketedArtistCredit();
    [GeneratedRegex(@"(?:^|[(\[【\s–—-])\s*(ライブ|ライヴ|raibu|リミックス|rimikkusu|アコースティック|akōsutikku|akosutikku|insutorumentaru|" + JapaneseBackingTrackLabel + @")(?=\s|[)\]】]|$)", LabelOptions)]
    private static partial Regex JapaneseVersion();
    [GeneratedRegex(@"\s+[-–—]\s*(EP|Single)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseSuffix();
    [GeneratedRegex(@"(?:\(\s*(?:" + AlbumEditionLabel + @")\s*\)|\[\s*(?:" + AlbumEditionLabel + @")\s*\])\s*\z", LabelOptions)]
    private static partial Regex AlbumEditionSuffix();
    [GeneratedRegex(@"(?:\(\s*" + TitleRemasterLabel + @"\s*\)|\[\s*" + TitleRemasterLabel + @"\s*\]|\s+[-–—]\s*" + TitleRemasterLabel + @")\s*\z", LabelOptions)]
    private static partial Regex TitleRemasterSuffix();
    [GeneratedRegex(@"(?:[(（]\s*(?:" + BracketedLiveLabel + @")\s*[)）]|[\[［]\s*(?:" + BracketedLiveLabel + @")\s*[\]］]|\s+[-–—]\s*live)\s*\z", LabelOptions)]
    private static partial Regex LiveTitleSuffix();
    [GeneratedRegex(@"(?:\s*[,，/]\s*|\s+)(?<year>(?:19|20)[0-9]{2})\s*\z")]
    private static partial Regex LiveVenueYear();
    [GeneratedRegex(@"(?:\(\s*(?:" + BenignEditionLabel + @")\s*\)|\[\s*(?:" + BenignEditionLabel + @")\s*\]|\s+[-–—]\s*" + BenignVersionLabel + @")\s*\z", LabelOptions)]
    private static partial Regex BenignEditionTitleSuffix();
    [GeneratedRegex(@"^(?<title>.+?)\s*\(\s*(?:extrait\s+de|from)\s+(?<album>(?:[^()]|\([^()]*\))+)\)\s*\z", LabelOptions)]
    private static partial Regex AlbumExtractTitle();
    [GeneratedRegex(@"\A(?<left>[^()\[\]]+)\((?<right>[^()\[\]]+)\)\z")]
    private static partial Regex BilingualBrackets();
    [GeneratedRegex(@"\s+[-–—]\s+|\s*/\s*")]
    private static partial Regex BilingualSeparator();
    [GeneratedRegex(@"\s+")]
    private static partial Regex TitleWhitespace();
    [GeneratedRegex(@"\b(?:live|remix|acoustic|" + BackingTrackLabel + "|" + AdditionalRecordingLabel + @"|version|remaster(?:ed)?|edition|main\s+title)(?!\w)|\bver\.", LabelOptions)]
    private static partial Regex BilingualVersionLabel();
    [GeneratedRegex(@"\b(?:feat(?:uring)?|ft)\b", LabelOptions)]
    private static partial Regex ArtistCreditMarker();
    [GeneratedRegex(@"\A(?<label>[A-H])\.\s+(?<name>.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PartLabel();

    // Personal databases use this normalization for persisted track fingerprints.
    internal static string NormalizeTrackKey(string value)
        => Punctuation().Replace(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), "");

    public static string Normalize(string value)
    {
        string text = ChineseScript.FoldTraditional(value.Normalize(NormalizationForm.FormKC));
        if (!Ascii.IsValid(text) && text.Any(IsLatinLetter))
        {
            var folded = new StringBuilder(text.Length);
            bool latinBase = false;
            foreach (char ch in text.Normalize(NormalizationForm.FormD))
            {
                if (char.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                {
                    if (latinBase) continue;
                }
                else
                {
                    latinBase = IsLatinLetter(ch);
                }
                folded.Append(ch);
            }
            text = folded.ToString().Normalize(NormalizationForm.FormC);
        }
        return Punctuation().Replace(text.ToLowerInvariant(), "");
    }

    public static bool IsLatinLetter(char ch) => char.IsAsciiLetter(ch) || char.IsLetter(ch)
        && ch is >= '\u00c0' and <= '\u02af' or >= '\u1d00' and <= '\u1d25' or >= '\u1e00' and <= '\u1eff'
            or >= '\u2c60' and <= '\u2c7f' or >= '\ua720' and <= '\ua7ff' or >= '\uab30' and <= '\uab64';

    static string Versions(string value)
    {
        value=value.Normalize(NormalizationForm.FormKC);
        var labels=Version().Matches(value).Select(m=>Normalize(m.Value)).Select(label=>label=="inst"?"instrumental":label)
            .Concat(RecordingAnnotation().Matches(value).Select(m=>Normalize(m.Groups[1].Value)))
            .Concat(JapaneseVersion().Matches(value).Select(m=>m.Groups[1].Value.ToLowerInvariant() switch
        {
            "ライブ" or "ライヴ" or "raibu"=>"live",
            "リミックス" or "rimikkusu"=>"remix",
            "アコースティック" or "akōsutikku" or "akosutikku"=>"acoustic",
            "インストゥルメンタル" or "インスト" or "insutorumentaru"=>"instrumental",
            "カラオケ"=>"karaoke",
            "オフボーカル"=>"offvocal",
            var label=>label
        }));
        return string.Join("|",labels.Distinct().Order());
    }
    static string StripAlbumEdition(string album)
    {
        while (AlbumEditionSuffix().Match(album) is { Success: true } edition)
        {
            string name = album[..edition.Index].TrimEnd();
            if (Normalize(name).Length == 0)
                break;
            album = name;
        }
        return album;
    }

    static (string Name, string Release) ReadAlbum(string album)
    {
        string name = StripAlbumEdition(album);
        var suffix = ReleaseSuffix().Match(name);
        return suffix.Success ? (StripAlbumEdition(name[..suffix.Index]), suffix.Groups[1].Value) : (name, "");
    }

    static NameMatch CompareNames(string left, string right)
        => CatalogRecordingMatch.SameName(left, right) ? NameMatch.Exact
            : JapaneseKana.SameReading(left, right) ? NameMatch.JapaneseReading : NameMatch.None;

    static NameMatch CompareTitlesWithoutSuffix(string left, string right, Regex suffix)
    {
        string leftBase = suffix.Replace(left, "");
        string rightBase = suffix.Replace(right, "");
        return leftBase != left || rightBase != right ? CompareNames(leftBase, rightBase) : NameMatch.None;
    }

    static NameMatch CompareAlbums(string left, string right, bool allowReading = true)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return NameMatch.None;

        var (first, firstRelease) = ReadAlbum(left);
        var (second, secondRelease) = ReadAlbum(right);
        if (firstRelease.Length > 0 && secondRelease.Length > 0
            && !firstRelease.Equals(secondRelease, StringComparison.OrdinalIgnoreCase))
            return NameMatch.None;

        bool stripped = first != left || second != right;
        if (CatalogRecordingMatch.SameName(left, right) || (stripped && CatalogRecordingMatch.SameName(first, second)))
            return NameMatch.Exact;
        return allowReading && (JapaneseKana.SameReading(left, right) || (stripped && JapaneseKana.SameReading(first, second)))
            ? NameMatch.JapaneseReading : NameMatch.None;
    }

    public static bool AlbumMatches(string left, string right) => CompareAlbums(left, right) != NameMatch.None;

    public static bool CatalogAlbumMatches(string left, string right) => CompareAlbums(left, right, allowReading: false) == NameMatch.Exact;

    static bool SameMultipartTitle(string left, string right)
        => ReadMultipartTitle(left) is { } first && ReadMultipartTitle(right) is { } second
            && first.Labelled != second.Labelled && first.Name == second.Name
            && first.Parts.SequenceEqual(second.Parts, StringComparer.Ordinal);

    static (string Name, string[] Parts, bool Labelled)? ReadMultipartTitle(string title)
    {
        title = title.Normalize(NormalizationForm.FormKC);
        int separator = title.IndexOf(':');
        if (separator <= 0) return null;
        string name = Normalize(title[..separator]);
        var parts = title[(separator + 1)..].Split([',', '/'], StringSplitOptions.TrimEntries);
        if (name.Length == 0 || parts.Length is < 2 or > 8) return null;

        bool labelled = PartLabel().IsMatch(parts[0]);
        for (int i = 0; i < parts.Length; i++)
        {
            var annotation = PartLabel().Match(parts[i]);
            if (annotation.Success != labelled || labelled && annotation.Groups["label"].Value[0] != 'A' + i) return null;
            parts[i] = Normalize(labelled ? annotation.Groups["name"].Value : parts[i]);
            if (parts[i].Length == 0) return null;
        }
        return (name, parts, labelled);
    }

    static NameMatch CompareAlbumExtractTitle(Track annotated, Track other, bool sameAlbumAndCloseDuration)
    {
        var extract = AlbumExtractTitle().Match(annotated.Title);
        if (!extract.Success)
            return NameMatch.None;

        var titleMatch = CompareNames(extract.Groups["title"].Value, other.Title);
        if (titleMatch == NameMatch.None)
            return NameMatch.None;

        string subtitle = extract.Groups["album"].Value.Trim();
        if (subtitle.Length >= 2 && subtitle[0] is '\'' or '"' && subtitle[0] == subtitle[^1])
            subtitle = subtitle[1..^1].Trim();
        if (Normalize(subtitle).Length == 0)
            return NameMatch.None;

        return sameAlbumAndCloseDuration || CatalogAlbumMatches(subtitle, annotated.Album) || CatalogAlbumMatches(subtitle, other.Album)
            ? titleMatch : NameMatch.None;
    }

    static string RecordingVersions(Track track) => Versions(track.Title + " " + track.Album);

    public static bool SameRecordingVersion(Track left, Track right)
        => RecordingVersions(left) == RecordingVersions(right) && !HasConflictingLiveAnnotations(left, right);

    [GeneratedRegex(@"\b(?:chinese|mandarin|cantonese|japanese|korean|english|spanish|french|thai)\s+ver(?:sion|\.)?(?!\w)"
        + @"|中文版|国语版|國語版|粤语版|粵語版|日语版|日語版|日文版|韩语版|韓語版|韩文版|英文版|英语版|英語版|日本語\s*(?:version|ver\.?|バージョン)"
        + @"|\b(?:tv\s+size|short\s+ver(?:sion|\.)?|full\s+ver(?:sion|\.)?)(?!\w)"
        + @"|不插电|不插電|钢琴版|鋼琴版|木吉他版|吉他版|交响版|交響版|合唱版|独唱版|獨唱版|演唱会|演唱會|改编版|改編版|dj\s*版", LabelOptions)]
    private static partial Regex StrictVersionLabel();

    public static bool SameStrictRecordingVersion(Track left, Track right)
    {
        return SameRecordingVersion(left, right) && Labels(left).SetEquals(Labels(right));

        static HashSet<string> Labels(Track track) => StrictVersionLabel()
            .Matches((track.Title + " " + track.Album).Normalize(NormalizationForm.FormKC))
            .Select(match => Normalize(match.Value)).ToHashSet(StringComparer.Ordinal);
    }

    internal static bool HasConflictingLiveAnnotations(Track left, Track right)
        => ConflictingLiveVenues(left.Title, right.Title) || ConflictingLiveVenues(left.Album, right.Album);

    static bool ConflictingLiveVenues(string left, string right)
    {
        if (left == right) return false;
        var first = LiveTitleSuffix().Match(left).Groups["venue"];
        var second = LiveTitleSuffix().Match(right).Groups["venue"];
        if (!first.Success || !second.Success) return false;

        var firstYear = LiveVenueYear().Match(first.Value);
        var secondYear = LiveVenueYear().Match(second.Value);
        string firstVenue = Normalize(firstYear.Success ? first.Value[..firstYear.Index] : first.Value);
        string secondVenue = Normalize(secondYear.Success ? second.Value[..secondYear.Index] : second.Value);
        return firstVenue.Length > 0 && secondVenue.Length > 0 && (firstVenue != secondVenue
            || firstYear.Success && secondYear.Success && firstYear.Groups["year"].Value != secondYear.Groups["year"].Value);
    }

    public static (string Native, string Latin)? SplitBilingualTitle(string title, bool allowWhitespace = false)
    {
        static bool HasNativeLetters(string value) => TranslationAlignment.ContainsHan(value) || JapaneseKana.HasKana(value)
            || value.Any(ch => ch is >= '\uf900' and <= '\ufaff');

        static (string Native, string Latin)? Split(string left, string right, bool whitespaceOnly = false)
        {
            left = left.Trim();
            right = right.Trim();
            if (!HasNativeLetters(left)) (left, right) = (right, left);
            if (!HasNativeLetters(left) || HasNativeLetters(right) || !right.Any(IsLatinLetter)
                || whitespaceOnly && left.Any(IsLatinLetter)
                || BilingualVersionLabel().IsMatch(left) || BilingualVersionLabel().IsMatch(right)
                || Versions(" " + left).Length > 0 || Versions(" " + right).Length > 0
                || ArtistCreditMarker().IsMatch(right)) return null;
            return (left, right);
        }

        title = title.Normalize(NormalizationForm.FormKC).Trim();
        if (!HasNativeLetters(title) || !title.Any(IsLatinLetter) || BracketedTitleCredit().IsMatch(title)) return null;
        var brackets = BilingualBrackets().Match(title);
        if (brackets.Success) return Split(brackets.Groups["left"].Value, brackets.Groups["right"].Value);
        if (title.IndexOfAny(['(', ')', '[', ']', '【', '】']) >= 0) return null;
        var separated = BilingualSeparator().Split(title);
        if (separated.Length == 2) return Split(separated[0], separated[1]);
        if (!allowWhitespace || separated.Length != 1) return null;

        (string Native, string Latin)? found = null;
        foreach (Match space in TitleWhitespace().Matches(title))
        {
            if (Split(title[..space.Index], title[(space.Index + space.Length)..], whitespaceOnly: true) is not { } pair)
                continue;
            if (found is not null) return null;
            found = pair;
        }
        return found;
    }

    static NameMatch CompareBilingualTitle(string bilingual, string other)
    {
        if (SplitBilingualTitle(bilingual, allowWhitespace: true) is not { } pair) return NameMatch.None;
        var native = CompareNames(pair.Native, other);
        var latin = CompareNames(pair.Latin, other);
        if (native == NameMatch.Exact || latin == NameMatch.Exact) return NameMatch.Exact;
        return native != NameMatch.None ? native : latin;
    }

    static bool ReversedArtistMatches(string left, string right)
    {
        left = left.Normalize(NormalizationForm.FormKC);
        right = right.Normalize(NormalizationForm.FormKC);
        if (left.Contains(',')) (left, right) = (right, left);
        if (left.Contains(',') || !right.Contains(',') || ArtistCreditMarker().IsMatch(left) || ArtistCreditMarker().IsMatch(right))
            return false;
        var forward = TitleWhitespace().Split(left.Trim());
        var reversed = right.Split(',', StringSplitOptions.TrimEntries);
        return forward.Length == 2 && reversed.Length == 2 && forward.All(IsLatinWord) && reversed.All(IsLatinWord)
            && CatalogRecordingMatch.SameName(forward[0], reversed[1]) && CatalogRecordingMatch.SameName(forward[1], reversed[0]);

        static bool IsLatinWord(string word) => word.Length > 0 && word.All(IsLatinLetter);
    }

    static bool ArtistReadingMatches(string left,string right)
        =>(JapaneseKana.HasKana(left) || JapaneseKana.HasKana(right)) && ArtistCreditsCover(left,right,0);

    public static string[] SplitArtistCredits(string value) => SplitArtistCredits(value, ArtistSeparator());

    static string[] SplitArtistCredits(string value, Regex separator)
    {
        var featured = new List<string>();
        string main = BracketedArtistCredit().Replace(value.Normalize(NormalizationForm.FormKC), credit =>
        {
            featured.Add(credit.Groups["guests"].Value);
            return " ";
        });
        return featured.Prepend(main).SelectMany(group => separator.Split(group))
            .Select(name => name.Trim()).Where(name => name.Length > 0).ToArray();
    }

    public static bool ArtistCreditsCover(string expected,string actual,int maximumAdditional)
    {
        if(JapaneseKana.SameReading(expected,actual))return true;
        var first=CreditKeys(SplitArtistCredits(expected));
        var remaining=CreditKeys(SplitArtistCredits(actual));
        if(first.Count==0 || first.Count>remaining.Count || remaining.Count-first.Count>maximumAdditional)return false;
        var readings=new List<string>();
        foreach(string artist in first)
        {
            if(!remaining.Remove(artist))readings.Add(artist);
        }
        foreach(string artist in readings)
        {
            var matches=remaining.Where(name=>JapaneseKana.SameReading(artist,name)).Take(2).ToArray();
            if(matches.Length!=1)return false;
            remaining.Remove(matches[0]);
        }
        return true;
    }
    public static ScoredCandidate Score(Track track, LyricsCandidate c)
    {
        Track source = c.Track;
        if(c.ProviderName=="QqMusic" && c.VerifiedQqJson is {} proof && proof!=c.RawJson)
            return new(c,0,false,"发行曲目凭证未通过核验");
        if (HasConflictingLiveAnnotations(track, source)) return new(c, 0, false, "录音版本不同");
        if(c.CatalogMatch?.Confirms(track,c)==true)
        {
            double seconds=Math.Abs(track.DurationMs!.Value-c.Track.DurationMs!.Value)/1000;
            return new(c,1,true,$"发行曲目已核对 · 时长差 {seconds:0.0} 秒");
        }
        if(c.CatalogMatch is not null && c.ProviderName=="QqMusic")
            return new(c,0,false,"发行曲目凭证未通过核验");
        var titleMatch = CompareNames(track.Title, source.Title);
        bool directTitleExact = titleMatch == NameMatch.Exact;
        var albumMatch = CompareAlbums(track.Album, source.Album);
        double? delta = track.DurationMs.HasValue && source.DurationMs.HasValue
            ? Math.Abs(track.DurationMs.Value - source.DurationMs.Value) : null;

        if (titleMatch == NameMatch.None)
        {
            var creditedTrack = WithTitleCredit(track);
            var creditedSource = WithTitleCredit(source);
            if (creditedTrack != track || creditedSource != source)
            {
                titleMatch = CompareNames(creditedTrack.Title, creditedSource.Title);
                if (titleMatch != NameMatch.None)
                {
                    track = creditedTrack;
                    source = creditedSource;
                }
            }
        }
        if (titleMatch == NameMatch.None)
            titleMatch = CompareTitlesWithoutSuffix(track.Title, source.Title, TitleRemasterSuffix());
        if (titleMatch == NameMatch.None)
        {
            bool sameAlbumAndCloseDuration = albumMatch != NameMatch.None && delta <= 2000;
            titleMatch = CompareAlbumExtractTitle(track, source, sameAlbumAndCloseDuration);
            if (titleMatch == NameMatch.None)
                titleMatch = CompareAlbumExtractTitle(source, track, sameAlbumAndCloseDuration);
        }

        string trackVersions = RecordingVersions(track);
        bool differentVersion = trackVersions != RecordingVersions(source);
        bool sameCatalogAlbum = albumMatch == NameMatch.Exact;
        bool closeDuration = track.DurationMs is > 0 && source.DurationMs is > 0 && delta <= 2000;
        bool artistExact = !string.IsNullOrWhiteSpace(track.Artist) && (Normalize(track.Artist) == Normalize(source.Artist)
            || CreditKeys(SplitArtistCredits(track.Artist)).SetEquals(CreditKeys(SplitArtistCredits(source.Artist))));
        artistExact = artistExact || sameCatalogAlbum && closeDuration && !differentVersion && ReversedArtistMatches(track.Artist, source.Artist);
        bool artistReading = !artistExact && ArtistReadingMatches(track.Artist, source.Artist);
        if (titleMatch == NameMatch.None && !differentVersion && artistExact && delta is <= 1000
            && track.DurationMs is > 0 && source.DurationMs is > 0 && CatalogRecordingMatch.SameName(track.Album, source.Album)
            && SameMultipartTitle(track.Title, source.Title)) titleMatch = NameMatch.Exact;
        if (titleMatch == NameMatch.None && !differentVersion && closeDuration && albumMatch != NameMatch.None
            && trackVersions.Split('|').Contains("live"))
            titleMatch = CompareTitlesWithoutSuffix(track.Title, source.Title, LiveTitleSuffix());
        if (titleMatch == NameMatch.None && !differentVersion && closeDuration && (albumMatch != NameMatch.None || artistExact || artistReading))
            titleMatch = CompareTitlesWithoutSuffix(track.Title, source.Title, BenignEditionTitleSuffix());
        if (titleMatch == NameMatch.None && !differentVersion && closeDuration && (sameCatalogAlbum || artistExact || artistReading))
        {
            titleMatch = CompareBilingualTitle(track.Title, source.Title);
            if (titleMatch == NameMatch.None) titleMatch = CompareBilingualTitle(source.Title, track.Title);
        }
        bool titleReading = titleMatch == NameMatch.JapaneseReading;
        bool albumReading = albumMatch == NameMatch.JapaneseReading;
        bool title = titleMatch != NameMatch.None;
        bool sameArtist = artistExact || artistReading;
        var (credits, sameRelease) = title && !sameArtist ? CompareCollaborativeCredits(track, source) : default;
        bool corroboratedCredits = sameRelease && CatalogRecordingMatch.PlausibleDuration(track.DurationMs, source.DurationMs);
        bool album = albumMatch != NameMatch.None || corroboratedCredits;
        bool partialCredits = corroboratedCredits && credits == CreditMatch.Partial;
        bool castCredit = !sameArtist && !corroboratedCredits && directTitleExact
            && CatalogRecordingMatch.SameName(track.Album, source.Album) && MatchesOriginalCastEnsemble(track, source.Artist);
        bool verifiedCast = castCredit && track.DurationMs is > 0 && source.DurationMs is > 0 && delta <= 2000;
        double artistWeight = sameArtist || (corroboratedCredits && credits == CreditMatch.Equivalent) ? .30
            : partialCredits ? .22 : verifiedCast ? .20 : 0;
        double score = (title ? .4 : 0) + artistWeight + (delta <= 2000 ? .2 : delta <= 5000 ? .1 : 0) + (album ? .1 : 0);
        bool readingIdentity = titleReading || artistReading;
        bool needsReadingEvidence = readingIdentity && (!album || delta > 2000);
        bool eligible = title && artistWeight > 0 && !differentVersion && delta <= 5000 && !needsReadingEvidence
            && !((partialCredits || verifiedCast) && c.Instrumental);
        bool usesReading = readingIdentity || albumReading;
        string reason = !title ? "歌名不匹配"
            : !sameArtist && credits == CreditMatch.None && !castCredit ? "歌手信息不匹配"
            : differentVersion ? "录音版本不同"
            : delta is null ? "时长未知，请确认"
            : delta > 5000 ? "时长差超过 5 秒"
            : castCredit && !verifiedCast ? "原版卡司署名相符，但时长不足以确认录音"
            : !sameArtist && !corroboratedCredits && !verifiedCast ? "合作署名有重合，但专辑或时长不足以确认录音"
            : verifiedCast && c.Instrumental ? "原版卡司集体署名相符，纯音乐标记需手动确认"
            : partialCredits && c.Instrumental ? "部分歌手署名相符，纯音乐标记需手动确认"
            : needsReadingEvidence ? "假名读法相符，但专辑或时长不足以确认录音"
            : usesReading ? $"日文读法相符 · 时长差 {delta / 1000:0.0} 秒"
            : partialCredits ? $"合作歌手署名部分相符 · 时长差 {delta / 1000:0.0} 秒"
            : corroboratedCredits ? $"合作歌手署名相符 · 时长差 {delta / 1000:0.0} 秒"
            : verifiedCast ? $"原版卡司署名与发行版相符 · 时长差 {delta / 1000:0.0} 秒"
            : $"时长差 {delta / 1000:0.0} 秒";
        return new(c, score, eligible, reason) { UsesJapaneseReading = usesReading };
    }
    public static LyricsCandidate? AutoSelect(Track track, IReadOnlyList<LyricsCandidate> candidates)
    {
        var ranked = candidates.Select(c => Score(track, c)).OrderByDescending(x => x.Score).ThenBy(x=>x.UsesJapaneseReading).ToArray();
        return ranked.Length > 0 && ranked[0].Eligible && ranked[0].Score >= .9 && (ranked.Length == 1 || ranked[0].Score - ranked[1].Score >= .08) ? ranked[0].Candidate : null;
    }
}
