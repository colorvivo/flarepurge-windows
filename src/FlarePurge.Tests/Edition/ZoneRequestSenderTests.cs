using System;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Models;
using FlarePurge.Core.Status;
using FlarePurge.Tests.Api;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Edition;

public class ZoneRequestSenderTests
{
    private sealed class Switch(bool disabled) : IKillSwitch
    {
        public bool IsDisabled => disabled;
        public event EventHandler? Changed { add { } remove { } }
        public void ThrowIfDisabled()
        {
            if (disabled) throw new CloudflareApiException(new CloudflareApiError.ServiceDisabled());
        }
    }

    private static ApiResponse<CachePurgeResult> Ok(string id) => new(true, [], [], new CachePurgeResult(id), null);

    [Fact]
    public async Task Posts_Once_ToTheZoneOperationPath()
    {
        var api = new FakeApiClient().EnqueuePost(Ok("id1"));
        var sender = new ZoneRequestSender(api, new Switch(false));

        var response = await sender.PostOnceAsync<object, CachePurgeResult>("zone1", "some_operation", new { a = 1 });

        response.Result!.Id.Should().Be("id1");
        api.Calls.Should().ContainSingle();
        api.Calls[0].Path.Should().Be("/zones/zone1/some_operation");
        api.Calls[0].Once.Should().BeTrue();
    }

    [Fact]
    public async Task KillSwitch_On_SendsNothing()
    {
        var api = new FakeApiClient();
        var sender = new ZoneRequestSender(api, new Switch(true));

        var act = async () => await sender.PostOnceAsync<object, CachePurgeResult>("zone1", "op", new { });

        (await act.Should().ThrowAsync<CloudflareApiException>()).Which.Error
            .Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        api.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("zone1", "../accounts")]
    [InlineData("zone1", "a/b")]
    [InlineData("zone1", "")]
    [InlineData("../z", "op")]
    [InlineData("z?x=1", "op")]
    public async Task UnsafePathParts_AreRejected(string zoneId, string operation)
    {
        var api = new FakeApiClient();
        var sender = new ZoneRequestSender(api, new Switch(false));

        var act = async () => await sender.PostOnceAsync<object, CachePurgeResult>(zoneId, operation, new { });

        await act.Should().ThrowAsync<ArgumentException>();
        api.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, "/zones/zone1")]
    [InlineData("", "/zones/zone1")]
    [InlineData("settings/some_setting", "/zones/zone1/settings/some_setting")]
    [InlineData("cache/some_value", "/zones/zone1/cache/some_value")]
    public async Task Get_ReadsTheZoneResourcePath(string? subPath, string expected)
    {
        var api = new FakeApiClient().EnqueueGet(Ok("x"));
        var sender = new ZoneRequestSender(api, new Switch(false));

        await sender.GetAsync<CachePurgeResult>("zone1", subPath, [("status", "active")]);

        api.Calls.Should().ContainSingle();
        api.Calls[0].Method.Should().Be(System.Net.Http.HttpMethod.Get);
        api.Calls[0].Path.Should().Be(expected);
        api.Calls[0].Query.Should().ContainSingle().Which.Should().Be(("status", "active"));
    }

    [Theory]
    [InlineData("zone1", "../accounts")]
    [InlineData("zone1", "settings/../../user")]
    [InlineData("zone1", "settings//x")]
    [InlineData("zone1", "settings/x?y=1")]
    [InlineData("zone1", "settings/%2F")]
    [InlineData("../z", "settings")]
    public async Task Get_UnsafePaths_AreRejected(string zoneId, string subPath)
    {
        var api = new FakeApiClient();
        var sender = new ZoneRequestSender(api, new Switch(false));

        var act = async () => await sender.GetAsync<CachePurgeResult>(zoneId, subPath);

        await act.Should().ThrowAsync<ArgumentException>();
        api.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_And_GraphQL_HonourTheKillSwitch()
    {
        var api = new FakeApiClient();
        var sender = new ZoneRequestSender(api, new Switch(true));

        var get = async () => await sender.GetAsync<CachePurgeResult>("zone1", "settings");
        var gql = async () => await sender.PostGraphQLOnceAsync<object, object>(new { query = "{}" });

        (await get.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        (await gql.Should().ThrowAsync<CloudflareApiException>()).Which.Error.Should().BeOfType<CloudflareApiError.ServiceDisabled>();
        api.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task GraphQL_PostsOnce_ToTheGraphQLPath()
    {
        var api = new FakeApiClient().EnqueueRaw<object>("answer");
        var sender = new ZoneRequestSender(api, new Switch(false));

        var answer = await sender.PostGraphQLOnceAsync<object, object>(new { query = "{ viewer { zones { __typename } } }" });

        answer.Should().Be("answer");
        api.Calls.Should().ContainSingle();
        api.Calls[0].Path.Should().Be("/graphql");
        api.Calls[0].Once.Should().BeTrue();
    }
}
