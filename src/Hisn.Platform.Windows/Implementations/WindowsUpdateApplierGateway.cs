using System.Diagnostics;
using System.ServiceProcess;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsUpdateApplierGateway : ISafeUpdateApplierGateway
{
    private const string GatewayName = "UpdateApplier";
    private const string UiProcessName = "Hisn.UI";

    public Task<ShieldResult> LaunchDetachedUpdateApplierAsync(
        string applierExePath,
        string stagingDirectory,
        string targetInstallDirectory,
        string backupDirectory,
        string previousVersion,
        string targetVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applierExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetInstallDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(applierExePath))
        {
            return Task.FromResult(ShieldResult.Fail(
                GatewayName,
                $"Detached update applier executable not found at '{applierExePath}'.",
                "ApplierNotFound"));
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = applierExePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(applierExePath) ?? string.Empty
            };

            startInfo.ArgumentList.Add("--apply-update");
            startInfo.ArgumentList.Add("--staging");
            startInfo.ArgumentList.Add(stagingDirectory);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(targetInstallDirectory);
            startInfo.ArgumentList.Add("--backup");
            startInfo.ArgumentList.Add(backupDirectory);
            startInfo.ArgumentList.Add("--prev-version");
            startInfo.ArgumentList.Add(previousVersion);
            startInfo.ArgumentList.Add("--target-version");
            startInfo.ArgumentList.Add(targetVersion);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return Task.FromResult(ShieldResult.Fail(
                    GatewayName,
                    "Process.Start returned null when launching detached update applier.",
                    "LaunchFailed"));
            }

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message, "LaunchException"));
        }
    }

    public Task<ShieldResult> StopServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var sc = new ServiceController(serviceName);
                sc.Refresh();

                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    return ShieldResult.Ok(serviceName);
                }

                if (sc.Status != ServiceControllerStatus.StopPending)
                {
                    sc.Stop();
                }

                sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
                return ShieldResult.Ok(serviceName);
            }
            catch (InvalidOperationException)
            {
                return ShieldResult.Fail(serviceName, $"Service '{serviceName}' is not installed.", "NotInstalled");
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                return ShieldResult.Fail(serviceName, $"Timed out waiting for service '{serviceName}' to stop.", "Timeout");
            }
            catch (Exception ex)
            {
                return ShieldResult.Fail(serviceName, ex.Message, "StopFailed");
            }
        }, cancellationToken);
    }

    public Task<ShieldResult> StartServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var sc = new ServiceController(serviceName);
                sc.Refresh();

                if (sc.Status == ServiceControllerStatus.Running)
                {
                    return ShieldResult.Ok(serviceName);
                }

                if (sc.Status != ServiceControllerStatus.StartPending)
                {
                    sc.Start();
                }

                sc.WaitForStatus(ServiceControllerStatus.Running, timeout);
                return ShieldResult.Ok(serviceName);
            }
            catch (InvalidOperationException)
            {
                return ShieldResult.Fail(serviceName, $"Service '{serviceName}' is not installed.", "NotInstalled");
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                return ShieldResult.Fail(serviceName, $"Timed out waiting for service '{serviceName}' to start.", "Timeout");
            }
            catch (Exception ex)
            {
                return ShieldResult.Fail(serviceName, ex.Message, "StartFailed");
            }
        }, cancellationToken);
    }

    public Task TerminateUiProcessesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Process[] processes = Process.GetProcessesByName(UiProcessName);
        foreach (Process proc in processes)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Access denied or process already terminating.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> IsUiProcessRunningAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Process[] processes = Process.GetProcessesByName(UiProcessName);
        try
        {
            return Task.FromResult(processes.Length > 0);
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }
    }

    public unsafe Task RelaunchUiInActiveSessionAsync(
        string targetInstallDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetInstallDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string uiExePath = Path.Combine(targetInstallDirectory, $"{UiProcessName}.exe");
        if (!File.Exists(uiExePath))
        {
            return Task.CompletedTask;
        }

        uint sessionId = PInvoke.WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF)
        {
            return Task.CompletedTask;
        }

        global::Windows.Win32.Foundation.HANDLE rawUserToken = default;
        if (!PInvoke.WTSQueryUserToken(sessionId, ref rawUserToken))
        {
            return Task.CompletedTask;
        }

        using var userToken = new SafeFileHandle(rawUserToken, ownsHandle: true);
        SafeFileHandle? primaryToken = null;
        void* envBlock = null;

        try
        {
            if (!PInvoke.DuplicateTokenEx(
                userToken,
                TOKEN_ACCESS_MASK.TOKEN_ALL_ACCESS,
                null,
                SECURITY_IMPERSONATION_LEVEL.SecurityIdentification,
                TOKEN_TYPE.TokenPrimary,
                out primaryToken))
            {
                return Task.CompletedTask;
            }

            if (!PInvoke.CreateEnvironmentBlock(out envBlock, primaryToken, false))
            {
                envBlock = null;
            }

            string desktop = "winsta0\\default";
            fixed (char* pDesktop = desktop)
            {
                var startupInfo = new STARTUPINFOW
                {
                    cb = (uint)sizeof(STARTUPINFOW),
                    lpDesktop = pDesktop
                };

                string commandLine = $"\"{uiExePath}\"";
                Span<char> cmdLineBuffer = commandLine.ToCharArray();

                PROCESS_CREATION_FLAGS flags = envBlock is not null
                    ? PROCESS_CREATION_FLAGS.CREATE_UNICODE_ENVIRONMENT
                    : default;

                if (PInvoke.CreateProcessAsUser(
                    primaryToken,
                    uiExePath,
                    ref cmdLineBuffer,
                    null,
                    null,
                    false,
                    flags,
                    envBlock,
                    targetInstallDirectory,
                    in startupInfo,
                    out PROCESS_INFORMATION processInfo))
                {
                    if (!processInfo.hThread.IsNull)
                    {
                        PInvoke.CloseHandle(processInfo.hThread);
                    }
                    if (!processInfo.hProcess.IsNull)
                    {
                        PInvoke.CloseHandle(processInfo.hProcess);
                    }
                }
            }
        }
        finally
        {
            if (envBlock is not null)
            {
                PInvoke.DestroyEnvironmentBlock(envBlock);
            }
            primaryToken?.Dispose();
        }

        return Task.CompletedTask;
    }
}
