using Hisn.Core.Models;

namespace Hisn.Cloud.Contracts;

public interface ICloudSyncClient
{
    Task<bool> AuthenticateDeviceAsync(string pairingCode, CancellationToken cancellationToken = default);

    Task<DevicePolicyBundle?> FetchRemotePolicyAsync(CancellationToken cancellationToken = default);

    Task PublishDiagnosticEventsAsync(IReadOnlyList<DiagnosticEvent> events, CancellationToken cancellationToken = default);

    IAsyncEnumerable<DevicePolicyBundle> StreamPolicyUpdatesAsync(CancellationToken cancellationToken = default);
}
