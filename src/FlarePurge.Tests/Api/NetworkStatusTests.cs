using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FlarePurge.Core.Net;
using FluentAssertions;
using Windows.Networking.Connectivity;
using Xunit;

namespace FlarePurge.Tests.Api;

public class NetworkStatusTests
{
    private sealed class FakeNetwork(Connectivity current) : INetworkStatus
    {
        public Connectivity Current { get; set; } = current;
        public event EventHandler? Changed { add { } remove { } }
    }

    private static readonly RateLimiterConfig Fast = new(
        MaxRetries: 3, BaseDelay: TimeSpan.FromMilliseconds(1), MaxDelay: TimeSpan.FromMilliseconds(2), JitterMin: 0, JitterMax: 0);

    private static ApiClient Build(FakeHttpMessageHandler handler, Connectivity connectivity)
        => new(new HttpClient(handler), new RateLimiter(Fast, new Random(1)),
            _ => ValueTask.FromResult<string?>("t"), new FakeNetwork(connectivity));

    private static FakeHttpMessageHandler DnsFailures(int n)
    {
        var handler = new FakeHttpMessageHandler();
        for (var i = 0; i < n; i++)
            handler.EnqueueException(new HttpRequestException("dns", new SocketException((int)SocketError.HostNotFound)));
        return handler;
    }

    [Fact]
    public async Task Offline_FailsAtOnce_WithoutSendingAnything()
    {
        var handler = new FakeHttpMessageHandler();

        var act = () => Build(handler, Connectivity.Offline).GetAsync<Zone[]>(Endpoints.Zones);

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error
            .Should().BeOfType<CloudflareApiError.NetworkUnavailable>();
        handler.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task Offline_PurgeFailsAtOnce()
    {
        var handler = new FakeHttpMessageHandler();

        var act = () => Build(handler, Connectivity.Offline).PostOnceAsync<CachePurgeRequest, CachePurgeResult>(
            Endpoints.PurgeCache("0123456789abcdef0123456789abcdef"), CachePurgeRequest.Everything);

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error
            .Should().BeOfType<CloudflareApiError.NetworkUnavailable>();
        handler.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task NoInternet_TriesOnce_WithoutRetries()
    {
        var handler = DnsFailures(4);

        var act = () => Build(handler, Connectivity.NoInternet).GetAsync<Zone[]>(Endpoints.Zones);

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error
            .Should().BeOfType<CloudflareApiError.NetworkUnavailable>();
        handler.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task Online_KeepsTheUsualRetries()
    {
        var handler = DnsFailures(4);

        var act = () => Build(handler, Connectivity.Online).GetAsync<Zone[]>(Endpoints.Zones);

        await act.Should().ThrowAsync<CloudflareApiException>();
        handler.Received.Should().HaveCount(Fast.MaxRetries + 1);
    }

    [Fact]
    public async Task NoInternet_StillSendsTheRequest()
    {
        // Windows' internet probe can be wrong behind a proxy: the request is tried.
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.OK,
            """{"success":true,"errors":[],"messages":[],"result":[]}""");

        var response = await Build(handler, Connectivity.NoInternet).GetAsync<Zone[]>(Endpoints.Zones);

        response.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData(NetworkConnectivityLevel.InternetAccess, new NetworkConnectivityLevel[0], Connectivity.Online)]
    [InlineData(null, new[] { NetworkConnectivityLevel.InternetAccess }, Connectivity.Online)]
    [InlineData(NetworkConnectivityLevel.LocalAccess, new[] { NetworkConnectivityLevel.LocalAccess }, Connectivity.NoInternet)]
    [InlineData(NetworkConnectivityLevel.ConstrainedInternetAccess, new NetworkConnectivityLevel[0], Connectivity.NoInternet)]
    [InlineData(null, new[] { NetworkConnectivityLevel.LocalAccess }, Connectivity.NoInternet)]
    [InlineData(null, new[] { NetworkConnectivityLevel.None }, Connectivity.Offline)]
    [InlineData(null, new NetworkConnectivityLevel[0], Connectivity.Offline)]
    [InlineData(NetworkConnectivityLevel.None, new[] { NetworkConnectivityLevel.None }, Connectivity.Offline)]
    public void Classify(NetworkConnectivityLevel? internet, NetworkConnectivityLevel[] all, Connectivity expected)
        => WindowsNetworkStatus.Classify(internet, all).Should().Be(expected);

    [Fact]
    public void WindowsNetworkStatus_ReadsWithoutThrowing()
    {
        using var status = new WindowsNetworkStatus();
        Enum.IsDefined(status.Current).Should().BeTrue();
    }
}
