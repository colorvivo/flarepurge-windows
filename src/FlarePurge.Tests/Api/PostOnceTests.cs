using System.Linq;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Api;

/// <summary>Single-attempt POST and the purge rate-limit error mapping.</summary>
public class PostOnceTests
{
    private static ApiClient Build(FakeHttpMessageHandler handler)
        => new(new HttpClient(handler), new RateLimiter(new RateLimiterConfig(3, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2), 0, 0), new Random(1)),
            _ => ValueTask.FromResult<string?>("test-token"));

    private const string Ok = """{"success":true,"errors":[],"messages":[],"result":{"id":"abc"}}""";

    [Fact]
    public async Task PostOnce_429_ThrowsAtOnce_WithRetryAfter()
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueStatus(HttpStatusCode.TooManyRequests, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12)))
            .EnqueueJson(HttpStatusCode.OK, Ok);
        var client = Build(handler);

        var act = async () => await client.PostOnceAsync<CachePurgeRequest, CachePurgeResult>("/zones/z1/purge_cache", CachePurgeRequest.Everything);

        var ex = (await act.Should().ThrowAsync<CloudflareApiException>()).Which;
        ex.Error.Should().Be(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(12)));
        handler.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task PostOnce_Success_SendsBearerAndBody()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.OK, Ok);
        var client = Build(handler);

        var response = await client.PostOnceAsync<CachePurgeRequest, CachePurgeResult>("/zones/z1/purge_cache", CachePurgeRequest.Everything);

        response.Result!.Id.Should().Be("abc");
        handler.Received[0].Method.Should().Be(HttpMethod.Post);
        handler.Received[0].Headers.Authorization!.Parameter.Should().Be("test-token");
        handler.ReceivedBodies[0].Should().Contain("\"purge_everything\":true");
    }

    // https://developers.cloudflare.com/api/resources/cache/methods/purge/ documents
    // code 1134 "Unable to purge, rate limit reached" with a 4xx status.
    [Fact]
    public async Task Code1134_On4xx_MapsToRateLimited()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"success":false,"errors":[{"code":1134,"message":"Unable to purge, rate limit reached. Please wait and consider throttling your request speed"}],"messages":[],"result":null}""");
        var client = Build(handler);

        var act = async () => await client.PostOnceAsync<CachePurgeRequest, CachePurgeResult>("/zones/z1/purge_cache", CachePurgeRequest.Everything);

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error
            .Should().BeOfType<CloudflareApiError.RateLimited>();
    }

    [Fact]
    public async Task OtherCode_On400_StaysUnknown()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"success":false,"errors":[{"code":1092,"message":"Request cannot contain purge_everything and any of files"}],"messages":[],"result":null}""");
        var client = Build(handler);

        var act = async () => await client.PostOnceAsync<CachePurgeRequest, CachePurgeResult>("/zones/z1/purge_cache", CachePurgeRequest.Everything);

        var error = (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error;
        error.Should().BeOfType<CloudflareApiError.Unknown>()
            .Which.Detail.Should().Contain("HTTP 400");
    }

    private sealed record RawAnswer(
        [property: System.Text.Json.Serialization.JsonPropertyName("data")] System.Text.Json.JsonElement? Data,
        [property: System.Text.Json.Serialization.JsonPropertyName("errors")] System.Text.Json.JsonElement? Errors);

    // GraphQL answers are not wrapped in the v4 envelope and can carry errors
    // with HTTP 200: https://developers.cloudflare.com/analytics/graphql-api/errors/
    [Fact]
    public async Task PostRawOnce_ReturnsTheBodyAsSent()
    {
        var handler = new FakeHttpMessageHandler().EnqueueJson(HttpStatusCode.OK,
            """{"data":null,"errors":[{"message":"zones are not authorized","path":["viewer","zones","0"]}]}""");
        var client = Build(handler);

        var answer = await client.PostRawOnceAsync<object, RawAnswer>("/graphql", new { query = "{}" });

        answer.Errors!.Value[0].GetProperty("message").GetString().Should().Contain("not authorized");
        handler.Received.Should().ContainSingle();
        handler.Received[0].RequestUri!.AbsolutePath.Should().EndWith("/graphql");
        handler.Received[0].Headers.Authorization!.Parameter.Should().Be("test-token");
    }

    [Fact]
    public async Task PostRawOnce_403_IsForbidden_AndNotRetried()
    {
        var handler = new FakeHttpMessageHandler()
            .EnqueueJson(HttpStatusCode.Forbidden, """{"data":null,"errors":[{"message":"not authorized for that account"}]}""")
            .EnqueueJson(HttpStatusCode.OK, "{}");
        var client = Build(handler);

        var act = async () => await client.PostRawOnceAsync<object, RawAnswer>("/graphql", new { query = "{}" });

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.Forbidden>();
        // Sent once; the only other request is the token check that tells a bad
        // token from a missing permission (it answers nothing useful here).
        handler.Received.Where(r => r.RequestUri!.AbsolutePath.EndsWith("/graphql")).Should().ContainSingle();
        handler.Received.Should().HaveCount(2);
        handler.Received[1].RequestUri!.AbsolutePath.Should().EndWith(Endpoints.VerifyToken);
    }
}
