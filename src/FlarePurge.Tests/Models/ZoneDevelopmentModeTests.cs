using System;
using System.Text.Json;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Models;

/// <summary>V1: the zone's development_mode (seconds left when positive).</summary>
public class ZoneDevelopmentModeTests
{
    private static Zone Parse(string extra)
        => JsonSerializer.Deserialize<Zone>($$"""{"id":"z","name":"example.com","status":"active"{{extra}}}""")!;

    [Theory]
    [InlineData("", 0, false)]                              // absent
    [InlineData(",\"development_mode\":0", 0, false)]       // never used
    [InlineData(",\"development_mode\":-3600", -3600, false)] // ended an hour ago
    [InlineData(",\"development_mode\":7800", 7800, true)]  // 2 h 10 min left
    [InlineData(",\"development_mode\":null", 0, false)]
    [InlineData(",\"development_mode\":\"on\"", 0, false)]  // not a number
    [InlineData(",\"development_mode\":120.7", 120, true)]
    public void Parse_DevelopmentMode(string extra, int seconds, bool on)
    {
        var zone = Parse(extra);
        zone.DevelopmentModeSeconds.Should().Be(seconds);
        zone.IsDevelopmentModeOn.Should().Be(on);
    }

    [Fact]
    public void Cache_StoresEndTime_AndCountsDownFromIt()
    {
        var fetched = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var zone = new Zone("z", "example.com", "active", null, null, null, null, null, DevelopmentModeSeconds: 600);

        var cached = CachedZone.FromFetched(zone, fetched);
        cached.DevelopmentModeEndsAt.Should().Be(fetched.AddMinutes(10));

        cached.ToZone(fetched.AddMinutes(4)).DevelopmentModeSeconds.Should().Be(360);
        cached.ToZone(fetched.AddMinutes(11)).IsDevelopmentModeOn.Should().BeFalse();
    }

    [Fact]
    public void Cache_Off_StoresNothing()
    {
        var zone = new Zone("z", "example.com", "active", null, null, null, null, null, DevelopmentModeSeconds: -5);
        CachedZone.FromFetched(zone, DateTimeOffset.UtcNow).DevelopmentModeEndsAt.Should().BeNull();
    }
}
