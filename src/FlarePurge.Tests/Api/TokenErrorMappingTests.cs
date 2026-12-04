using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Api;

/// <summary>
/// The same bad token must give the same message everywhere (wizard, zone list,
/// purge). Bodies are what api.cloudflare.com answers to a made-up token
/// (checked 2026-12-04): verify 401/1000, /zones and /accounts 403/9109,
/// purge 401/10000.
/// </summary>
public class TokenErrorMappingTests
{
    private const string ZoneId = "0123456789abcdef0123456789abcdef";
    private const string Verify401 = """{"success":false,"errors":[{"code":1000,"message":"Invalid API Token"}],"messages":[],"result":null}""";
    private const string Zones403 = """{"success":false,"errors":[{"code":9109,"message":"Invalid access token"}],"messages":[],"result":null}""";
    private const string Purge401 = """{"result":null,"success":false,"errors":[{"code":10000,"message":"Authentication error"}],"messages":[]}""";
    private const string Perm403 = """{"success":false,"errors":[{"code":9109,"message":"Unauthorized to access requested resource"}],"messages":[],"result":null}""";

    private static string VerifyOk(string status)
        => """{"success":true,"errors":[],"messages":[],"result":{"id":"t","status":"STATUS"}}""".Replace("STATUS", status);

    private static ApiClient Build(FakeHttpMessageHandler handler, string? token = "bad-token")
        => new(new HttpClient(handler), new RateLimiter(), _ => ValueTask.FromResult(token));

    private static async Task<CloudflareApiError> ErrorOf(Func<Task> act)
        => (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error;

    [Fact]
    public async Task Wizard_Verify401_IsInvalid()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.Unauthorized, Verify401);

        var error = await ErrorOf(() => Build(handler).GetAsync<TokenVerification>(Endpoints.VerifyToken));

        error.Should().Be(new CloudflareApiError.Unauthorized(TokenProblem.Invalid));
        handler.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task ZoneList_403_9109_WithTokenRejectedByVerify_IsInvalid()
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, Zones403)
            .EnqueueJson(HttpStatusCode.Unauthorized, Verify401);

        var error = await ErrorOf(() => Build(handler).GetAsync<Zone[]>(Endpoints.Zones));

        error.Should().Be(new CloudflareApiError.Unauthorized(TokenProblem.Invalid));
        handler.Received.Should().HaveCount(2);
        handler.Received[1].RequestUri!.AbsolutePath.Should().EndWith(Endpoints.VerifyToken);
        handler.Received[1].Headers.Authorization!.Parameter.Should().Be("bad-token");
    }

    [Fact]
    public async Task Purge_401_10000_IsInvalid_NotExpired()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.Unauthorized, Purge401);

        var error = await ErrorOf(() => Build(handler).PostOnceAsync<CachePurgeRequest, CachePurgeResult>(
            Endpoints.PurgeCache(ZoneId), CachePurgeRequest.Everything));

        error.Should().Be(new CloudflareApiError.Unauthorized(TokenProblem.Invalid));
    }

    [Fact]
    public async Task AllThreeScreens_ShowTheSameMessage()
    {
        var wizard = await ErrorOf(() => Build(new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Unauthorized, Verify401)).GetAsync<TokenVerification>(Endpoints.VerifyToken));
        var list = await ErrorOf(() => Build(new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, Zones403)
            .EnqueueJson(HttpStatusCode.Unauthorized, Verify401)).GetAsync<Zone[]>(Endpoints.Zones));
        var purge = await ErrorOf(() => Build(new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Unauthorized, Purge401)).PostOnceAsync<CachePurgeRequest, CachePurgeResult>(
                Endpoints.PurgeCache(ZoneId), CachePurgeRequest.Everything));

        list.UserMessage.Should().Be(wizard.UserMessage);
        purge.UserMessage.Should().Be(wizard.UserMessage);
    }

    [Fact]
    public async Task Real403_WithActiveToken_StaysAPermissionError()
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, Perm403)
            .EnqueueJson(HttpStatusCode.OK, VerifyOk("active"));

        var error = await ErrorOf(() => Build(handler).GetAsync<Zone[]>(Endpoints.Zones));

        error.Should().BeOfType<CloudflareApiError.Forbidden>();
    }

    [Theory]
    [InlineData("expired", TokenProblem.Expired)]
    [InlineData("disabled", TokenProblem.Revoked)]
    public async Task Forbidden_WithInactiveToken_SaysWhy(string status, TokenProblem expected)
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, Zones403)
            .EnqueueJson(HttpStatusCode.OK, VerifyOk(status));

        var error = await ErrorOf(() => Build(handler).GetAsync<Zone[]>(Endpoints.Zones));

        error.Should().Be(new CloudflareApiError.Unauthorized(expected));
    }

    [Fact]
    public async Task Forbidden_WhenTheCheckFails_StaysAPermissionError()
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, Perm403)
            .EnqueueException(new HttpRequestException("dns"));

        var error = await ErrorOf(() => Build(handler).GetAsync<Zone[]>(Endpoints.Zones));

        error.Should().BeOfType<CloudflareApiError.Forbidden>();
    }

    [Fact]
    public async Task Forbidden_WithoutToken_IsNotChecked()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.Forbidden, Perm403);

        var error = await ErrorOf(() => Build(handler, token: null).GetAsync<Zone[]>(Endpoints.Zones));

        error.Should().BeOfType<CloudflareApiError.Forbidden>();
        handler.Received.Should().ContainSingle();
    }

    [Theory]
    [InlineData("active", null)]
    [InlineData("expired", TokenProblem.Expired)]
    [InlineData("disabled", TokenProblem.Revoked)]
    [InlineData("something-new", null)]
    [InlineData(null, null)]
    public void TokenProblemFor_Status(string? status, TokenProblem? expected)
        => ApiClient.TokenProblemFor(status).Should().Be(expected);
}
