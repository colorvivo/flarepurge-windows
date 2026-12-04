using FlarePurge.Core.Purge;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Purge;

public class BulkPurgeSummaryTests
{
    private static BulkPurgeItem Ok(string n) => new(n, true, false, "ok");
    private static BulkPurgeItem Fail(string n) => new(n, false, false, "boom");
    private static BulkPurgeItem Cut(string n) => new(n, false, true, "cancelled");

    [Fact]
    public void CancelledHalfWay_IsNotASuccess_AndCountsTheZonesNeverSent()
    {
        var s = BulkPurgeSummary.From(9, [Ok("a"), Ok("b"), Ok("c"), Ok("d")]);
        s.IsFullSuccess.Should().BeFalse();
        s.WasCancelled.Should().BeTrue();
        (s.Purged, s.Failed, s.NotSent).Should().Be((4, 0, 5));
    }

    [Fact]
    public void RequestCutByTheCancellation_CountsAsNotSent_NotAsFailure()
    {
        var s = BulkPurgeSummary.From(3, [Ok("a"), Cut("b"), Fail("c")]);
        (s.Purged, s.Failed, s.NotSent).Should().Be((1, 1, 1));
        s.Failures.Should().ContainSingle().Which.Name.Should().Be("c");
    }

    [Fact]
    public void AllPurged_IsFullSuccess()
    {
        var s = BulkPurgeSummary.From(2, [Ok("b"), Ok("a")]);
        s.IsFullSuccess.Should().BeTrue();
        s.WasCancelled.Should().BeFalse();
    }

    [Fact]
    public void FailuresAreSortedByName()
        => BulkPurgeSummary.From(3, [Fail("zeta"), Fail("Alpha"), Ok("m")])
            .Failures.Select(f => f.Name).Should().Equal("Alpha", "zeta");

    [Fact]
    public void Empty_IsNotASuccess() => BulkPurgeSummary.Empty.IsFullSuccess.Should().BeFalse();
}
