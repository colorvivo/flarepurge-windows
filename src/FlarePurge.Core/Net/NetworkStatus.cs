using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Networking.Connectivity;

namespace FlarePurge.Core.Net;

/// <summary>What the operating system says about the network right now.</summary>
public enum Connectivity
{
    /// <summary>A connection with internet access.</summary>
    Online,

    /// <summary>
    /// Connected to a network, but Windows does not see internet access (local
    /// network only, or a captive portal). Requests are still tried once:
    /// Windows' internet probe can be wrong behind some proxies.
    /// </summary>
    NoInternet,

    /// <summary>No network connection at all (cable out, Wi-Fi off, airplane mode).</summary>
    Offline,
}

/// <summary>Current connectivity, and a signal when it changes (raised on any thread).</summary>
public interface INetworkStatus
{
    Connectivity Current { get; }

    event EventHandler? Changed;
}

/// <summary>For hosts without a network monitor (tests, tools): always online.</summary>
public sealed class AlwaysOnline : INetworkStatus
{
    public static readonly AlwaysOnline Instance = new();

    public Connectivity Current => Connectivity.Online;

    public event EventHandler? Changed { add { } remove { } }
}

/// <summary>
/// Windows' view of the network (Windows.Networking.Connectivity), refreshed on
/// NetworkInformation.NetworkStatusChanged.
/// </summary>
public sealed class WindowsNetworkStatus : INetworkStatus, IDisposable
{
    private volatile int _current;
    private bool _subscribed;

    public WindowsNetworkStatus()
    {
        _current = (int)Read();
        try
        {
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
            _subscribed = true;
        }
        catch
        {
            // No connectivity service: keep the first reading.
        }
    }

    public Connectivity Current => (Connectivity)_current;

    public event EventHandler? Changed;

    private void OnNetworkStatusChanged(object sender)
    {
        var now = (int)Read();
        if (System.Threading.Interlocked.Exchange(ref _current, now) != now)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Connectivity Read()
    {
        try
        {
            var internet = NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel();
            var all = NetworkInformation.GetConnectionProfiles()
                .Select(p => SafeLevel(p))
                .Where(l => l is not null)
                .Select(l => l!.Value)
                .ToList();
            return Classify(internet, all);
        }
        catch
        {
            // Never block a request because the probe itself failed.
            return Connectivity.Online;
        }
    }

    private static NetworkConnectivityLevel? SafeLevel(ConnectionProfile profile)
    {
        try { return profile.GetNetworkConnectivityLevel(); }
        catch { return null; }
    }

    /// <summary>
    /// Online when the internet profile has internet access; Offline only when no
    /// profile is connected at all; anything in between is NoInternet.
    /// </summary>
    public static Connectivity Classify(NetworkConnectivityLevel? internetProfile, IReadOnlyCollection<NetworkConnectivityLevel> allProfiles)
    {
        if (internetProfile == NetworkConnectivityLevel.InternetAccess) return Connectivity.Online;
        if (allProfiles.Any(l => l == NetworkConnectivityLevel.InternetAccess)) return Connectivity.Online;
        if (internetProfile is { } level && level != NetworkConnectivityLevel.None) return Connectivity.NoInternet;
        if (allProfiles.Any(l => l != NetworkConnectivityLevel.None)) return Connectivity.NoInternet;
        return Connectivity.Offline;
    }

    public void Dispose()
    {
        if (!_subscribed) return;
        _subscribed = false;
        try { NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged; } catch { }
    }
}
