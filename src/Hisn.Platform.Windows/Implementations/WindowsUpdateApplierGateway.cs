using System.Diagnostics;
using System.ServiceProcess;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Services;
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

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var sc = new ServiceController(serviceName);
                sc.Refresh();

                TrySetServiceStartType(serviceName, SERVICE_START_TYPE.SERVICE_DISABLED);
                var stopped = false;
                try
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        await WaitForServiceProcessExitAsync(serviceName, cancellationToken).ConfigureAwait(false);
                        stopped = true;
                        return ShieldResult.Ok(serviceName);
                    }

                    if (sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                    }

                    await WaitForServiceStatusAsync(sc, ServiceControllerStatus.Stopped, timeout, cancellationToken).ConfigureAwait(false);
                    await WaitForServiceProcessExitAsync(serviceName, cancellationToken).ConfigureAwait(false);
                    stopped = true;
                    return ShieldResult.Ok(serviceName);
                }
                finally
                {
                    if (!stopped)
                    {
                        TrySetServiceStartType(serviceName, SERVICE_START_TYPE.SERVICE_AUTO_START);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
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

    private static async Task WaitForServiceProcessExitAsync(
        string serviceName,
        CancellationToken cancellationToken)
    {
        string? processName = ResolveServiceProcessName(serviceName);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(TimeSpan.FromSeconds(10));

        var currentProcessId = Environment.ProcessId;
        Process[] processes = Process.GetProcessesByName(processName);
        try
        {
            foreach (Process proc in processes)
            {
                try
                {
                    if (proc.Id == currentProcessId)
                    {
                        continue;
                    }

                    if (!proc.HasExited)
                    {
                        await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Access denied or process already terminating.
                }
            }
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }
    }

    private static string ResolveServiceProcessName(string serviceName)
    {
        if (serviceName.Contains("Watchdog", StringComparison.OrdinalIgnoreCase))
        {
            return "Hisn.Watchdog";
        }

        if (serviceName.Contains("Service", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(serviceName, "Hisn", StringComparison.OrdinalIgnoreCase))
        {
            return "Hisn.Service";
        }

        return serviceName;
    }

    private static unsafe bool TrySetServiceStartType(string serviceName, SERVICE_START_TYPE startType)
    {
        const uint ScManagerConnect = 0x0001;
        const uint ServiceChangeConfig = 0x0002;

        using var scm = PInvoke.OpenSCManager((string?)null, (string?)null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            return false;
        }

        using var service = PInvoke.OpenService(scm, serviceName, ServiceChangeConfig);
        if (service.IsInvalid)
        {
            return false;
        }

        var addRef = false;
        try
        {
            service.DangerousAddRef(ref addRef);
            var handle = new SC_HANDLE(service.DangerousGetHandle());
            // Win32 ChangeServiceConfigW requires lpdwTagId == NULL when lpLoadOrderGroup == NULL;
            // passing a non-null pointer (as CsWin32's `out uint` overload does) fails with ERROR_INVALID_PARAMETER (87).
            return PInvoke.ChangeServiceConfig(
                handle,
                (ENUM_SERVICE_TYPE)0xFFFFFFFF,
                startType,
                (SERVICE_ERROR)0xFFFFFFFF,
                default,
                default,
                null,
                default,
                default,
                default,
                default);
        }
        finally
        {
            if (addRef)
            {
                service.DangerousRelease();
            }
        }
    }

    public async Task<ShieldResult> StartServiceWithWaitAsync(
        string serviceName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            TrySetServiceStartType(serviceName, SERVICE_START_TYPE.SERVICE_AUTO_START);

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

            await WaitForServiceStatusAsync(sc, ServiceControllerStatus.Running, timeout, cancellationToken).ConfigureAwait(false);
            return ShieldResult.Ok(serviceName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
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
    }

    private static Task WaitForServiceStatusAsync(
        ServiceController sc,
        ServiceControllerStatus desiredStatus,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => sc.WaitForStatus(desiredStatus, timeout), CancellationToken.None)
            .WaitAsync(cancellationToken);
    }

    public async Task TerminateUiProcessesAsync(CancellationToken cancellationToken = default)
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
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(3));
                    try
                    {
                        await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // 3-second bounded wait elapsed; proceed cleanly.
                    }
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

                string commandLine = $"\"{uiExePath}\"\0";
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
