using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidLyricSourcePriorityTests
{
    static readonly Track Recording = new("Road Home", "Luma Test Artist", "Luma Test Album", 120000);
    const string Timed = "[00:00.00]Wind through the open window\n[00:35.00]A light shines on the road\n[01:10.00]Follow that light all the way home";

    static LyricsCandidate Lrclib() => new(1, Recording, Timed, null, false);
    static TranslationCandidate NetEase(Track? track = null, string original = Timed) =>
        new(2, track ?? Recording, original, "", "https://music.163.com/#/song?id=2");

    sealed class Primary : ILyricsProvider
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<LyricsCandidate>> LookupAsync(Track track, CancellationToken token)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<LyricsCandidate>>([Lrclib()]);
        }
    }

    sealed class Secondary(IReadOnlyList<TranslationCandidate> ordinary, IReadOnlyList<LyricsCandidate>? expanded = null)
        : ITranslationProvider, IAutomaticLyricsSearch
    {
        public int Calls { get; private set; }
        public int ExpansionCalls { get; private set; }
        public Task<IReadOnlyList<TranslationCandidate>> LookupAsync(Track track, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(ordinary);
        }
        public Task<IReadOnlyList<LyricsCandidate>> SearchAutomaticAsync(Track track,
            IReadOnlyList<LyricsCandidate> known, CancellationToken token)
        {
            ExpansionCalls++;
            return Task.FromResult(expanded ?? []);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AndroidOnlyFallsBackAfterNetEaseCannotSupplyCheckedTimedLyrics(bool useExpandedSearch)
    {
        var primary = new Primary();
        var secondary = useExpandedSearch ? new Secondary([], [NetEase().OriginalCandidate])
            : new Secondary([NetEase()]);
        using var provider = new ResilientLyricsProvider(primary, secondary, preferNetEase: true);

        var result = await provider.LookupAsync(Recording, default);

        Assert.Equal("NetEase", AutomaticLyricsMatcher.Select(Recording, result, provider.PreferredProvider)?.Candidate.ProviderName);
        Assert.Equal(0, primary.Calls);
        Assert.Equal(1, secondary.Calls);
        Assert.Equal(useExpandedSearch ? 1 : 0, secondary.ExpansionCalls);
    }

    [Fact]
    public async Task WrongRecordingAndStaticNetEaseDoNotBlockTimedLrclibFallback()
    {
        var primary = new Primary();
        var secondary = new Secondary([NetEase(Recording with { Title = "Road Home (Live)" }),
            NetEase(original: "This is only an untimed lyric") with { Id = 3 }]);
        using var provider = new ResilientLyricsProvider(primary, secondary, preferNetEase: true);

        var result = await provider.LookupAsync(Recording, default);

        Assert.Equal(Lrclib().ProviderName, AutomaticLyricsMatcher.Select(Recording, result, provider.PreferredProvider)?.Candidate.ProviderName);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, secondary.ExpansionCalls);
    }

    [Fact]
    public async Task DefaultDesktopPathStillShortCircuitsOnCheckedLrclib()
    {
        var primary = new Primary();
        var secondary = new Secondary([NetEase()]);
        using var provider = new ResilientLyricsProvider(primary, secondary);

        var result = await provider.LookupAsync(Recording, default);

        Assert.Equal(Lrclib(), Assert.Single(result));
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public void RankingUsesNetEaseOnlyAmongAcceptedCandidates()
    {
        var netEase = NetEase().OriginalCandidate;
        Assert.Equal("NetEase", AutomaticLyricsMatcher.Select(Recording, [Lrclib(), netEase], "NetEase")?.Candidate.ProviderName);
        Assert.Equal(Lrclib(), AutomaticLyricsMatcher.Select(Recording, [Lrclib(),
            netEase with { SyncedLyrics = "[00:00.00]Incomplete" }], "NetEase")?.Candidate);

        var staticLrclib = Lrclib() with { SyncedLyrics = null, PlainLyrics = "Ordinary lyric text" };
        var staticNetEase = netEase with { SyncedLyrics = null, PlainLyrics = "Preferred lyric text" };
        Assert.Equal("NetEase", AutomaticLyricsMatcher.SelectStatic(Recording, [staticLrclib, staticNetEase], "NetEase")?.ProviderName);
    }
}
