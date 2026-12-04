using System;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Api;

namespace FlarePurge.Core.Status;

/// <summary>Read side of the kill switch, consulted before any purge (audit W-05).</summary>
public interface IKillSwitch
{
    bool IsDisabled { get; }

    /// <summary>Raised (on a worker thread) when <see cref="IsDisabled"/> flips.</summary>
    event EventHandler? Changed;

    /// <summary>Throws <see cref="CloudflareApiException"/> with
    /// <see cref="CloudflareApiError.ServiceDisabled"/> when the app is disabled.</summary>
    void ThrowIfDisabled();
}

/// <summary>
/// Single, process-wide kill-switch state (audit W-05). Before, status.json was
/// read once at launch and only swapped the window's content: a session that
/// lived for weeks in the tray never saw a later <c>disabled:true</c>, and tray
/// purges ignored it entirely. Now the window, the tray and
/// <see cref="Services.CacheService"/> all consult this one object, and the app
/// re-checks it periodically and when the window is restored.
///
/// Semantics:
/// <list type="bullet">
/// <item>Starts enabled and is never persisted — every launch starts fresh.</item>
/// <item>A definitive answer from the server replaces the state (either way).</item>
/// <item>A failed fetch keeps the last known state: a network blip must not
/// re-enable an app the server just disabled, and must not disable a working one.</item>
/// </list>
/// </summary>
public sealed class KillSwitch : IKillSwitch
{
    /// <summary>Background re-check cadence while the app keeps running.</summary>
    public static readonly TimeSpan RecheckInterval = TimeSpan.FromHours(4);

    /// <summary>Minimum spacing for opportunistic re-checks (window restored/activated).</summary>
    public static readonly TimeSpan MinRefreshSpacing = TimeSpan.FromMinutes(5);

    private readonly IRemoteStatusService _service;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _disabled;
    private DateTimeOffset? _lastAttemptAt;

    public KillSwitch(IRemoteStatusService service, TimeProvider? time = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _time = time ?? TimeProvider.System;
    }

    public bool IsDisabled => _disabled;

    public DateTimeOffset? LastAttemptAt => _lastAttemptAt;

    public event EventHandler? Changed;

    public void ThrowIfDisabled()
    {
        if (_disabled) throw new CloudflareApiException(new CloudflareApiError.ServiceDisabled());
    }

    /// <summary>
    /// Re-reads status.json. Without <paramref name="force"/>, a call within
    /// <see cref="MinRefreshSpacing"/> of the previous attempt is skipped, so
    /// window activations can call this freely. Concurrent calls are serialised.
    /// Returns the (possibly unchanged) disabled state.
    /// </summary>
    public async Task<bool> RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (!force && _lastAttemptAt is { } last && now - last < MinRefreshSpacing)
                return _disabled;
            _lastAttemptAt = now;

            RemoteStatus? status;
            try
            {
                status = await _service.TryFetchAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                status = null; // defence in depth — implementations already fail soft.
            }
            if (status is null) return _disabled; // unknown: keep the last known state.

            var changed = status.Disabled != _disabled;
            _disabled = status.Disabled;
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
            return _disabled;
        }
        finally
        {
            _gate.Release();
        }
    }
}
