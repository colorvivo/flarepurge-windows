using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FlarePurge.Core.Services;
using FlarePurge.Core.Status;
using FlarePurge.Tests.Api;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Status;

public class KillSwitchTests
{
    private sealed class ScriptedStatusService : IRemoteStatusService
    {
        private readonly Queue<RemoteStatus?> _answers = new();
        public int Calls { get; private set; }

        public ScriptedStatusService Then(RemoteStatus? answer) { _answers.Enqueue(answer); return this; }

        public Task<RemoteStatus> FetchAsync(CancellationToken ct = default)
            => throw new NotSupportedException("KillSwitch must use TryFetchAsync");

        public Task<RemoteStatus?> TryFetchAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue() : null);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly RemoteStatus Disabled = new(Disabled: true);
    private static readonly RemoteStatus Enabled = RemoteStatus.Enabled;

    [Fact]
    public void StartsEnabled()
    {
        var ks = new KillSwitch(new ScriptedStatusService());

        ks.IsDisabled.Should().BeFalse();
        ks.Invoking(k => k.ThrowIfDisabled()).Should().NotThrow();
    }

    [Fact]
    public async Task DisabledAnswer_DisablesAndRaisesChangedOnce()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Disabled).Then(Disabled));
        var raised = 0;
        ks.Changed += (_, _) => raised++;

        (await ks.RefreshAsync(force: true)).Should().BeTrue();
        await ks.RefreshAsync(force: true);

        ks.IsDisabled.Should().BeTrue();
        raised.Should().Be(1);
    }

    [Fact]
    public async Task FailedFetch_KeepsLastKnownDisabledState()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Disabled).Then(null));

        await ks.RefreshAsync(force: true);
        await ks.RefreshAsync(force: true);

        ks.IsDisabled.Should().BeTrue();
    }

    [Fact]
    public async Task FailedFetch_FromCleanStart_StaysEnabled()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(null));

        (await ks.RefreshAsync(force: true)).Should().BeFalse();
    }

    [Fact]
    public async Task EnabledAnswer_ReEnablesAndRaisesChanged()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Disabled).Then(Enabled));
        var raised = 0;
        ks.Changed += (_, _) => raised++;

        await ks.RefreshAsync(force: true);
        await ks.RefreshAsync(force: true);

        ks.IsDisabled.Should().BeFalse();
        raised.Should().Be(2);
    }

    [Fact]
    public async Task UnforcedRefresh_IsRateLimited_ForceIsNot()
    {
        var time = new ManualTime();
        var service = new ScriptedStatusService().Then(Enabled).Then(Disabled).Then(Disabled);
        var ks = new KillSwitch(service, time);

        await ks.RefreshAsync();                      // first call always fetches
        time.Now += TimeSpan.FromMinutes(1);
        await ks.RefreshAsync();                      // within spacing: skipped
        service.Calls.Should().Be(1);
        ks.IsDisabled.Should().BeFalse();

        await ks.RefreshAsync(force: true);           // forced: fetches
        service.Calls.Should().Be(2);
        ks.IsDisabled.Should().BeTrue();

        time.Now += KillSwitch.MinRefreshSpacing;
        await ks.RefreshAsync();                      // spacing elapsed: fetches
        service.Calls.Should().Be(3);
    }

    [Fact]
    public async Task ThrowIfDisabled_ThrowsServiceDisabled()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Disabled));
        await ks.RefreshAsync(force: true);

        ks.Invoking(k => k.ThrowIfDisabled())
            .Should().Throw<CloudflareApiException>()
            .Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
    }

    [Fact]
    public async Task CacheService_WhenDisabled_RefusesEveryPurgeWithoutCallingTheApi()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Disabled));
        await ks.RefreshAsync(force: true);
        var client = new FakeApiClient();
        var svc = new CacheService(client, ks);

        var everything = async () => await svc.PurgeEverythingAsync("zone-a");
        var urls = async () => await svc.PurgeUrlsAsync("zone-a", new[] { "https://example.com/a" });
        var hosts = async () => await svc.PurgeHostsAsync("zone-a", new[] { "example.com" });

        (await everything.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        (await urls.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        (await hosts.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        client.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CacheService_WhenEnabled_Purges()
    {
        var ks = new KillSwitch(new ScriptedStatusService().Then(Enabled));
        await ks.RefreshAsync(force: true);
        var client = new FakeApiClient().EnqueuePost(
            new ApiResponse<CachePurgeResult>(true, [], [], new CachePurgeResult("p1"), null));

        var result = await new CacheService(client, ks).PurgeEverythingAsync("zone-a");

        result.Id.Should().Be("p1");
    }

    [Fact]
    public async Task RemoteStatusService_TryFetch_ReturnsNullOnServerErrorAndBadJson()
    {
        var fake = new FakeHttpMessageHandler()
            .EnqueueStatus(HttpStatusCode.InternalServerError)
            .EnqueueJson(HttpStatusCode.OK, "{not json");
        using var service = new RemoteStatusService(new HttpClient(fake));

        (await service.TryFetchAsync()).Should().BeNull();
        (await service.TryFetchAsync()).Should().BeNull();
    }
}
