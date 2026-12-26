using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;
using Xunit;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class CommunityTranslationLookupTests
{
    private static readonly Track Song = new("Harbor Lights", "Sample Artist", "The Pier", 120_200);
    private static readonly string[] Original = ["We wait beside the harbor", "A lantern guides the tide", "The morning follows slowly"];
    private static readonly string[] Chinese = ["我们在港湾旁等候", "一盏灯引着潮水", "清晨缓缓降临"];
    private static readonly string[] Stamps = ["00:01.000", "00:04.000", "00:08.000"];

    [Fact]
    public async Task AutomaticLookupContinuesAfterAnUnavailableSourceAndRejectsLiveRecording()
    {
        var handler = new StubHandler(request => request.Host switch
        {
            "api.amll.dev" => new(HttpStatusCode.ServiceUnavailable),
            "c.y.qq.com" => Json(new
            {
                code = 0,
                data = new { song = new { list = new[] { QqSong(41, "Harbor Lights (Live)"), QqSong(42, Song.Title) } } }
            }),
            "u.y.qq.com" => Json(new
            {
                code = 0,
                lyric = new { code = 0, data = new { songID = 42, crypt = 0, lyric = Base64(Lrc(Original)), trans = Base64(Lrc(Chinese)) } }
            }),
            _ => throw new InvalidOperationException(request.Host)
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var original = new LrcParser().Parse(Lrc(Original));

        var found = await lookup.FindAlternateAsync(Song, original, CancellationToken.None);

        Assert.Equal([CommunityTranslationSource.Amll], found.UnavailableSources);
        Assert.Contains(CommunityTranslationFailureReason.SourceUnavailable, found.FailureReasons!);
        Assert.Contains(CommunityTranslationFailureReason.RecordingMismatch, found.FailureReasons!);
        Assert.Equal(CommunityTranslationSource.QqMusic, Assert.Single(found.Candidates).Source);
        Assert.Equal(TranslationAlignment.Hash(original.Raw), found.Candidates[0].Translation.SourceHash);
        Assert.Equal(Chinese, found.Candidates[0].Translation.Lines.Select(line => line.Text));
        var request = Assert.Single(handler.Requests, uri => uri.Host == "u.y.qq.com");
        Assert.Contains("\"songID\":42", Uri.UnescapeDataString(request.Query));
    }

    [Fact]
    public async Task QqTranslationLeavesAProviderOmissionBlankAndIgnoresTheTimedTrackCredit()
    {
        string local = Lrc(Original) + "\n[00:12.000]A star shines through the cloudy sky\n[00:15.000]We turn to face the open sea" +
            "\n[00:18.000]The lighthouse burns until the dawn\n[00:21.000]A shadow moves across the shore";
        string source = $"[00:00.000]{Song.Title} - {Song.Artist}\n{local}";
        string translated = Lrc(Chinese) + "\n[00:12.000]一颗星照亮阴云\n[00:15.000]我们转身望向大海\n[00:18.000]灯塔亮到天明\n[00:21.000]//";
        var handler = new StubHandler(request => request.Host == "c.y.qq.com"
            ? Json(new { code = 0, data = new { song = new { list = new[] { QqSong(42, Song.Title) } } } })
            : Json(new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0, lyric = " \uFEFF \t" + source, trans = "\uFEFF  " + translated } } }));
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var original = new LrcParser().Parse(local);

        var found = await lookup.SearchAsync(Song, original, Song, CommunityTranslationSource.QqMusic, CancellationToken.None);

        var match = Assert.Single(found.Candidates);
        Assert.Equal(6, match.Translation.Lines.Count);
        Assert.Equal("", match.Translation.TextAt(6));
        Assert.Equal(TranslationAlignment.Hash(local), match.Translation.SourceHash);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3000, false)]
    public async Task AmllChecksOriginalTimelineAndUsesChineseInlineAndSidecarTranslation(int shift, bool accepted)
    {
        var handler = new StubHandler(request => request.AbsolutePath.EndsWith("/search", StringComparison.Ordinal)
            ? Json(new { status = 200, data = new { items = new[] { AmllRecord() } } })
            : Json(new { status = 200, data = AmllRecord(Ttml(shift)) }));
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var original = new LrcParser().Parse(Lrc(Original, ["00:01.000", "00:01.160", "00:01.320"]));

        var found = await lookup.SearchAsync(Song, original, Song, CommunityTranslationSource.Amll,
            CancellationToken.None);

        if (!accepted)
        {
            Assert.Empty(found.Candidates);
            Assert.True(found.HasUnalignedCandidates);
            Assert.Contains(CommunityTranslationFailureReason.SourceTimingMismatch, found.FailureReasons!);
            return;
        }
        var match = Assert.Single(found.Candidates);
        Assert.Equal(CommunityTranslationSource.Amll, match.Source);
        Assert.Equal(Chinese, match.Translation.Lines.Select(line => line.Text));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 500)]
    [InlineData(true, -120000)]
    public async Task KugouChecksPhysicalRowsBeforePairingTranslation(bool complete, int offset)
    {
        const string hash = "0123456789ABCDEF0123456789ABCDEF";
        var handler = new StubHandler(request => request.Host switch
        {
            "mobiles.kugou.com" => Json(new
            {
                status = 1,
                data = new { info = new[] { new { hash, songname = Song.Title, singername = Song.Artist, album_name = Song.Album, duration = 120 } } }
            }),
            "krcs.kugou.com" => Json(new { status = 200, candidates = new[] { new { id = "12", accesskey = "fixture", duration = 120_200 } } }),
            "lyrics.kugou.com" => Json(new { status = 200, id = "12", fmt = "krc", content = Krc(complete, offset) }),
            _ => throw new InvalidOperationException(request.Host)
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var original = new LrcParser().Parse(Lrc(Original).Replace("We wait", "We can't wait"));

        var found = await lookup.SearchAsync(Song, original, Song, CommunityTranslationSource.Kugou,
            CancellationToken.None);

        if (!complete || offset != 0)
        {
            Assert.Empty(found.Candidates);
            Assert.Contains(CommunityTranslationFailureReason.ParseFailed, found.FailureReasons!);
        }
        else
        {
            var match = Assert.Single(found.Candidates);
            Assert.Equal(Chinese, match.Translation.Lines.Select(line => line.Text));
            Assert.DoesNotContain("fixture", match.Translation.SourceUrl);
        }
    }

    [Fact]
    public void ManualSelectionChecksRevisionAndIsProtectedFromAutomaticWrites()
    {
        var root = Directory.CreateTempSubdirectory("luma-manual-translation-test");
        try
        {
            var parser = new LrcParser();
            var original = parser.Parse(Lrc(Original));
            var source = TranslationAlignment.Align(original, original, parser.Parse(Lrc(Chinese)),
                "Fixture", "https://example.invalid/translation")!;
            using var translations = new TranslationRepository(root.FullName);
            Assert.True(translations.SaveMissing(Song, source));
            var previous = translations.FindActive(Song, original)!;
            var selected = source with { Source = "Manual fixture" };

            Assert.False(translations.SaveManualSelection(Song, original, selected, expectedRevision: null));
            Assert.True(translations.SaveManualSelection(Song, original, selected, previous.Revision));
            Assert.False(translations.SaveManualSelection(Song, original, source, previous.Revision));
            Assert.False(translations.SaveMissing(Song, source));
            Assert.True(translations.FindActive(Song, original)!.Record.Manual);
            Assert.Null(translations.FindActive(Song, parser.Parse(original.Raw + "\n[00:19.000]The tide turns")));
            Assert.Single(translations.ReadHistory(Song, source.SourceHash));
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<CommunityTranslationSearchResult> Qq(string source, string translation, string? local = null)
    {
        var handler = new StubHandler(request => request.Host == "c.y.qq.com"
            ? Json(new { code = 0, data = new { song = new { list = new[] { QqSong(42, Song.Title) } } } })
            : Json(new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0, lyric = source, trans = translation } } }));
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        return await lookup.SearchAsync(Song, new LrcParser().Parse(local ?? Lrc(Original)), Song,
            CommunityTranslationSource.QqMusic, default);
    }

    [Theory]
    [InlineData("Harbor Lights (2003 Digital Remaster) - Sample Artist", "文曲大模型")]
    [InlineData("Sample Artist — Harbor Lights (Remastered 2003)", "微信翻译")]
    [InlineData("Sample Artist - Harbor Lights", "微信翻译")]
    public async Task RemovesOnlyOpeningCreditsAndPreservesLocalIndexes(string credit, string engine)
    {
        string local = "[00:00]Sample Artist - Harbor Lights\n" + Lrc(Original);
        var result = await Qq($"[00:00]{credit}\n" + Lrc(Original), $"[00:00]以下歌词翻译由{engine}提供\n" + Lrc(Chinese), local);
        var candidate = Assert.Single(result.Candidates);
        Assert.True(candidate.IsPlatformMachine);
        Assert.True(candidate.Translation.PlatformMachine);
        Assert.Contains($"QQ 音乐机翻（{engine}）", candidate.Translation.Review);
        Assert.Equal(engine, candidate.MachineEngine);
        Assert.Equal(TranslationAlignment.Hash(local), candidate.Translation.SourceHash);
        Assert.Equal([1, 2, 3], candidate.Translation.Lines.Select(row => row.GroupIndex));
        Assert.Equal(Chinese, candidate.Translation.Lines.Select(row => row.Text));
    }

    [Fact]
    public async Task CreditAndTranslatedTitleUseEffectiveOpeningTime()
    {
        var source = "[offset:6000]\n[00:06]Sample Artist - Harbor Lights (Digital Remaster)\n" +
            Lrc(Original, ["00:07", "00:10", "00:14"]);
        var result = await Qq(source, "[00:00]Sample Artist - 港湾灯火\n" + Lrc(Chinese));
        Assert.Equal(Chinese, Assert.Single(result.Candidates).Translation.Lines.Select(line => line.Text));

        var middle = await Qq(Lrc(Original).Replace(Original[1], "Sample Artist - Harbor Lights"), Lrc(Chinese),
            Lrc(Original).Replace(Original[1], "Sample Artist - Harbor Lights"));
        Assert.Equal(Chinese[1], Assert.Single(middle.Candidates).Translation.TextAt(1));
    }

    [Fact]
    public async Task DoesNotDropRealChineseAtCreditTimeOrDeclarationsAfterLyrics()
    {
        string source = "[00:00]Harbor Lights - Sample Artist\n" + Lrc(Original);
        var extra = await Qq(source, "[00:00]不能删除的正文\n" + Lrc(Chinese));
        Assert.Empty(extra.Candidates);
        Assert.Contains(CommunityTranslationFailureReason.SourceTimingMismatch, extra.FailureReasons!);
        var middle = await Qq(source, Lrc(Chinese).Replace(Chinese[1], "歌词翻译由微信翻译提供"));
        var kept = Assert.Single(middle.Candidates);
        Assert.False(kept.IsPlatformMachine);
        Assert.Equal("歌词翻译由微信翻译提供", kept.Translation.TextAt(1));
    }

    [Theory]
    [InlineData("Harbor Lights (Live) - Sample Artist")]
    [InlineData("Harbor Lights (Demo) - Sample Artist")]
    [InlineData("Harbor Lights Sample - Artist")]
    public async Task RejectsUnsafeCreditRemoval(string credit)
    {
        var result = await Qq($"[00:00]{credit}\n" + Lrc(Original), Lrc(Chinese));
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public async Task ClassifiesRejectedSourcePairsWithoutLooseningAlignment()
    {
        var original = Lrc(Original);
        var chinese = Lrc(Chinese);
        var cases = new (string Source, string Translation, string Local, CommunityTranslationFailureReason Reason)[]
        {
            ("[ar:Unknown]", chinese, original, CommunityTranslationFailureReason.ParseFailed),
            (original, chinese.Replace(Chinese[0], "//"), original, CommunityTranslationFailureReason.InsufficientTranslationCoverage),
            (original, chinese, original.Replace("wait", "leave"), CommunityTranslationFailureReason.TextMismatch),
            (original, chinese, original + "\n[00:09]The final verse", CommunityTranslationFailureReason.TruncatedOriginal),
            (original, chinese, original + "\n[00:09]" + Original[2], CommunityTranslationFailureReason.AmbiguousRepetition)
        };
        foreach (var item in cases)
        {
            var result = await Qq(item.Source, item.Translation, item.Local);
            Assert.Empty(result.Candidates);
            Assert.Contains(item.Reason, result.FailureReasons!);
            Assert.Equal(item.Reason != CommunityTranslationFailureReason.ParseFailed, result.HasUnalignedCandidates);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NetEaseWorkflowUsesSameHeaderRulesForDirectAndReplacement(bool replace)
    {
        var root = Directory.CreateTempSubdirectory("luma-header-test");
        try
        {
            var track = Song with { DurationMs = 10000 };
            string local = replace ? Lrc(Original).Replace("We wait", "We\n[00:02]wait") : Lrc(Original);
            string source = "[00:00]Sample Artist - Harbor Lights\n" + Lrc(Original);
            var candidate = new TranslationCandidate(42, track, source, (replace ? "" : "[00:00]歌词翻译由微信翻译提供\n") + Lrc(Chinese),
                "https://example.org/own");
            using var lyrics = new LyricsRepository(Path.Combine(root.FullName, "lyrics.db"));
            using var translations = new TranslationRepository(root.FullName);
            lyrics.Save(track, local, "own automatic", false);
            var workflow = new TranslationWorkflow(root.FullName, new EmptyNetEase());
            var result = await workflow.PrepareAsync(lyrics, translations, track, true, false, default,
                previousLookup: [candidate], allowReplaceAutomaticOriginal: replace);
            Assert.Equal(TranslationLookupState.Found, result.Lookup.State);
            var saved = lyrics.FindReadOnly(track)!;
            Assert.Equal(replace ? source : local, saved.Raw);
            var translation = translations.FindActive(track, new LrcParser().Parse(saved.Raw))!.Record.Translation;
            Assert.Equal(TranslationAlignment.Hash(saved.Raw), translation.SourceHash);
            Assert.Equal(Chinese[0], translation.TextAt(replace ? 1 : 0));
            if (!replace) Assert.Contains("微信翻译", translation.Source);
            Assert.Equal(!replace, translation.PlatformMachine);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); root.Delete(recursive: true); }
    }

    private static object QqSong(int id, string title) => new
    {
        songid = id, songmid = $"QQ{id}", songname = title, albumname = Song.Album, singer = new[] { new { name = Song.Artist } }, interval = 120
    };

    private static object AmllRecord(string lyrics = "") => new
    {
        id = 355, musicNames = new[] { Song.Title }, artistNames = new[] { Song.Artist },
        albumNames = new[] { Song.Album }, lyrics
    };

    private static string Ttml(int shift) => $"""
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/lyric-ttml-internal">
          <head><metadata><itunes:iTunesMetadata><itunes:translations><itunes:translation xml:lang="zh-Hans">
            <itunes:text for="L3">{Chinese[2]}</itunes:text>
          </itunes:translation></itunes:translations></itunes:iTunesMetadata></metadata></head>
          <body dur="2.000s"><div>
            <p begin="{1000 + shift}ms" itunes:key="L1">{Original[0]}<span ttm:role="x-bg">Harmony<span ttm:role="x-translation" xml:lang="zh-CN">和声</span></span><span ttm:role="x-translation" xml:lang="zh-CN">{Chinese[0]}</span></p>
            <p begin="{1160 + shift}ms" itunes:key="L2">{Original[1]}<span ttm:role="x-roman" xml:lang="ja-Latn">kana</span><span ttm:role="x-translation" xml:lang="ja">潮が動く</span><span ttm:role="x-translation" xml:lang="zh-Hans">{Chinese[1]}</span></p>
            <p begin="{1320 + shift}ms" itunes:key="L3">{Original[2]}</p>
          </div></body>
        </tt>
        """;

    [Fact]
    public async Task AutomaticSearchContinuesPastMachineToCommunityTranslation()
    {
        const string hash = "0123456789ABCDEF0123456789ABCDEF";
        var local = Lrc(Original).Replace("We wait", "We can't wait");
        var handler = new StubHandler(request => request.Host switch
        {
            "api.amll.dev" => Json(new { status = 200, data = new { items = Array.Empty<object>() } }),
            "c.y.qq.com" => Json(new { code = 0, data = new { song = new { list = new[] { QqSong(42, Song.Title) } } } }),
            "u.y.qq.com" => Json(new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0,
                lyric = local, trans = "[00:00]以下歌词翻译由文曲大模型提供\n" + Lrc(Chinese) } } }),
            "mobiles.kugou.com" => Json(new { status = 1, data = new { info = new[] {
                new { hash, songname = Song.Title, singername = Song.Artist, album_name = Song.Album, duration = 120 } } } }),
            "krcs.kugou.com" => Json(new { status = 200, candidates = new[] { new { id = "12", accesskey = "fixture", duration = 120_200 } } }),
            "lyrics.kugou.com" => Json(new { status = 200, id = "12", fmt = "krc", content = Krc(true, 0) }),
            _ => throw new InvalidOperationException(request.Host)
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var result = await lookup.FindAlternateAsync(Song, new LrcParser().Parse(local), default);
        var selected = Assert.Single(result.Candidates);
        Assert.Equal(CommunityTranslationSource.Kugou, selected.Source);
        Assert.False(selected.Translation.PlatformMachine);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialQqRetainsLocalHashMachineProvenanceAndMissingOutro(bool automatic)
    {
        var stamps = Enumerable.Range(1,44).Select(i=>$"00:{i:00}.000").ToArray();
        string source = Lrc(stamps.Select((_,i)=>$"Walking through the streets at midnight number {i}").ToArray(), stamps);
        string translation = "[00:00]以下歌词翻译由文曲大模型提供\n" +
            Lrc(stamps.Select((_,i)=>$"深夜走在街头第{i}行").ToArray(), stamps);
        var local = new LrcParser().Parse(source + "\n[00:45]Feel\n[00:46]Feel\n[00:47]Feel");
        var handler = new StubHandler(request => request.Host switch
        {
            "api.amll.dev" => Json(new { status = 200, data = new { items = Array.Empty<object>() } }),
            "c.y.qq.com" => Json(new { code = 0, data = new { song = new { list = new[] { QqSong(42, Song.Title) } } } }),
            "u.y.qq.com" => Json(new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0,
                lyric = source, trans = translation } } }),
            "mobiles.kugou.com" => Json(new { status = 1, data = new { info = Array.Empty<object>() } }),
            _ => throw new InvalidOperationException()
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var result = automatic ? await lookup.FindAlternateAsync(Song, local, default)
            : await lookup.SearchAsync(Song, local, Song, CommunityTranslationSource.QqMusic, default);
        Assert.Empty(result.PairedCandidates);
        Assert.False(result.HasUnalignedCandidates);
        var match = Assert.Single(result.Candidates);
        Assert.Equal(44, match.MatchedLineCount);
        Assert.Equal(47, match.TotalLineCount);
        Assert.True(match.Translation.PlatformMachine);
        Assert.Contains("文曲大模型", match.Translation.Review);
        Assert.DoesNotContain("社区译文", match.Translation.Review);
        Assert.Contains("局部对应", match.Translation.Review);
        Assert.Contains("44/47", match.Translation.Review);
        Assert.Equal(TranslationAlignment.Hash(local.Raw), match.Translation.SourceHash);
        Assert.Equal(44, match.Translation.Lines.Count);
        Assert.Equal("", match.Translation.TextAt(44));
    }

    private sealed class NetEaseFixture(TranslationCandidate candidate) : ITranslationProvider
    {
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TranslationCandidate>>([candidate]);
    }

    private static CommunityPairedTranslationCandidate CheckPair(CommunityTranslationSearchResult result)
    {
        Assert.Empty(result.Candidates);
        var pair = Assert.Single(result.PairedCandidates);
        Assert.False(string.IsNullOrWhiteSpace(pair.OriginalRaw));
        Assert.Equal(pair.OriginalRaw, pair.OriginalDocument.Raw);
        Assert.Equal(TranslationAlignment.Hash(pair.OriginalRaw), pair.Translation.SourceHash);
        var parsed = new LrcParser().Parse(pair.OriginalRaw);
        Assert.Equal(parsed.FileOffsetMs, pair.OriginalDocument.FileOffsetMs);
        Assert.Equal(parsed.Groups.Select(g => (g.TimeMs, g.Text)), pair.OriginalDocument.Groups.Select(g => (g.TimeMs, g.Text)));
        Assert.All(pair.Translation.Lines, line => Assert.InRange(line.GroupIndex, 0, parsed.Groups.Count - 1));
        return pair;
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("otherRecording")]
    [InlineData("duration")]
    [InlineData("noAnchors")]
    [InlineData("oneRepeatedAnchor")]
    [InlineData("missingTranslation")]
    public async Task NetEasePairedRequiresRecordingAndDistinctAnchors(string scenario)
    {
        var track = Song with { DurationMs = 10000 };
        var recording = scenario switch
        {
            "otherRecording" => track with { Title = "I Remember", Artist = "Keyshia Cole" },
            "duration" => track with { DurationMs = 233000 },
            _ => track
        };
        string[] source = scenario switch
        {
            "noAnchors" => ["Once more", "Another morning", "A different song"],
            "oneRepeatedAnchor" => [Original[0], Original[0], Original[0]],
            _ => ["We watch the harbor", Original[1], Original[2]]
        };
        var candidate = new TranslationCandidate(22056224, recording, Lrc(source),
            scenario == "missingTranslation" ? Lrc(Chinese[..2]) : Lrc(Chinese), "https://example.org/song");
        using var lookup = new CommunityTranslationLookup(new NetEaseFixture(candidate));
        var result = await lookup.SearchAsync(track, new LrcParser().Parse(Lrc(Original)), track,
            CommunityTranslationSource.NetEase, default);
        if (scenario != "valid")
        {
            Assert.Empty(result.PairedCandidates);
            return;
        }
        var pair = CheckPair(result);
        Assert.Equal(2, pair.MatchedAnchorCount);
        Assert.Equal(candidate.OriginalCandidate.RawJson, pair.OriginalProviderJson);
        Assert.False(pair.HasSignificantTruncation);
    }

    [Theory]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public async Task AmllPairedRequiresTwoTimedAnchorsWithOffsets(int shift, bool accepted)
    {
        var track = Song with { DurationMs = 10000 };
        var handler = new StubHandler(request => request.AbsolutePath.EndsWith("/search", StringComparison.Ordinal)
            ? Json(new { status = 200, data = new { items = new[] { AmllRecord() } } })
            : Json(new { status = 200, data = AmllRecord(Ttml(shift)) }));
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var local = new LrcParser().Parse("[offset:1000]\n" +
            Lrc(["A different line", Original[1], Original[2]], ["00:02.000", "00:02.160", "00:02.320"]));
        var result = await lookup.SearchAsync(track, local, track, CommunityTranslationSource.Amll, default);
        if (!accepted) { Assert.Empty(result.PairedCandidates); return; }
        var pair = CheckPair(result);
        Assert.Equal(2, pair.MatchedAnchorCount);
        Assert.Equal(CommunityTranslationSource.Amll, pair.Source);
        Assert.Null(pair.Track.DurationMs);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("song")]
    [InlineData("singer")]
    public async Task KugouPairedChecksLyricCreditsAndNeverRetainsKey(string scenario)
    {
        var track = Song with { DurationMs = 10000 };
        const string hash = "0123456789ABCDEF0123456789ABCDEF";
        var handler = new StubHandler(request => request.Host switch
        {
            "mobiles.kugou.com" => Json(new { status = 1, data = new { info = new[] {
                new { hash, songname = Song.Title, singername = Song.Artist, album_name = Song.Album, duration = 10 } } } }),
            "krcs.kugou.com" => Json(new { status = 200, candidates = new[] { new { id = "12", accesskey = "private-fixture",
                duration = 10000, song = scenario == "song" ? "Other" : Song.Title,
                singer = scenario == "singer" ? "Other" : Song.Artist } } }),
            "lyrics.kugou.com" => Json(new { status = 200, id = "12", fmt = "krc", content = Krc(true, -100) }),
            _ => throw new InvalidOperationException()
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var result = await lookup.SearchAsync(track, new LrcParser().Parse(Lrc(Original)), track,
            CommunityTranslationSource.Kugou, default);
        if (scenario != "valid")
        {
            Assert.Empty(result.PairedCandidates);
            Assert.DoesNotContain(handler.Requests, request => request.Host == "lyrics.kugou.com");
            return;
        }
        var pair = CheckPair(result);
        Assert.Equal(100, pair.OriginalDocument.FileOffsetMs);
        Assert.DoesNotContain("accesskey", JsonSerializer.Serialize(pair));
        Assert.DoesNotContain("private-fixture", JsonSerializer.Serialize(pair));
    }

    // Complete synthetic timed originals that carry no Chinese translation must
    // not accidentally open the currently unqualified Kugou original path.
    [Theory]
    [InlineData("absent", false)]
    [InlineData("absent", true)]
    [InlineData("phonetic", false)]
    [InlineData("phonetic", true)]
    [InlineData("blank", false)]
    [InlineData("blank", true)]
    public async Task MonolingualKugouIsNotAnAlbumOriginalCandidate(string languageMode, bool includeTranslation)
    {
        var track = Song with { DurationMs = 10000 };
        var handler = new StubHandler(request => request.Host switch
        {
            "mobiles.kugou.com" => Json(new { status = 1, data = new { info = new[] {
                new { hash = new string('a', 32), songname = track.Title, singername = track.Artist, album_name = track.Album, duration = 10 } } } }),
            "krcs.kugou.com" => Json(new { status = 200, candidates = new[] { new { id = "12", accesskey = "mock-only", duration = 10000,
                song = track.Title, singer = track.Artist } } }),
            "lyrics.kugou.com" => Json(new { status = 200, id = "12", fmt = "krc", content = Krc(true, 0, languageMode) }),
            _ => throw new InvalidOperationException("Unexpected mock host")
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var result = await lookup.FindAlbumPairForSourceAsync(track, CommunityTranslationSource.Kugou, includeTranslation, null, default);
        Assert.Null(result.Original);
        Assert.Null(result.Translation);
        Assert.NotEqual(AlbumSourceLookupStatus.Found, result.Status);
        Assert.Contains(handler.Requests, r => r.Host == "lyrics.kugou.com"); // Valid fixture reaches KRC parsing.
    }

    [Fact]
    public async Task ManualQqWarnsAboutMissingVerseAndAutomaticSkipsEarlierPair()
    {
        var track = Song with { DurationMs = 10000 };
        string current = Lrc(Original) + "\n[00:08.20]The first missing verse\n[00:09]The second missing verse";
        var handler = new StubHandler(request => request.Host switch
        {
            "api.amll.dev" when request.AbsolutePath.EndsWith("/search", StringComparison.Ordinal) =>
                Json(new { status = 200, data = new { items = new[] { AmllRecord() } } }),
            "api.amll.dev" => Json(new { status = 200, data = AmllRecord(Ttml(0)
                .Replace("1160ms", "4000ms").Replace("1320ms", "8000ms").Replace(Original[0], "Another verse")) }),
            "c.y.qq.com" => Json(new { code = 0, data = new { song = new { list = new[] {
                new { songid = 42, songmid = "QQ42", songname = Song.Title, albumname = Song.Album,
                    singer = new[] { new { name = Song.Artist } }, interval = 10 } } } } }),
            "u.y.qq.com" => Json(new { code = 0, lyric = new { code = 0, data = new { songID = 42, crypt = 0,
                lyric = Lrc(Original), trans = "[00:00]以下歌词翻译由文曲大模型提供\n" + Lrc(Chinese) } } }),
            "mobiles.kugou.com" => Json(new { status = 1, data = new { info = Array.Empty<object>() } }),
            _ => throw new InvalidOperationException()
        });
        using var lookup = new CommunityTranslationLookup(new EmptyNetEase(), handler);
        var pair = CheckPair(await lookup.SearchAsync(track, new LrcParser().Parse(current), track, CommunityTranslationSource.QqMusic, default));
        Assert.True(pair.HasSignificantTruncation);
        Assert.True(pair.IsPlatformMachine);
        Assert.Equal((5, 3, 3), (pair.LocalLineCount, pair.CandidateLineCount, pair.MatchedAnchorCount));
        var original = new LrcParser().Parse(Lrc(Original));
        CheckPair(await lookup.SearchAsync(track, original, track, CommunityTranslationSource.Amll, default));
        var automatic = await lookup.FindAlternateAsync(track, original, default);
        Assert.Empty(automatic.PairedCandidates);
        Assert.Equal(CommunityTranslationSource.QqMusic, Assert.Single(automatic.Candidates).Source);
    }

    private static string Krc(bool complete, int offset, string languageMode = "translated")
    {
        string[][] rows = complete ? [[], .. Chinese.Select(line => new[] { line.Replace("我", "&#25105;") })] : Chinese.Select(line => new[] { line }).ToArray();
        if (languageMode == "blank") rows = [[], [], [], []];
        var languages = JsonSerializer.Serialize(new { content = new[] { new { type = languageMode == "phonetic" ? 0 : 1, lyricContent = rows } } });
        string language = languageMode == "absent" ? "" : $"[language:{Base64(languages)}]\n";
        string payload = $"[offset:{offset}]\r{language}[0,400]<0,300,0>Lyrics by: Sample\n" +
            string.Join("\n", Original.Select((line, index) => $"[{new[] { 1000, 4000, 8000 }[index]},500]<0,500,0>{line}"));
        payload = payload.Replace("We wait", "We can&apos;t wa&#105;t").Replace('\n', '\r');
        using var buffer = new MemoryStream();
        buffer.Write("krc1"u8);
        using (var compressed = new ZLibStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            compressed.Write(Encoding.UTF8.GetBytes(payload));
        var bytes = buffer.ToArray();
        byte[] mask = [64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105];
        for (int index = 4; index < bytes.Length; index++) bytes[index] ^= mask[(index - 4) % mask.Length];
        return Convert.ToBase64String(bytes);
    }

    private static string Lrc(string[] text, string[]? stamps = null) =>
        string.Join("\n", (stamps ?? Stamps).Zip(text, (stamp, line) => $"[{stamp}]{line}"));
    private static string Base64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private sealed class EmptyNetEase : ITranslationProvider
    {
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TranslationCandidate>>([]);
    }

    private sealed class StubHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!));
        }
    }
}
