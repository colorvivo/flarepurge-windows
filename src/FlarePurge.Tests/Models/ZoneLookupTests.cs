using System.Linq;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Models;

/// <summary>R1: pasting a URL finds its zone (local matching only).</summary>
public class ZoneLookupTests
{
    private sealed record Z(string Name, string Account);

    private static readonly Z[] Zones =
    [
        new("example.com", "A"),
        new("shop.example.com", "B"),
        new("example.co.uk", "A"),
        new("xn--bcher-kva.de", "B"), // bücher.de
        new("other.org", "B"),
    ];

    private static string? Match(string input)
        => ZoneLookup.Parse(input) is { } a ? ZoneLookup.Match(a.Host, Zones, z => z.Name)?.Name : null;

    [Theory]
    [InlineData("https://www.example.com/path?q=1", "example.com")]
    [InlineData("https://example.com", "example.com")]
    [InlineData("http://EXAMPLE.com./a", "example.com")]                 // case, trailing dot
    [InlineData("https://www.example.com:8443/a", "example.com")]        // port
    [InlineData("https://cart.shop.example.com/x", "shop.example.com")]  // longest match wins
    [InlineData("shop.example.com/item/42", "shop.example.com")]         // no scheme
    [InlineData("www.example.co.uk", "example.co.uk")]
    [InlineData("https://bücher.de/neu", "xn--bcher-kva.de")]           // IDN typed in Unicode
    [InlineData("https://www.xn--bcher-kva.de/", "xn--bcher-kva.de")]   // IDN in punycode
    public void Parse_And_Match(string input, string expected) => Match(input).Should().Be(expected);

    [Theory]
    [InlineData("https://notexample.com/")]   // label boundary: not a subdomain of example.com
    [InlineData("https://example.net/")]
    [InlineData("https://co.uk/")]
    public void NoMatch(string input) => Match(input).Should().BeNull();

    [Theory]
    [InlineData("")]
    [InlineData("example")]           // a plain search word
    [InlineData("color vivo.com")]    // spaces
    [InlineData("ftp://example.com/")]
    [InlineData("https://192.168.1.1/")]
    [InlineData("user@example.com")]  // an e-mail address
    public void Parse_RejectsNonAddresses(string input) => ZoneLookup.Parse(input).Should().BeNull();

    [Fact]
    public void Parse_UrlOnlyWhenTheInputIsOne()
    {
        ZoneLookup.Parse("www.example.com")!.Url.Should().BeNull("a bare host is not a URL to purge");
        ZoneLookup.Parse("https://www.example.com/a")!.Url.Should().Be("https://www.example.com/a");
        ZoneLookup.Parse("www.example.com/a")!.Url.Should().Be("https://www.example.com/a");
        ZoneLookup.Parse("https://Www.Example.com./a")!.Host.Should().Be("www.example.com");
    }

    [Fact]
    public void Match_EqualNames_FirstListedWins()
    {
        var zones = new[] { new Z("example.com", "active"), new Z("example.com", "other") };
        ZoneLookup.Match("www.example.com", zones, z => z.Name)!.Account.Should().Be("active");
    }

    [Fact]
    public void Match_ZoneNameInUnicode_MatchesPunycodeHost()
    {
        var zones = new[] { new Z("bücher.de", "A") };
        ZoneLookup.Match("xn--bcher-kva.de", zones, z => z.Name).Should().NotBeNull();
    }
}
