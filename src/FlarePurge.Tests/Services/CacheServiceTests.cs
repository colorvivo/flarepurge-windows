using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;
using FlarePurge.Tests.Api;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Services;

public class CacheServiceTests
{
    private static ApiResponse<CachePurgeResult> Ok(string id) =>
        new(Success: true, Errors: [], Messages: [], Result: new CachePurgeResult(id), ResultInfo: null);

    [Fact]
    public async Task PurgeEverythingAsync_PostsEverythingRequest()
    {
        var client = new FakeApiClient().EnqueuePost(Ok("p1"));
        var svc = new CacheService(client);

        var result = await svc.PurgeEverythingAsync("zone-a");

        result.Id.Should().Be("p1");
        var call = client.Calls.Should().ContainSingle().Subject;
        call.Path.Should().EndWith("/zones/zone-a/purge_cache");
        call.Body.Should().BeOfType<CachePurgeRequest>()
            .Which.PurgeEverything.Should().BeTrue();
    }

    [Fact]
    public async Task PurgeEverythingAsync_NullResult_ThrowsDecoding()
    {
        var client = new FakeApiClient().EnqueuePost(
            new ApiResponse<CachePurgeResult>(true, [], [], null, null));
        var svc = new CacheService(client);

        var act = async () => await svc.PurgeEverythingAsync("z");

        var ex = (await act.Should().ThrowAsync<CloudflareApiException>()).Which;
        ex.Error.Should().BeOfType<CloudflareApiError.Decoding>();
    }

    [Fact]
    public async Task PurgeHostsAsync_PostsFromHostsRequest()
    {
        var client = new FakeApiClient().EnqueuePost(Ok("p"));
        var svc = new CacheService(client);

        await svc.PurgeHostsAsync("zone-a", ["cdn.example.com", "api.example.com"]);

        var body = client.Calls.Single().Body.Should().BeOfType<CachePurgeRequest>().Subject;
        body.Hosts.Should().BeEquivalentTo(new[] { "cdn.example.com", "api.example.com" });
        body.PurgeEverything.Should().BeNull();
        body.Files.Should().BeNull();
    }

    [Fact]
    public async Task PurgeHostsAsync_EmptyList_ThrowsUnknown()
    {
        var svc = new CacheService(new FakeApiClient());

        var act = async () => await svc.PurgeHostsAsync("z", []);

        var ex = (await act.Should().ThrowAsync<CloudflareApiException>()).Which;
        ex.Error.Should().BeOfType<CloudflareApiError.Unknown>();
    }

    // F7: 100 items per request on every plan.
    [Fact]
    public async Task PurgeUrlsAsync_101Urls_TwoRequests()
    {
        var client = new FakeApiClient().EnqueuePost(Ok("p0")).EnqueuePost(Ok("p1"));
        var svc = new CacheService(client);

        var urls = Enumerable.Range(1, 101).Select(i => $"https://example.com/{i}").ToArray();
        var result = await svc.PurgeUrlsAsync("zone", urls);

        client.Calls.Should().HaveCount(2);
        client.Calls.Should().OnlyContain(c => c.Once, "rate limits must reach the runner, not be retried silently");
        ((CachePurgeRequest)client.Calls[0].Body!).Files.Should().HaveCount(100);
        ((CachePurgeRequest)client.Calls[1].Body!).Files.Should().Equal("https://example.com/101");
        result.Chunks.Select(c => c.UrlCount).Should().Equal(100, 1);
        result.IsFullSuccess.Should().BeTrue();
        result.FirstPurgeId.Should().Be("p0");
        result.PendingItems.Should().BeEmpty();
    }

    [Fact]
    public async Task PurgeHostsAsync_150Hosts_TwoRequests()
    {
        var client = new FakeApiClient().EnqueuePost(Ok("h0")).EnqueuePost(Ok("h1"));
        var svc = new CacheService(client);

        var hosts = Enumerable.Range(1, 150).Select(i => $"h{i}.example.com").ToArray();
        var result = await svc.PurgeHostsAsync("zone", hosts);

        client.Calls.Select(c => ((CachePurgeRequest)c.Body!).Hosts!.Count).Should().Equal(100, 50);
        result.IsFullSuccess.Should().BeTrue();
    }

    // A failure stops the run; what was not purged is kept so it can be sent again.
    [Fact]
    public async Task PurgeUrlsAsync_Failure_StopsAndKeepsPendingItems()
    {
        var client = new FakeApiClient()
            .EnqueuePost(Ok("p0"))
            .EnqueueFailure(new CloudflareApiError.Forbidden(null));
        var svc = new CacheService(client);

        var urls = Enumerable.Range(1, 250).Select(i => $"https://example.com/{i}").ToArray();
        var result = await svc.PurgeUrlsAsync("zone", urls);

        client.Calls.Should().HaveCount(2);
        result.Chunks.Should().HaveCount(3);
        result.SuccessCount.Should().Be(1);
        result.IsFullSuccess.Should().BeFalse();
        result.Cancelled.Should().BeFalse();
        result.FirstFailure.Should().BeOfType<CloudflareApiError.Forbidden>();
        result.PendingItems.Should().Equal(urls.Skip(100));
        result.PurgedItemCount.Should().Be(100);
    }

    // F6: a 429 waits (countdown) and resends instead of failing.
    [Fact]
    public async Task PurgeEverythingAsync_RateLimited_WaitsThenSucceeds()
    {
        var client = new FakeApiClient()
            .EnqueueFailure(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(3)))
            .EnqueuePost(Ok("after-wait"));
        var waited = new List<TimeSpan>();
        var svc = new CacheService(client, delay: (d, _) => { waited.Add(d); return Task.CompletedTask; });
        var reports = new List<PurgeProgress>();

        var result = await svc.PurgeEverythingAsync("zone", default, new SyncProgress(reports));

        result.Id.Should().Be("after-wait");
        waited.Sum(w => w.TotalSeconds).Should().Be(3);
        reports.OfType<PurgeProgress.Waiting>().Select(w => (int)w.Remaining.TotalSeconds).Should().Equal(3, 2, 1);
    }

    [Fact]
    public async Task PurgeEverythingAsync_CancelledWhileWaiting_ThrowsCancelled()
    {
        var client = new FakeApiClient().EnqueueFailure(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(30)));
        using var cts = new CancellationTokenSource();
        var svc = new CacheService(client, delay: (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });

        var act = async () => await svc.PurgeEverythingAsync("zone", cts.Token);

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.Cancelled>();
        client.Calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task PurgeUrlsAsync_CancelledWhileWaiting_ReportsCancelledWithPending()
    {
        var client = new FakeApiClient()
            .EnqueuePost(Ok("p0"))
            .EnqueueFailure(new CloudflareApiError.RateLimited(null));
        using var cts = new CancellationTokenSource();
        var svc = new CacheService(client, delay: (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });

        var urls = Enumerable.Range(1, 120).Select(i => $"https://example.com/{i}").ToArray();
        var result = await svc.PurgeUrlsAsync("zone", urls, cts.Token);

        result.Cancelled.Should().BeTrue();
        result.IsFullSuccess.Should().BeFalse();
        result.FirstFailure.Should().BeNull("a cancel is not an error to explain");
        result.PendingItems.Should().HaveCount(20);
    }

    private sealed class SyncProgress(List<PurgeProgress> sink) : IProgress<PurgeProgress>
    {
        public void Report(PurgeProgress value) => sink.Add(value);
    }

    [Fact]
    public async Task PurgeUrlsAsync_EmptyList_ThrowsUnknown()
    {
        var svc = new CacheService(new FakeApiClient());

        var act = async () => await svc.PurgeUrlsAsync("z", []);

        var ex = (await act.Should().ThrowAsync<CloudflareApiException>()).Which;
        ex.Error.Should().BeOfType<CloudflareApiError.Unknown>();
    }

    [Fact]
    public async Task PurgeUrlsAsync_SingleChunkBelowMax_SendsOneCall()
    {
        var client = new FakeApiClient().EnqueuePost(Ok("p"));
        var svc = new CacheService(client);

        var result = await svc.PurgeUrlsAsync("z", ["https://a.com/1", "https://a.com/2"]);

        result.Chunks.Should().ContainSingle().Which.UrlCount.Should().Be(2);
        client.Calls.Should().HaveCount(1);
    }
}
