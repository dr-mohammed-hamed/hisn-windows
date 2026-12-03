using System.Diagnostics;
using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsProcessGuardGateway : ISafeProcessGuardGateway
{
    public IReadOnlyList<RunningProcessSnapshot> GetRunningProcesses(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var processes = Process.GetProcesses();
        var snapshots = new List<RunningProcessSnapshot>(processes.Length);

        try
        {
            foreach (var proc in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var name = proc.ProcessName;
                    string? exePath = null;
                    try
                    {
                        exePath = proc.MainModule?.FileName;
                    }
                    catch
                    {
                        // Access denied or exited for protected system processes
                    }

                    snapshots.Add(new RunningProcessSnapshot(proc.Id, name, exePath));
                }
                catch
                {
                    // Process exited between GetProcesses() and property access
                }
            }
        }
        finally
        {
            foreach (var proc in processes)
            {
                proc.Dispose();
            }
        }

        return snapshots;
    }

    public bool TryTerminateProcessTree(int processId, out string? errorMessage)
    {
        try
        {
            using var proc = Process.GetProcessById(processId);
            proc.Kill(entireProcessTree: true);
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
