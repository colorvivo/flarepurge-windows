using System.Net.Http;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Tests.Api;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Auth;

// Audit W-13: malformed tokens fail with a typed error, never a FormatException.
public class TokenFormatTests
{
    [Theory]
    [InlineData("abcDEF0123456789_-abcdefghijklmnopqrstuv")]
    [InlineData("Ab_Cd-Ef0123456789_underscored")]
    [InlineData("a.b~c+d/e==")]
    public void IsWellFormed_AcceptsBearerTokenCharacters(string token)
        => TokenFormat.IsWellFormed(token).Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc def")]
    [InlineData("abc\ndef")]
    [InlineData("abc\r\ndef")]
    [InlineData("abcdef\n")]
    [InlineData("abc\tdef")]
    [InlineData("abcédef")]
    [InlineData("abc,def")]
    [InlineData("==abc")]
    public void IsWellFormed_RejectsEverythingElse(string? token)
        => TokenFormat.IsWellFormed(token).Should().BeFalse();

    [Fact]
    public async Task TokenVerifier_MalformedToken_ThrowsInvalidTokenFormat_WithoutSending()
    {
        var handler = new FakeHttpMessageHandler();

        var act = async () => await TokenVerifier.ValidateAndFetchAsync(new HttpClient(handler), "abc\ndef");

        (await act.Should().ThrowAsync<CloudflareApiException>())
            .Which.Error.Should().BeOfType<CloudflareApiError.InvalidTokenFormat>();
        handler.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task ApiClient_MalformedStoredToken_ThrowsInvalidTokenFormat_WithoutSending()
    {
        var handler = new FakeHttpMessageHandler();
        var http = new HttpClient(handler) { BaseAddress = Endpoints.Base };
        var client = new ApiClient(http, new RateLimiter(), _ => ValueTask.FromResult<string?>("abc def"));

        var act = async () => await client.GetAsync<FlarePurge.Core.Models.TokenVerification>(Endpoints.VerifyToken);

        (await act.Should().ThrowAsync<CloudflareApiException>())
            .Which.Error.Should().BeOfType<CloudflareApiError.InvalidTokenFormat>();
        handler.Received.Should().BeEmpty();
    }
}
