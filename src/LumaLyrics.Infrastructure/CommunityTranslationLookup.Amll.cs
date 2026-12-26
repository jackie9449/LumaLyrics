using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed partial class CommunityTranslationLookup
{
    private const string AmllApi = "https://api.amll.dev/v1/lyrics/";
    private static readonly XNamespace Ttml = "http://www.w3.org/ns/ttml";

    private async IAsyncEnumerable<SourcePair> ReadAmllAsync(Track target, Track query,
        HashSet<CommunityTranslationFailureReason> failures,
        [EnumeratorCancellation] CancellationToken token, bool allowMissingTranslation = false)
    {
        string keyword = Uri.EscapeDataString(SearchText(query));
        using var search = await GetAsync(CommunityTranslationSource.Amll,
            $"{AmllApi}search?q={keyword}&pageSize={MaximumCatalogRows}", token).ConfigureAwait(false);
        RequireStatus(search.RootElement, "status", 200);
        var rows = Items(Field(Field(search.RootElement, "data"), "items"));
        var ids = rows.Where(row => Accept(MatchAmllMetadata(target, row) is not null, failures, CommunityTranslationFailureReason.RecordingMismatch))
            .Select(row => Id(row, "id")).Where(id => Accept(long.TryParse(id, NumberStyles.None, Invariant, out long value) && value > 0, failures, CommunityTranslationFailureReason.ParseFailed))
            .Distinct().Take(MaximumLyricCandidates);
        foreach (string id in ids)
        {
            string url = $"{AmllApi}get?id={id}";
            JsonDocument details;
            try { details = await GetAsync(CommunityTranslationSource.Amll, url, token).ConfigureAwait(false); }
            catch (LyricsProviderException error) when (error.StatusCode == 404) { failures.Add(CommunityTranslationFailureReason.SourceUnavailable); continue; }
            using (details)
            {
                RequireStatus(details.RootElement, "status", 200);
                var record = Field(details.RootElement, "data");
                if (Id(record, "id") != id || MatchAmllMetadata(target, record) is not { } recording)
                {
                    failures.Add(CommunityTranslationFailureReason.RecordingMismatch);
                    continue;
                }
                SourcePair? pair;
                try { pair = ReadAmllPair(recording, id, url, String(record, "lyrics"), target.DurationMs, allowMissingTranslation); }
                catch (XmlException) { pair = null; }
                if (pair is not null) yield return pair;
                else failures.Add(CommunityTranslationFailureReason.ParseFailed);
            }
        }
    }

    private static Track? MatchAmllMetadata(Track target, JsonElement row)
    {
        // The TTML body duration can end at the final lyric. It is not an audio duration.
        var albums = AmllNames(row, "albumNames");
        string? album = albums.FirstOrDefault(value => MatchRules.CatalogAlbumMatches(target.Album, value));
        if (album is null) return null;
        var artists = AmllNames(row, "artistNames");
        foreach (string title in AmllNames(row, "musicNames"))
        {
            if (!CatalogRecordingMatch.SameName(target.Title, title)) continue;
            foreach (string artist in artists.Prepend(string.Join("、", artists)))
            {
                if (!MatchRules.ArtistCreditsCover(target.Artist, artist, 0)) continue;
                var source = new Track(title, artist, album, null);
                if (MatchRules.SameRecordingVersion(target, source)) return source;
            }
        }
        return null;
    }

    private static string[] AmllNames(JsonElement row, string field) => Items(Field(row, field))
        .Where(value => value.ValueKind == JsonValueKind.String)
        .Select(value => value.GetString()!.Trim()).Where(value => value.Length > 0).Take(12).ToArray();

    private static SourcePair? ReadAmllPair(Track track, string id, string url, string raw, double? recordingDuration,
        bool allowMissingTranslation = false)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        using var reader = XmlReader.Create(new StringReader(raw), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumDocumentSize
        });
        var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
        var body = root?.Element(Ttml + "body");
        if (root?.Name != Ttml + "tt" || body is null ||
            root.Attributes().Any(a => a.Name.LocalName == "timeBase" && a.Value != "media") ||
            body.DescendantsAndSelf().Any(e => (string?)e.Attribute("timeContainer") == "seq")) return null;

        var sidecar = root.Element(Ttml + "head")?.Descendants()
            .Where(e => e.Name.LocalName == "translation" && e.Parent?.Name.LocalName == "translations")
            .SelectMany(e => e.Elements().Where(t => t.Name.LocalName == "text" && t.Attribute("for") is not null)
                .Select(t => (Key: t.Attribute("for")!.Value, Language: (string?)e.Attribute(XNamespace.Xml + "lang"), Text: t.Value.Trim())))
            .ToLookup(line => line.Key);
        var rows = new List<SourceRow>();
        foreach (var paragraph in body.Descendants(Ttml + "p"))
        {
            if (rows.Count == 2000 || paragraph.Ancestors(Ttml + "p").Any() ||
                !TryAmllTime((string?)paragraph.Attribute("begin"), out double time) ||
                recordingDuration is > 0 && time > recordingDuration.Value + 1000) return null;
            string original = string.Concat(paragraph.DescendantNodes().OfType<XText>()
                .Where(node => !node.Ancestors().TakeWhile(e => e != paragraph).Any(IsAmllAuxiliary))
                .Select(node => node.Value)).Trim();
            if (original.Length == 0) continue;

            var choices = paragraph.Descendants().Where(e => AmllRole(e) == "x-translation" &&
                    !e.Ancestors().TakeWhile(parent => parent != paragraph).Any(IsAmllAuxiliary))
                .Select(e => (Language: (string?)e.Attribute(XNamespace.Xml + "lang"), Text: e.Value.Trim()));
            string? key = paragraph.Attributes().FirstOrDefault(a => a.Name.LocalName == "key")?.Value;
            if (sidecar is not null && key is not null)
                choices = choices.Concat(sidecar[key].Select(line => (line.Language, line.Text)));
            string translation = choices.Where(choice => choice.Text.Length > 0 && ChineseLanguageRank(choice.Language, choice.Text) >= 0)
                .OrderBy(choice => ChineseLanguageRank(choice.Language, choice.Text))
                .Select(choice => choice.Text).FirstOrDefault() ?? "";
            if (original.Length > 4000 || translation.Length > 4000) return null;
            rows.Add(new(time, original, translation));
        }
        return FromRows(track, id, url, rows, allowMissingTranslation: allowMissingTranslation);
    }

    private static string? AmllRole(XElement element) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == "role")?.Value;

    private static bool IsAmllAuxiliary(XElement element) =>
        AmllRole(element) is "x-translation" or "x-roman" or "x-transliteration" or "x-bg" ||
        element.Attributes().Any(a => a.Name.LocalName == "ruby" && a.Value == "text");

    private static int ChineseLanguageRank(string? language, string text)
    {
        if (string.IsNullOrWhiteSpace(language))
            return TranslationAlignment.ContainsHan(text) &&
                !text.Any(c => c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af') ? 2 : -1;
        string tag = language.ToLowerInvariant();
        if (tag is "zh" or "cmn" or "yue" || tag.StartsWith("zh-", StringComparison.Ordinal))
        {
            if (tag.Contains("-latn", StringComparison.Ordinal)) return -1;
            return tag is "zh-cn" or "zh-sg" || tag.StartsWith("zh-hans", StringComparison.Ordinal) ? 0 : 1;
        }
        return -1;
    }

    private static bool TryAmllTime(string? value, out double milliseconds)
    {
        milliseconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.EndsWith("ms", StringComparison.Ordinal))
            return double.TryParse(value[..^2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out milliseconds) &&
                milliseconds is >= 0 and <= 86_400_000;
        var parts = value.TrimEnd('s').Split(':');
        if (parts.Length > 3) return false;
        double seconds = 0;
        for (int index = 0; index < parts.Length; index++)
        {
            bool last = index == parts.Length - 1;
            if (!double.TryParse(parts[index], last ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                CultureInfo.InvariantCulture, out double part) || index > 0 && part >= 60) return false;
            seconds = seconds * 60 + part;
        }
        milliseconds = Math.Round(seconds * 1000);
        return milliseconds is >= 0 and <= 86_400_000;
    }
}
