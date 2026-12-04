using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;
using FlarePurge.Core.Purge;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Purge;

/// <summary>F6/F7: batching and visible rate-limit waits, with a fake clock.</summary>
public class PurgeBatchRunnerTests
{
    private readonly List<TimeSpan> _waits = new();

    private PurgeBatchRunner Runner() => new((d, ct) =>
    {
        ct.ThrowIfCancellationRequested();
        _waits.Add(d);
        return Task.CompletedTask;
    });

    // Sends answer in order: an id, or an error to throw.
    private sealed class Script
    {
        private readonly Queue<object> _answers = new();
        public List<IReadOnlyList<string>> Calls { get; } = new();
        public Script Ok(string id = "id") { _answers.Enqueue(id); return this; }
        public Script Fail(CloudflareApiError e) { _answers.Enqueue(e); return this; }

        public Task<string?> Send(IReadOnlyList<string> batch, CancellationToken ct)
        {
            Calls.Add(batch);
            var next = _answers.Count > 0 ? _answers.Dequeue() : "id";
            return next is CloudflareApiError e
                ? Task.FromException<string?>(new CloudflareApiException(e))
                : Task.FromResult<string?>((string)next);
        }
    }

    private static IReadOnlyList<string> Items(int n) => Enumerable.Range(1, n).Select(i => $"https://example.com/{i}").ToArray();

    [Fact]
    public void Batches_101Items_TwoRequestsOf100And1()
    {
        PurgeBatchRunner.MaxItemsPerRequest.Should().Be(100);
        PurgeBatchRunner.Batches(Items(101)).Select(b => b.Count).Should().Equal(100, 1);
        PurgeBatchRunner.Batches(Items(100)).Should().ContainSingle();
        PurgeBatchRunner.Batches(Items(0)).Should().BeEmpty();
    }

    [Fact]
    public async Task Run_AllOk_ReportsSendingAndFirstId()
    {
        var script = new Script().Ok("a").Ok("b");
        var reports = new List<PurgeProgress>();

        var result = await Runner().RunAsync(PurgeBatchRunner.Batches(Items(150)), script.Send, new SyncProgress(reports));

        result.Should().Be(new PurgeRunResult(2, 2, "a", null, false));
        result.Success.Should().BeTrue();
        reports.Should().Equal(new PurgeProgress.Sending(1, 2), new PurgeProgress.Sending(2, 2));
    }

    [Fact]
    public async Task Run_RateLimitedWithRetryAfter_CountsDownAndResends()
    {
        var script = new Script().Ok("a").Fail(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(3))).Ok("b");
        var reports = new List<PurgeProgress>();

        var result = await Runner().RunAsync(PurgeBatchRunner.Batches(Items(150)), script.Send, new SyncProgress(reports));

        result.Success.Should().BeTrue();
        script.Calls.Should().HaveCount(3);
        script.Calls[2].Should().BeSameAs(script.Calls[1], "the same request is resent after the wait");
        reports.OfType<PurgeProgress.Waiting>().Select(w => (int)w.Remaining.TotalSeconds).Should().Equal(3, 2, 1);
        reports.OfType<PurgeProgress.Waiting>().Should().OnlyContain(w => w.Request == 2 && w.Total == 2);
        _waits.Sum(w => w.TotalSeconds).Should().Be(3);
    }

    // Cloudflare's error 1134 is mapped to RateLimited (no Retry-After): 12 s, Free's refill.
    [Fact]
    public async Task Run_RateLimitedWithoutRetryAfter_WaitsDefault()
    {
        var script = new Script().Fail(new CloudflareApiError.RateLimited(null)).Ok();

        var result = await Runner().RunAsync([Array.Empty<string>()], script.Send);

        result.Success.Should().BeTrue();
        _waits.Sum(w => w.TotalSeconds).Should().Be(PurgeBatchRunner.DefaultWait.TotalSeconds).And.Be(12);
    }

    [Fact]
    public async Task Run_LongRetryAfter_IsCappedAtMaxWait()
    {
        var script = new Script().Fail(new CloudflareApiError.RateLimited(TimeSpan.FromHours(1))).Ok();

        await Runner().RunAsync([Array.Empty<string>()], script.Send);

        _waits.Sum(w => w.TotalSeconds).Should().Be(PurgeBatchRunner.MaxWait.TotalSeconds);
    }

    [Fact]
    public async Task Run_RateLimitedTooManyTimes_GivesUpWithTheLimit()
    {
        var script = new Script();
        for (var i = 0; i <= PurgeBatchRunner.MaxConsecutiveWaits; i++)
            script.Fail(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(1)));

        var result = await Runner().RunAsync([Array.Empty<string>()], script.Send);

        script.Calls.Should().HaveCount(PurgeBatchRunner.MaxConsecutiveWaits + 1);
        result.Failure.Should().BeOfType<CloudflareApiError.RateLimited>();
        result.Sent.Should().Be(0);
    }

    // Same caps in the three apps: at most 2 minutes per wait and 5 waits in a row.
    [Fact]
    public async Task Caps_AreTwoMinutesAndFiveWaits()
    {
        PurgeBatchRunner.MaxWait.Should().Be(TimeSpan.FromMinutes(2));
        PurgeBatchRunner.MaxConsecutiveWaits.Should().Be(5);

        var script = new Script();
        for (var i = 0; i < 10; i++) script.Fail(new CloudflareApiError.RateLimited(TimeSpan.FromMinutes(10)));

        var result = await Runner().RunAsync([Array.Empty<string>()], script.Send);

        _waits.Sum(w => w.TotalSeconds).Should().Be(5 * 120, "five waits of two minutes, then it gives up");
        script.Calls.Should().HaveCount(6);
        result.Failure.Should().BeOfType<CloudflareApiError.RateLimited>();
    }

    [Fact]
    public async Task WaitCount_ResetsForEachRequest()
    {
        var script = new Script();
        for (var i = 0; i < 4; i++) script.Fail(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(1)));
        script.Ok("a");
        for (var i = 0; i < 4; i++) script.Fail(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(1)));
        script.Ok("b");

        var result = await Runner().RunAsync(PurgeBatchRunner.Batches(Items(150)), script.Send);

        result.Success.Should().BeTrue();
        _waits.Sum(w => w.TotalSeconds).Should().Be(8);
    }

    [Fact]
    public async Task Run_CancelDuringWait_StopsWithoutResending()
    {
        using var cts = new CancellationTokenSource();
        var script = new Script().Ok("a").Fail(new CloudflareApiError.RateLimited(TimeSpan.FromSeconds(30))).Ok("b");
        var runner = new PurgeBatchRunner((_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });

        var result = await runner.RunAsync(PurgeBatchRunner.Batches(Items(300)), script.Send, null, cts.Token);

        result.Should().Be(new PurgeRunResult(3, 1, "a", null, true));
        script.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task Run_CancelledBeforeStart_SendsNothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var script = new Script();

        var result = await Runner().RunAsync(PurgeBatchRunner.Batches(Items(10)), script.Send, null, cts.Token);

        result.Cancelled.Should().BeTrue();
        script.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_PermanentError_StopsAtThatRequest()
    {
        var script = new Script().Ok("a").Fail(new CloudflareApiError.Forbidden(null));

        var result = await Runner().RunAsync(PurgeBatchRunner.Batches(Items(300)), script.Send);

        result.Should().Be(new PurgeRunResult(3, 1, "a", new CloudflareApiError.Forbidden(null), false));
        script.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task Run_TransientError_RetriedQuietlyThenGivesUp()
    {
        var script = new Script()
            .Fail(new CloudflareApiError.ServerError(502, null, null))
            .Ok("after-blip");

        var ok = await Runner().RunAsync([Array.Empty<string>()], script.Send);
        ok.Success.Should().BeTrue();

        var failing = new Script();
        for (var i = 0; i < PurgeBatchRunner.MaxTransientAttempts; i++) failing.Fail(new CloudflareApiError.Timeout());
        var result = await Runner().RunAsync([Array.Empty<string>()], failing.Send);
        result.Failure.Should().BeOfType<CloudflareApiError.Timeout>();
        failing.Calls.Should().HaveCount(PurgeBatchRunner.MaxTransientAttempts);
    }

    private sealed class SyncProgress(List<PurgeProgress> sink) : IProgress<PurgeProgress>
    {
        public void Report(PurgeProgress value) => sink.Add(value);
    }
}
