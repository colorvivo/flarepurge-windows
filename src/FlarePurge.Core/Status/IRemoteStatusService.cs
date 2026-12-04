using System.Threading;
using System.Threading.Tasks;

namespace FlarePurge.Core.Status;

public interface IRemoteStatusService
{
    /// <summary>Fail-open read: any failure resolves to <see cref="RemoteStatus.Enabled"/>.</summary>
    Task<RemoteStatus> FetchAsync(CancellationToken ct = default);

    /// <summary>
    /// Same read, but distinguishes "the server answered" from "we could not
    /// tell": returns <c>null</c> when the document could not be fetched or
    /// parsed, so a periodic re-check can keep the last known state instead of
    /// re-enabling the app on a transient network error (audit W-05).
    /// </summary>
    Task<RemoteStatus?> TryFetchAsync(CancellationToken ct = default);
}
