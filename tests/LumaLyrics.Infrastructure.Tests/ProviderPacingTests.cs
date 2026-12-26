using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using LumaLyrics.Core;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class ProviderPacingTests
{
    static readonly Track Track=new("Own song","Own artist","Own album",10000);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MinimumIntervalRunsFromRequestStartWithoutOverlappingRequests(bool netEase)
    {
        var interval=TimeSpan.FromMilliseconds(800);
        var latency=TimeSpan.FromMilliseconds(640);
        var clock=Stopwatch.StartNew();
        var starts=new ConcurrentQueue<TimeSpan>();
        var firstResponse=new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests=0;
        var handler=new Handler(async token=>
        {
            var request=Interlocked.Increment(ref requests);
            starts.Enqueue(clock.Elapsed);
            if(request==1)
            {
                await Task.Delay(latency,token);
                firstResponse.SetResult(clock.Elapsed);
            }
            string json=netEase?"""{"code":200,"result":{"songs":[]}}"""
                :"""{"id":1,"trackName":"Own song","artistName":"Own artist","albumName":"Own album","duration":10,"syncedLyrics":"[00:01]First original verse\n[00:04]Another original verse\n[00:08]Last original verse"}""";
            return new(HttpStatusCode.OK){Content=new StringContent(json)};
        });

        using IDisposable provider=netEase?new NetEaseTranslationProvider(handler,interval):new LrclibProvider(handler,minimumInterval:interval);
        Task Lookup(Track track)=>provider is NetEaseTranslationProvider secondary?secondary.LookupAsync(track,default):((LrclibProvider)provider).LookupAsync(track,default);
        // Distinct exact recordings still obey pacing. Equal concurrent requests now join one flight.
        await Task.WhenAll(Lookup(Track),Lookup(Track with { DurationMs = 10001 })).WaitAsync(TimeSpan.FromSeconds(8));

        var times=starts.ToArray();
        Assert.Equal(2,times.Length);
        Assert.True(times[1]-times[0]>=interval-TimeSpan.FromMilliseconds(35));
        Assert.InRange(times[1]-await firstResponse.Task,TimeSpan.Zero,interval-TimeSpan.FromMilliseconds(120));
    }

    [Fact]
    public async Task NetEaseOriginalAndTranslationConsumersShareExactRecordingSearch()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var provider = new NetEaseTranslationProvider(new Handler(async token =>
        {
            Interlocked.Increment(ref calls); started.TrySetResult();
            await release.Task.WaitAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"code":200,"result":{"songs":[]}}""") };
        }), TimeSpan.Zero);
        using var foregroundCancellation = new CancellationTokenSource();
        var original = provider.LookupRecordingsAsync(Track, foregroundCancellation.Token);
        await started.Task;
        var translation = provider.LookupAsync(Track, default);
        foregroundCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => original);
        release.SetResult();
        Assert.Empty(await translation);
        Assert.Equal(1, calls);
        // A later caller gets a new attempt; an empty catalog is not a permanent success/failure cache.
        Assert.Empty(await provider.LookupAsync(Track, default));
        Assert.Equal(2, calls);
    }

    sealed class Handler(Func<CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>send(token);
    }
}
