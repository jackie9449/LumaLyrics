using System.Net;
using System.Text.Json;
using LumaLyrics.Core;
using Microsoft.Data.Sqlite;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class PipelineLogTests : IDisposable
{
    const string PrivateText="Synthetic lyric payload 8123";
    static readonly Track Recording=new("Synthetic recording 713","Synthetic artist 714","Synthetic album 715",180000);
    readonly string root=Directory.CreateTempSubdirectory("Luma-pipeline-test-").FullName;

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable,"503")]
    [InlineData(HttpStatusCode.TooManyRequests,"17 seconds")]
    public async Task LrclibWarnsAboutBackoffWithoutLoggingTheRequestOrBody(HttpStatusCode status,string expected)
    {
        var log=new AppLog(root);
        using var source=new LrclibProvider(new Handler(()=>new(status)
        {
            Headers={RetryAfter=new(TimeSpan.FromSeconds(17))},
            Content=new StringContent(PrivateText)
        }),searchOnly:true,minimumInterval:TimeSpan.Zero,log:log);

        await Assert.ThrowsAsync<LyricsProviderException>(()=>source.LookupAsync(Recording,default));

        AssertWarning(log,"LRCLIB",expected);
    }

    [Theory]
    [InlineData(405)]
    [InlineData(429)]
    public async Task NetEaseWarnsAboutJsonRateLimitsWithoutLoggingLyrics(int code)
    {
        var log=new AppLog(root);
        using var source=new NetEaseTranslationProvider(new Handler(()=>new(HttpStatusCode.OK)
        {
            Content=new StringContent(JsonSerializer.Serialize(new{code,lrc=new{lyric=PrivateText}}))
        }),TimeSpan.Zero,log:log);

        await Assert.ThrowsAsync<LyricsProviderException>(()=>source.LookupAsync(Recording,default));

        AssertWarning(log,"NetEase",$"JSON rate limit code {code}");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK,"JSON")]
    [InlineData(HttpStatusCode.TooManyRequests,"429")]
    [InlineData(null,"timed out")]
    public async Task LocalizedReleaseWarnsOnceOnAppleFailuresWithoutReturningTheReply(HttpStatusCode? status,string expected)
    {
        var log=new AppLog(root);
        using var source=new NetEaseTranslationProvider(
            new Handler(()=>new(HttpStatusCode.OK){Content=new StringContent("""{"code":200,"result":{"songs":[]}}""")}),
            TimeSpan.Zero,new Handler(()=>status is {} code
                ?new(code){Content=new StringContent(PrivateText)}:throw new TaskCanceledException(PrivateText)),log);

        await Assert.ThrowsAsync<LyricsProviderException>(()=>source.LookupAsync(Recording with{Title="架空の試験七一三"},default));

        Assert.Single(log.RecentIssues());
        AssertWarning(log,"AppleCatalog",expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectAppleCatalogDistinguishesAnHttpTimeoutFromCallerCancellation(bool cancelCaller)
    {
        var log=new AppLog(root);
        using var caller=new CancellationTokenSource();
        using var catalog=new AppleReleaseCatalog(new Handler(()=>
        {
            if(cancelCaller)caller.Cancel();
            throw new TaskCanceledException(PrivateText);
        }),log);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>catalog.FindAsync(Recording,caller.Token));

        if(cancelCaller)Assert.Empty(log.RecentIssues());
        else
        {
            Assert.Single(log.RecentIssues());
            AssertWarning(log,"AppleCatalog","Catalog request timed out");
        }
    }

    [Fact]
    public async Task PrefetchReportsBothPassesAndAllSourceRateLimitWithoutExposingAnyRecording()
    {
        var log=new AppLog(root);
        var library=Path.Combine(root,"Library.musicdb");
        File.WriteAllBytes(library,LibraryTests.Library(3,title:i=>Recording.Title+i));
        static HttpResponseMessage RateLimit()=>new(HttpStatusCode.TooManyRequests){Content=new StringContent(PrivateText)};
        using var source=new ResilientLyricsProvider(
            new LrclibProvider(new Handler(RateLimit),minimumInterval:TimeSpan.Zero,log:log),
            new NetEaseTranslationProvider(new Handler(RateLimit),TimeSpan.Zero,log:log));
        var worker=new LibraryPrefetcher(Path.Combine(root,"lyrics.db"),source,pacing:TimeSpan.Zero,log:log);

        await worker.RunAsync(library,default);

        var lines=File.ReadAllLines(log.CurrentLogPath);
        Assert.Contains(lines,line=>line.Contains("active=3, eligible=3, unique=3"));
        Assert.Contains(lines,line=>line.Contains("resolved=0, stoppedByRateLimit=True"));
        Assert.Contains(lines,line=>line.Contains("processed=0, synced=0, instrumental=0, unavailable=0, errors=0, stopReason=rate-limit, elapsedMs="));
        AssertWarning(log,"Prefetch","All lyric sources");
    }

    static void AssertWarning(AppLog log,string category,string expected)
    {
        Assert.Contains(log.RecentIssues(),entry=>entry.Level==AppLogLevel.Warn && entry.Category==category && entry.Message.Contains(expected));
        string content=File.ReadAllText(log.CurrentLogPath);
        foreach(string value in new[]{PrivateText,Recording.Title,Recording.Artist,Recording.Album})
        {
            Assert.DoesNotContain(value,content);
            Assert.DoesNotContain(Uri.EscapeDataString(value),content);
        }
    }

    sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond());
        }
    }

    public void Dispose()
    {
        using var connection=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=Path.Combine(root,"lyrics.db"),Mode=SqliteOpenMode.ReadWriteCreate
        }.ToString());
        SqliteConnection.ClearPool(connection);
        Directory.Delete(root,true);
    }
}
