using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubProcessGuardGateway : ISafeProcessGuardGateway
{
    public IReadOnlyList<RunningProcessSnapshot> GetRunningProcesses(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return [];
    }

    public bool TryTerminateProcessTree(int processId, out string? errorMessage)
    {
        errorMessage = null;
        return true;
    }
}
