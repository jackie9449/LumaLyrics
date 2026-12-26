using System.Net;
using System.Text;
using System.Text.Json;
using LumaLyrics.Android;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class PairedLyricsCommitTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("luma-pair-");
    static readonly Track Song = new("Own song", "Own artist", "Own album", 10000);
    const string Original = "[00:01]We sail home\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Local = "[00:01]We sail away\n[00:04]Across the quiet bay\n[00:08]The stars will guide us";
    const string Chinese = "[00:01]我们驶向家乡\n[00:04]穿过宁静海湾\n[00:08]星光为我们引路";
    readonly LyricsRepository lyrics;
    readonly TranslationRepository translations;
    readonly PairedOriginalSnapshot snapshot;
    static LyricsDocument Parse(string raw) => new LrcParser().Parse(raw);
    static ChineseTranslation Text(string original = Original) =>
        TranslationAlignment.Align(Parse(original), Parse(original), Parse(Chinese), "fixture", "https://example.org/own")!;
    static readonly TranslationCandidate Candidate = new(42, Song, Original, Chinese, "https://example.org/own");

    public PairedLyricsCommitTests()
    {
        lyrics = new(Path.Combine(root.FullName, "lyrics.db"));
        translations = new(root.FullName);
        snapshot = PairedOriginalSnapshot.Capture(lyrics.Save(Song, Local, "own automatic", false));
    }

    bool Save(string? oldRevision = null, string? newRevision = null, PairedOriginalSnapshot? expected = null,
        ChineseTranslation? translation = null, CancellationToken token = default) =>
        translations.SaveManualPair(Song, expected ?? snapshot, oldRevision, Original, "QQ 音乐 #42",
            CommunityOriginal.Create(CommunityTranslationSource.QqMusic, "42", Song, Original),
            translation ?? Text(), newRevision, token);

    object? Sql(string file, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(root.FullName, file), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public void PlatformMachineUpgradesOnlyWhenAutomatic()
    {
        var machine = Text() with { PlatformMachine = true };
        Assert.True(translations.SaveMissing(Song, machine));
        Assert.True(OfflineTranslationWorkflow.IsMachine(translations.Find(Song, Parse(Original))!));
        Assert.False(translations.SaveMissing(Song, machine));
        Assert.True(translations.SaveMissing(Song, Text()));
        Assert.False(translations.SaveMissing(Song, machine));
        translations.Save(Song, machine);
        var current = translations.FindActive(Song, Parse(Original))!;
        Assert.False(current.Record.Translation.PlatformMachine);
        Assert.True(translations.SaveManualSelection(Song, Parse(Original), machine, current.Revision));
        Assert.False(translations.SaveMissing(Song, Text()));
        var saved = translations.FindActive(Song, Parse(Original))!.Record;
        Assert.True(saved.Manual && saved.Translation.PlatformMachine);
        Assert.Contains(translations.ReadHistory(Song, machine.SourceHash), row => JsonSerializer.Serialize(row).Contains("PlatformMachine"));
        TranslationRepository.CheckDatabase(Path.Combine(root.FullName, "translations.db"));
    }

    [Theory]
    [InlineData(CommunityTranslationSource.Kugou)]
    [InlineData(CommunityTranslationSource.Amll)]
    public void StructuredProvidersKeepOnlyCheckedRecordingEvidence(CommunityTranslationSource provider)
    {
        var recording = provider == CommunityTranslationSource.Amll ? Song with { DurationMs = null } : Song;
        string evidence = CommunityOriginal.Create(provider, "42", recording, Original, Song.DurationMs);
        Assert.False(translations.SaveManualPair(Song, snapshot, null, Original, "Test", evidence,
            Text() with { SourceUrl = "https://example.org/?accesskey=fixture" }, null, default));
        Assert.True(translations.SaveManualPair(Song, snapshot, null, Original, "Test", evidence, Text(), null, default));
        var binding = lyrics.FindReadOnly(Song)!;
        Assert.True(LibraryPrefetcher.QualityOf(binding, Song));
        Assert.False(LibraryPrefetcher.QualityOf(binding with { Manual = false }, Song));
        Assert.False(LibraryPrefetcher.QualityOf(binding, Song with { Title = "Other" }));
        Assert.False(LibraryPrefetcher.QualityOf(binding, Song with { DurationMs = 20000 }));
        Assert.DoesNotContain("accesskey", binding.ProviderJson!);
    }

    [Fact]
    public void KugouAutomaticEvidenceCannotPromoteOrReplaceManualBinding()
    {
        var prior = lyrics.Save(Song, Local, "fixture manual", true);
        var proof = new CommunityOriginal("Kugou", "42", Song, TranslationAlignment.Hash(Original), Song.DurationMs)
        {
            Automatic = true, RecordingKey = new string('a', 32)
        };
        var json = JsonSerializer.Serialize(proof);
        var proposed = new LyricsBinding("fixture", "", Original, "Kugou fixture", false, 0, false, false, json);
        Assert.False(LibraryPrefetcher.QualityOf(proposed, Song));
        Assert.False(translations.CommitPair(Song, PairedOriginalSnapshot.Capture(prior), null, Original,
            "Kugou fixture", json, Text(), null, false, null, default));
        var saved = lyrics.FindReadOnly(Song)!;
        Assert.Equal(prior.Id, saved.Id);
        Assert.Equal(Local, saved.Raw);
        Assert.True(saved.Manual);
    }

    [Fact]
    public void CommitUpdatesBothStoresAndPreservesHistory()
    {
        Sql("lyrics.db", $"INSERT INTO LibraryTracks(Source,PersistentId,Fingerprint) VALUES('fixture','1','{Song.Fingerprint}'); INSERT INTO LookupFailures VALUES('{Song.Fingerprint}','fixture')");
        translations.Save(Song, Text(Local), true);
        translations.Save(Song, Text());
        var old = translations.FindActive(Song, Parse(Local))!;
        var next = translations.FindActive(Song, Parse(Original))!;
        Assert.True(Save(old.Revision, next.Revision));
        var binding = lyrics.FindReadOnly(Song)!;
        Assert.NotEqual(snapshot.BindingId, binding.Id);
        Assert.Equal(Original, binding.Raw);
        Assert.True(binding.Manual);
        Assert.Equal(0, binding.OffsetMs);
        Assert.True(LibraryPrefetcher.QualityOf(binding, Song));
        Assert.False(LibraryPrefetcher.QualityOf(binding, Song with { DurationMs = 16000 }));
        Assert.False(LibraryPrefetcher.QualityOf(binding with { Raw = Local }, Song));
        Assert.Equal("Manual", Sql("lyrics.db", "SELECT State FROM LibraryTracks"));
        Assert.Equal(0L, Sql("lyrics.db", "SELECT count(*) FROM LookupFailures"));
        Assert.Equal(old.Revision, translations.FindActive(Song, Parse(Local))!.Revision);
        var active = translations.FindActive(Song, Parse(binding.Raw))!;
        Assert.True(active.Record.Manual);
        Assert.NotEqual(next.Revision, active.Revision);
        Assert.Single(translations.ReadHistory(Song, Text().SourceHash));
        Assert.False(Save());
    }

    [Theory]
    [InlineData("offset")]
    [InlineData("old")]
    [InlineData("new")]
    [InlineData("manual")]
    [InlineData("ttml")]
    [InlineData("wrongHash")]
    [InlineData("group")]
    [InlineData("cancel")]
    public void ConflictsNeverSwitchOriginal(string failure)
    {
        var expected = snapshot;
        var text = Text();
        string? revision = null;
        switch (failure)
        {
            case "offset": lyrics.SetOffset(snapshot.BindingId, 123); break;
            case "old": translations.Save(Song, Text(Local)); break;
            case "new": translations.Save(Song, Text()); break;
            case "manual":
                translations.Save(Song, Text(), true);
                revision = translations.FindActive(Song, Parse(Original))!.Revision;
                break;
            case "ttml": expected = PairedOriginalSnapshot.Capture(lyrics.Save(Song, Local, "Apple Music · 本机 TTML", true)); break;
            case "wrongHash": text = Text(Local); break;
            case "group": text = text with { Lines = [new(3, "越界")] }; break;
        }
        var before = lyrics.FindReadOnly(Song);
        var records = translations.ReadAll().Count;
        if (failure == "cancel") Assert.Throws<OperationCanceledException>(() => Save(token: new CancellationToken(true)));
        else Assert.False(Save(newRevision: revision, expected: expected, translation: text));
        Assert.Equal(before, lyrics.FindReadOnly(Song));
        Assert.Equal(records, translations.ReadAll().Count);
    }

    [Fact]
    public void TriggerFailureRollsBackBothDatabases()
    {
        Sql("translations.db", "CREATE TRIGGER FailPair AFTER INSERT ON Translations BEGIN SELECT RAISE(ABORT,'fixture'); END");
        Assert.Throws<SqliteException>(() => Save());
        Assert.Equal(snapshot, PairedOriginalSnapshot.Capture(lyrics.FindReadOnly(Song)!));
        Assert.Equal(1L, Sql("lyrics.db", "SELECT COUNT(*) FROM LyricsDocuments"));
        Assert.Empty(translations.ReadAll());
        Sql("translations.db", "DROP TRIGGER FailPair");
        Assert.True(Save());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(123)]
    [InlineData(-500)]
    public void StructuredRowsRoundTripExactly(int offset)
    {
        List<CommunityTranslationLookup.SourceRow> rows =
            [new(8000,"Last","末尾"),new(1001,"First","开头"),new(4000,"Middle","中间"),new(4000,"Harmony","和声")];
        var pair = CommunityTranslationLookup.FromRows(Song, "42", "", rows, offset)!;
        Assert.Contains("[00:01.001]First", pair.Original.Raw);
        if (offset != 0) Assert.Contains($"[offset:{-offset}]", pair.Original.Raw);
        var doc = Parse(pair.Original.Raw);
        Assert.Equal(offset, doc.FileOffsetMs);
        Assert.Equal(["Middle","Harmony"], doc.Groups[1].Lines);
        var aligned = TranslationAlignment.Align(doc, doc, pair.Translation, "test", "", true)!;
        Assert.Equal(TranslationAlignment.Hash(pair.Original.Raw), aligned.SourceHash);
        foreach (string invalid in new[] { "text[00:07]", "text\nmore", "a\rb", "[offset:100]" })
        {
            rows[0] = new(8000, invalid, "末尾");
            Assert.Null(CommunityTranslationLookup.FromRows(Song, "42", "", rows, offset));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IgnoredInsertNeverReportsFound(bool replace)
    {
        Sql("translations.db", "CREATE TRIGGER IgnorePair BEFORE INSERT ON Translations BEGIN SELECT RAISE(IGNORE); END");
        var result = await new TranslationWorkflow(root.FullName, new Provider()).PrepareAsync(lyrics, translations,
            Song, true, false, default, [Candidate with { Original = replace ? Original : Local }], allowReplaceAutomaticOriginal: replace);
        Assert.NotEqual(TranslationLookupState.Found, result.Lookup.State);
        Assert.Equal(snapshot.BindingId, lyrics.FindReadOnly(Song)!.Id);
        Assert.Empty(translations.ReadAll());
    }

    [Theory]
    [InlineData("rows")]
    [InlineData("characters")]
    [InlineData("anchors")]
    [InlineData("machine")]
    public async Task AutomaticReplacementRequiresSubstantiveEvidence(string failure)
    {
        var local = failure switch
        {
            "rows" => Local + "\n[00:09]End\n[00:09.50]Bye",
            "characters" => Local + "\n[00:09]" + new string('a', 90),
            "anchors" => Local.Replace("quiet", "loud"),
            _ => Local
        };
        var binding = lyrics.Save(Song, local, "automatic", false, preserveReliable: false);
        var candidate = failure == "machine" ? Candidate with { Translated = "[00:00]歌词翻译由微信翻译提供\n" + Chinese } : Candidate;
        var result = await new TranslationWorkflow(root.FullName, new Provider()).PrepareAsync(lyrics, translations,
            Song, true, false, default, [candidate], allowReplaceAutomaticOriginal: true);
        Assert.NotEqual(TranslationLookupState.Found, result.Lookup.State);
        Assert.Equal(binding.Id, lyrics.FindReadOnly(Song)!.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AndroidTriesExactQqBeforeReusingNetEaseForReplacement(bool qq)
    {
        var provider = new Provider();
        using var netEase = new NetEaseTranslationProvider();
        using var community = new CommunityTranslationLookup(provider, new Responses(qq));
        var lookup = new AndroidTranslationLookup(root.FullName, new TranslationWorkflow(root.FullName, provider),
            new AndroidAnchoredAlbumLookup(netEase), community, new AppLog(root.FullName));
        var result = await lookup.PrepareAsync(lyrics, translations, Song, default);
        Assert.True(result.Saved);
        Assert.Equal(1, provider.Requests);
        var binding = lyrics.FindReadOnly(Song)!;
        Assert.Equal(qq ? Local : Original, binding.Raw);
        Assert.Equal(qq, binding.Id == snapshot.BindingId);
        Assert.NotNull(translations.FindActive(Song, Parse(binding.Raw)));
    }

    [Theory]
    [InlineData("save")]
    [InlineData("truncated")]
    [InlineData("offset")]
    [InlineData("ttml")]
    [InlineData("manual")]
    [InlineData("oldChanged")]
    [InlineData("newChanged")]
    [InlineData("offsetChanged")]
    public async Task AndroidSearchAndPairedSelectionUseNewGroupIndexesAndBothRevisions(string scenario)
    {
        string raw = "[00:00]Own artist - Own song\n" + Original;
        var candidate = Candidate with { Original = raw };
        if (scenario == "truncated")
            lyrics.Save(Song, Local + "\n[00:09]Another verse\n[00:09.50]Last verse", "own automatic", false, preserveReliable: false);
        if (scenario == "ttml") lyrics.Save(Song, Local, "Apple Music · 本机 TTML", true);
        if (scenario == "offset") lyrics.SetOffset(snapshot.BindingId, 200);
        var proposed = Parse(raw);
        var translation = TranslationAlignment.Align(proposed, proposed, Parse("[00:00]歌名\n" + Chinese), "fixture", "")!;
        translations.Save(Song, translation, scenario == "manual");
        translations.Save(Song, Text(Local));
        var provider = new Provider(candidate);
        using var netEase = new NetEaseTranslationProvider();
        using var community = new CommunityTranslationLookup(provider);
        var lookup = new AndroidTranslationLookup(root.FullName, new TranslationWorkflow(root.FullName, provider),
            new AndroidAnchoredAlbumLookup(netEase), community, new AppLog(root.FullName));
        var search = await lookup.SearchManualAsync(Song, Song, CommunityTranslationSource.NetEase, default);
        var pair = Assert.Single(search.Results.PairedCandidates);
        Assert.Equal(scenario == "truncated", pair.HasSignificantTruncation);
        Assert.Equal(translations.FindActive(Song, proposed)!.Revision, search.Targets[pair].ExpectedRevision);
        Assert.Equal(scenario == "manual", search.Targets[pair].Manual);
        Assert.Equal(scenario is "manual" or "ttml" or "offset", search.BlockReason(pair) != null);
        var last = pair.Translation.Lines[2];
        Assert.Equal(3, last.GroupIndex);
        Assert.Equal("The stars will guide us", pair.OriginalDocument.Groups[last.GroupIndex].Text);
        if (scenario != "truncated") Assert.True(last.GroupIndex >= search.Original.Groups.Count);
        if (scenario == "oldChanged") translations.Save(Song, Text(Local) with { Review = "changed" });
        if (scenario == "newChanged") translations.Save(Song, translation with { Review = "changed" });
        if (scenario == "offsetChanged") lyrics.SetOffset(snapshot.BindingId, 100);
        if (scenario is not ("save" or "truncated"))
        {
            var before = lyrics.FindReadOnly(Song);
            var revision = translations.FindActive(Song, proposed)!.Revision;
            Assert.Throws<InvalidDataException>(() => lookup.ApplyManualPaired(search, pair, default));
            Assert.Equal(before, lyrics.FindReadOnly(Song));
            Assert.Equal(revision, translations.FindActive(Song, proposed)!.Revision);
            return;
        }
        lookup.ApplyManualPaired(search, pair, default);
        var saved = lyrics.FindReadOnly(Song)!;
        Assert.True(saved.Manual);
        Assert.Equal(raw, saved.Raw);
        Assert.Equal(pair.OriginalProviderJson, saved.ProviderJson);
        var active = translations.FindActive(Song, Parse(saved.Raw))!;
        Assert.True(active.Record.Manual);
        Assert.Equal(TranslationAlignment.Hash(saved.Raw), active.Record.Translation.SourceHash);
        Assert.Equal(last.Text, active.Record.Translation.TextAt(3));
        Assert.Single(translations.ReadHistory(Song, active.Record.Translation.SourceHash));
    }

    sealed class Provider(TranslationCandidate? candidate = null) : ITranslationProvider
    {
        public int Requests;
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token)
        {
            Requests++;
            return Task.FromResult<IReadOnlyList<TranslationCandidate>>([candidate ?? Candidate]);
        }
    }

    sealed class Responses(bool qq) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            object body = request.RequestUri!.Host switch
            {
                "api.amll.dev" => new { status = 200, data = new { items = Array.Empty<object>() } },
                "c.y.qq.com" => new { code = 0, data = new { song = new { list = qq ? new object[] {
                    new { songid = 42, songmid = "QQ42", songname = Song.Title, albumname = Song.Album,
                        singer = new[] { new { name = Song.Artist } }, interval = 10 } } : [] } } },
                "u.y.qq.com" => new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0, lyric = Local, trans = Chinese } } },
                "mobiles.kugou.com" => new { status = 1, data = new { info = Array.Empty<object>() } },
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
        }
    }

    public void Dispose()
    {
        lyrics.Dispose();
        translations.Dispose();
        SqliteConnection.ClearAllPools();
        root.Delete(true);
    }
}
