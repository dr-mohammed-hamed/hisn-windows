using System.ServiceProcess;
using Hisn.Platform.Windows.Gateways;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Services;
using Windows.Win32.System.Threading;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsServiceControlGateway : ISafeServiceControlGateway
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceNotifyStatusChange = 2;
    private const uint InfiniteTimeout = 0xFFFFFFFF;

    public Task<ServiceRecoveryOutcome> EnsureServiceRunningAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var sc = new ServiceController(serviceName);
            sc.Refresh();

            if (sc.Status == ServiceControllerStatus.Running)
            {
                return Task.FromResult(ServiceRecoveryOutcome.AlreadyRunning);
            }

            if (sc.Status == ServiceControllerStatus.Stopped)
            {
                TryEnsureAutoStart(serviceName);
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, waitTimeout);
                return Task.FromResult(ServiceRecoveryOutcome.Restarted);
            }

            return Task.FromResult(ServiceRecoveryOutcome.OtherState);
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult(ServiceRecoveryOutcome.NotInstalled);
        }
        catch
        {
            return Task.FromResult(ServiceRecoveryOutcome.Failed);
        }
    }

    public Task WaitForServiceStateChangeAsync(
        string serviceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() => RunAlertableServiceWait(serviceName, tcs, cancellationToken))
        {
            IsBackground = true,
            Name = $"HisnScmNotify-{serviceName}"
        };
        thread.Start();

        return tcs.Task;
    }

    private static unsafe void TryEnsureAutoStart(string serviceName)
    {
        using var scm = PInvoke.OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            return;
        }

        using var service = PInvoke.OpenService(scm, serviceName, ServiceChangeConfig);
        if (service.IsInvalid)
        {
            return;
        }

        PInvoke.ChangeServiceConfig(
            service,
            (ENUM_SERVICE_TYPE)0xFFFFFFFF,
            SERVICE_START_TYPE.SERVICE_AUTO_START,
            (SERVICE_ERROR)0xFFFFFFFF,
            null,
            null,
            out _,
            null,
            null,
            null,
            null);
    }

    private static unsafe void RunAlertableServiceWait(
        string serviceName,
        TaskCompletionSource tcs,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scm = PInvoke.OpenSCManager(null, null, ScManagerConnect);
            if (scm.IsInvalid)
            {
                WaitBeforeRetryFallback(tcs, cancellationToken);
                return;
            }

            using var service = PInvoke.OpenService(scm, serviceName, ServiceQueryStatus);
        if (service.IsInvalid)
        {
            WaitBeforeRetryFallback(tcs, cancellationToken);
            return;
        }

        var notified = false;
        PFN_SC_NOTIFY_CALLBACK callback = _ =>
        {
            Volatile.Write(ref notified, true);
        };

        var notifyBuffer = new SERVICE_NOTIFY_2W
        {
            dwVersion = ServiceNotifyStatusChange,
            pfnNotifyCallback = callback,
            pContext = null
        };

        var notifyMask =
            SERVICE_NOTIFY.SERVICE_NOTIFY_STOPPED |
            SERVICE_NOTIFY.SERVICE_NOTIFY_STOP_PENDING |
            SERVICE_NOTIFY.SERVICE_NOTIFY_DELETE_PENDING;

        var res = PInvoke.NotifyServiceStatusChange(service, notifyMask, in notifyBuffer);
        if (res != (uint)WIN32_ERROR.NO_ERROR)
        {
            WaitBeforeRetryFallback(tcs, cancellationToken);
            return;
        }

        var threadId = PInvoke.GetCurrentThreadId();
        var currentThreadHandle = PInvoke.OpenThread(
            THREAD_ACCESS_RIGHTS.THREAD_SET_CONTEXT,
            false,
            threadId);

        try
        {
            PAPCFUNC wakeApc = _ => { };
            using var reg = cancellationToken.Register(() =>
            {
                if (!currentThreadHandle.IsNull)
                {
                    _ = PInvoke.QueueUserAPC(wakeApc, currentThreadHandle, 0);
                }
            });

            while (!Volatile.Read(ref notified) && !cancellationToken.IsCancellationRequested)
            {
                _ = PInvoke.SleepEx(InfiniteTimeout, true);
            }

            GC.KeepAlive(callback);
            GC.KeepAlive(wakeApc);
        }
        finally
        {
            if (!currentThreadHandle.IsNull)
            {
                _ = PInvoke.CloseHandle(currentThreadHandle);
            }
        }

            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
            }
            else
            {
                tcs.TrySetResult();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tcs.TrySetCanceled(cancellationToken);
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    private static void WaitBeforeRetryFallback(TaskCompletionSource tcs, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
            {
                tcs.TrySetCanceled(cancellationToken);
            }
            else
            {
                tcs.TrySetResult();
            }
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }
}
