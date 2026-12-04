using System.Linq;
using FlarePurge.Core.Links;
using FlarePurge.Core.Purge;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Links;

public class DeepLinkParserTests
{
    private const string ZoneId = "023e105f4ecef8ad9ca31a8372d0c353";

    [Theory]
    [InlineData("flarepurge://zone/" + ZoneId)]
    [InlineData("flarepurge://zone/" + ZoneId + "/")]
    [InlineData("flarepurge://zone?id=" + ZoneId)]
    [InlineData("FLAREPURGE://Zone/" + ZoneId)]
    public void OpenZone(string link)
        => DeepLinkParser.Parse(link).Should().Be(new DeepLink.OpenZone(ZoneId));

    [Fact]
    public void PurgeUrl_WithAndWithoutZone()
    {
        var url = "https://www.example.com/blog/post?a=1&b=2";
        var built = DeepLinkParser.Purge(url, ZoneId);
        DeepLinkParser.Parse(built).Should().Be(new DeepLink.PurgeUrl(url, ZoneId));
        DeepLinkParser.Parse(DeepLinkParser.Purge(url)).Should().Be(new DeepLink.PurgeUrl(url, null));
    }

    [Fact]
    public void OtherRoutes_GoToTheEdition_WithSegmentsAndParameters()
    {
        var link = DeepLinkParser.Parse("flarepurge://template/abc123?run=1");
        var other = link.Should().BeOfType<DeepLink.Other>().Subject;
        other.Route.Should().Be("template");
        other.Segments.Should().Equal("abc123");
        other.Parameters.Should().ContainKey("run").WhoseValue.Should().Be("1");
        DeepLinkParser.Parse("flarepurge://health").Should().BeOfType<DeepLink.Other>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/")]
    [InlineData("flarepurge:zone/" + ZoneId)]
    [InlineData("otherapp://zone/" + ZoneId)]
    [InlineData("flarepurge://zone/123")]                                  // not a zone id
    [InlineData("flarepurge://zone/" + ZoneId + "x")]
    [InlineData("flarepurge://zone/023E105F4ECEF8AD9CA31A8372D0C353")]     // upper case
    [InlineData("flarepurge://zone/zone-colorvivo")]                       // demo id outside demo
    [InlineData("flarepurge://zone/" + ZoneId + "?id=" + ZoneId)]          // both forms
    [InlineData("flarepurge://zone/../" + ZoneId)]
    [InlineData("flarepurge://zone/%2e%2e")]
    [InlineData("flarepurge://purge?url=javascript:alert(1)")]
    [InlineData("flarepurge://purge?url=file:///C:/Windows/win.ini")]
    [InlineData("flarepurge://purge?url=ftp://example.com/a")]
    [InlineData("flarepurge://purge?url=https://user:pass@example.com/")]
    [InlineData("flarepurge://purge?url=https://localhost/")]
    [InlineData("flarepurge://purge?url=https://127.0.0.1/")]
    [InlineData("flarepurge://purge?url=/relative/path")]
    [InlineData("flarepurge://purge?url=https%3A%2F%2Fexample.com%2Fa%20b")]  // space inside
    [InlineData("flarepurge://purge")]
    [InlineData("flarepurge://purge?url=https://example.com/&url=https://example.org/")]
    [InlineData("flarepurge://purge?url=https://example.com/&zone=nothex")]
    [InlineData("flarepurge://purge?url=https://example.com/&extra=1")]
    [InlineData("flarepurge://zone/" + ZoneId + "#frag")]
    [InlineData("flarepurge://zone/ " + ZoneId)]
    [InlineData("flarepurge://Bad_Route!/x")]
    [InlineData("flarepurge://template/a/b/c/d/e")]                         // too many segments
    [InlineData("flarepurge://template?=1")]
    [InlineData("flarepurge://template?a=")]
    [InlineData("flarepurge://template?a=%zz")]
    [InlineData("flarepurge://template?a=%00")]
    public void Rejects(string? link) => DeepLinkParser.Parse(link).Should().BeNull();

    [Fact]
    public void Rejects_OversizedInput()
    {
        DeepLinkParser.Parse("flarepurge://purge?url=https://example.com/" + new string('a', 5000)).Should().BeNull();
        DeepLinkParser.Parse("flarepurge://purge?url=https://example.com/" + new string('a', 2100)).Should().BeNull();
        DeepLinkParser.Parse("flarepurge://template/" + new string('a', 65)).Should().BeNull();
        var many = string.Join("&", Enumerable.Range(0, 12).Select(i => $"k{i}=v"));
        DeepLinkParser.Parse("flarepurge://template?" + many).Should().BeNull();
    }

    [Fact]
    public void DemoIds_OnlyWhenAllowed()
    {
        DeepLinkParser.Parse("flarepurge://zone/zone-colorvivo", allowDemoIds: true)
            .Should().Be(new DeepLink.OpenZone("zone-colorvivo"));
        DeepLinkParser.IsZoneId("zone-../x", allowDemoIds: true).Should().BeFalse();
    }

    [Fact]
    public void Source_IsOnlyTrustedForTheAppsOwnLinks()
    {
        var link = DeepLinkParser.Zone(ZoneId, PurgeSource.JumpList);
        DeepLinkParser.Parse(link, trustSource: true)!.Source.Should().Be(PurgeSource.JumpList);
        // An outside link cannot pretend to come from somewhere else.
        DeepLinkParser.Parse(link, trustSource: false)!.Source.Should().Be(PurgeSource.DeepLink);
        DeepLinkParser.Parse("flarepurge://zone/" + ZoneId + "?src=app", trustSource: true)!.Source.Should().Be(PurgeSource.DeepLink);
        DeepLinkParser.Parse("flarepurge://zone/" + ZoneId + "?src=nonsense", trustSource: true)!.Source.Should().Be(PurgeSource.DeepLink);
    }

    [Fact]
    public void Build_RoundTrips_AndEscapes()
    {
        var link = DeepLinkParser.Build("share", [], [("url", "https://example.com/a?x=1&y=ñ")], PurgeSource.Share);
        link.Should().NotContain("&y=");
        var parsed = DeepLinkParser.Parse(link, trustSource: true).Should().BeOfType<DeepLink.Other>().Subject;
        parsed.Parameters["url"].Should().Be("https://example.com/a?x=1&y=ñ");
        parsed.Source.Should().Be(PurgeSource.Share);
    }

    [Fact]
    public void Url_Normalization()
    {
        DeepLinkParser.NormalizeUrl("  https://example.com/a  ").Should().Be("https://example.com/a");
        DeepLinkParser.NormalizeUrl("https://tienda.ejemplo.es/ñandú").Should().NotBeNull();
        DeepLinkParser.NormalizeUrl("example.com/a").Should().BeNull();
        DeepLinkParser.NormalizeUrl("https://example.com/" + new string('a', 2048)).Should().BeNull();
    }

    [Theory]
    [InlineData("acc123", "example.com", "https://dash.cloudflare.com/acc123/example.com/caching/configuration")]
    [InlineData(null, "example.com", "https://dash.cloudflare.com/")]
    [InlineData("acc/../x", "example.com", "https://dash.cloudflare.com/")]
    [InlineData("acc123", "Ñandú.es", "https://dash.cloudflare.com/acc123/xn--and-6ma2c.es/caching/configuration")]
    public void DashboardLink(string? account, string zone, string expected)
        => DeepLinkParser.DashboardCachingUrl(account, zone).Should().Be(expected);
}
