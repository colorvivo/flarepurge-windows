using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Status;

namespace FlarePurge.App.Demo;

/// <summary>
/// Demo (Debug-only) status source. Reports enabled unless a <c>killswitch.flag</c>
/// file exists in the package LocalState folder, which lets the kill-switch screen,
/// the restricted tray menu and the purge refusal be exercised by hand without
/// touching the real flarepurge.com/status.json. Re-read on every fetch, so deleting
/// the file and restoring the window (after KillSwitch.MinRefreshSpacing) re-enables.
/// </summary>
internal sealed class DemoRemoteStatusService : IRemoteStatusService
{
    public Task<RemoteStatus> FetchAsync(CancellationToken ct = default) =>
        Task.FromResult(Current());

    public Task<RemoteStatus?> TryFetchAsync(CancellationToken ct = default) =>
        Task.FromResult<RemoteStatus?>(Current());

    private static RemoteStatus Current()
    {
        try
        {
            var flag = Path.Combine(
                Windows.Storage.ApplicationData.Current.LocalFolder.Path, "killswitch.flag");
            if (File.Exists(flag)) return new RemoteStatus(Disabled: true);
        }
        catch (Exception)
        {
            // No package identity (unit-test host): behave as enabled.
        }
        return RemoteStatus.Enabled;
    }
}
