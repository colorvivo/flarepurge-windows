using System;
using System.Collections.Generic;
using FlarePurge.Core.Api;

namespace FlarePurge.App.Demo;

/// <summary>
/// Demo stand-in for Cloudflare's Free-plan purge limit: 5 hostname, tag,
/// prefix or purge-everything requests in any 60 s window, shared by every
/// demo purge (the real limit is per account). A request over the limit
/// throws <see cref="CloudflareApiError.RateLimited"/> with a Retry-After,
/// so the waiting countdown can be seen by hand.
/// https://developers.cloudflare.com/cache/how-to/purge-cache/#availability-and-limits
/// </summary>
internal static class DemoRateWindow
{
    private const int RequestsPerWindow = 5;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    private static readonly Queue<DateTimeOffset> Recent = new();
    private static readonly object Gate = new();

    public static void Take()
    {
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow;
            while (Recent.Count > 0 && now - Recent.Peek() >= Window) Recent.Dequeue();
            if (Recent.Count >= RequestsPerWindow)
            {
                var wait = Window - (now - Recent.Peek());
                throw new CloudflareApiException(new CloudflareApiError.RateLimited(
                    TimeSpan.FromSeconds(Math.Ceiling(wait.TotalSeconds))));
            }
            Recent.Enqueue(now);
        }
    }
}
