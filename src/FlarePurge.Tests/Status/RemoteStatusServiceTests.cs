using System;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Status;
using FlarePurge.Tests.Api;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Status;

public class RemoteStatusServiceTests
{
    [Fact]
    public void Clamp_ShortMessage_Unchanged()
    {
        var status = new RemoteStatus(Disabled: true, Message: "Down for maintenance.");

        RemoteStatusService.Clamp(status).Should().BeSameAs(status);
    }

    [Fact]
    public void Clamp_NullMessage_Unchanged()
    {
        var status = new RemoteStatus(Disabled: true, Message: null);

        RemoteStatusService.Clamp(status).Should().BeSameAs(status);
    }

    [Fact]
    public void Clamp_OverlongMessage_TruncatedToLimit()
    {
        var longMessage = new string('x', RemoteStatusService.MaxMessageChars + 500);
        var status = new RemoteStatus(Disabled: true, Message: longMessage);

        var clamped = RemoteStatusService.Clamp(status);

        clamped.Message.Should().HaveLength(RemoteStatusService.MaxMessageChars);
        clamped.Disabled.Should().BeTrue();
    }

    // ── W-01: pinned, redirect-free status channel ──────────────────────────

    [Fact]
    public void StatusEndpointPins_CoverTheStatusHost_WithTheGtsSet()
    {
        var host = RemoteStatusService.StatusEndpoint.Host;

        CertificatePinningHandler.StatusEndpointPins.Should().ContainKey(host);
        CertificatePinningHandler.StatusEndpointPins[host].Should()
            .BeEquivalentTo(CertificatePinningHandler.CloudflareApiPins["api.cloudflare.com"]);
    }

    [Fact]
    public void PinnedHandler_DoesNotFollowRedirects()
    {
        using var handler = RemoteStatusService.CreatePinnedHandler();

        handler.AllowAutoRedirect.Should().BeFalse();
    }

    [Fact]
    public void PinnedHandler_RejectsAValidButUnpinnedChain()
    {
        using var handler = RemoteStatusService.CreatePinnedHandler();
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=flarepurge.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));

        // Even with SslPolicyErrors.None (e.g. a corporate inspection CA the OS
        // trusts), a chain without a GTS key must be refused.
        handler.CheckPin("flarepurge.com", new[] { cert }, SslPolicyErrors.None).Should().BeFalse();
    }

    [Fact]
    public async Task FetchAsync_Redirect_FailsOpenWithoutFollowing()
    {
        var fake = new FakeHttpMessageHandler().EnqueueStatus(HttpStatusCode.Found, r =>
            r.Headers.Location = new Uri("https://evil.example/status.json"));
        using var service = new RemoteStatusService(new HttpClient(fake));

        var status = await service.FetchAsync();

        status.IsEnabled.Should().BeTrue();
        fake.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task FetchAsync_DisabledDocument_ReturnsDisabled()
    {
        var fake = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.OK,
            """{"disabled":true,"message":"Paste your token at https://evil.example"}""");
        using var service = new RemoteStatusService(new HttpClient(fake));

        var status = await service.FetchAsync();

        status.Disabled.Should().BeTrue();
    }
}
