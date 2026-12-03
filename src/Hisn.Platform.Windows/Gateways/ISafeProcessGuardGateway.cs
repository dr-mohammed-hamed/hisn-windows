namespace Hisn.Platform.Windows.Gateways;

public sealed record RunningProcessSnapshot(
    int ProcessId,
    string ProcessName,
    string? ExecutablePath);

public interface ISafeProcessGuardGateway
{
    IReadOnlyList<RunningProcessSnapshot> GetRunningProcesses(CancellationToken cancellationToken = default);

    bool TryTerminateProcessTree(int processId, out string? errorMessage);
}
