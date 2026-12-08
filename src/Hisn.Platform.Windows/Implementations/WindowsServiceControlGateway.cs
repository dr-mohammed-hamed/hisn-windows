using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Hisn.Platform.Windows.Gateways;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Services;
using Windows.Win32.System.Threading;

namespace Hisn.Platform.Windows.Implementations;

public sealed partial class WindowsServiceControlGateway : ISafeServiceControlGateway
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceNotifyStatusChange = 2;
    private const uint InfiniteTimeout = 0xFFFFFFFF;
    private const uint WaitIoCompletion = 0x000000C0;

    private sealed class ScmNotifyWaitState
    {
        public int Notified;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct NativeServiceNotify2W
    {
        public uint dwVersion;
        public delegate* unmanaged[Stdcall]<void*, void> pfnNotifyCallback;
        public void* pContext;
        public uint dwNotificationStatus;
        public SERVICE_STATUS_PROCESS ServiceStatus;
        public uint dwNotificationTriggered;
        public char* pszServiceNames;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "NotifyServiceStatusChangeW")]
    private static unsafe partial uint NotifyServiceStatusChangeRaw(
        nint hService,
        uint dwNotifyMask,
        NativeServiceNotify2W* pNotifyBuffer);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnServiceNotifyCallback(void* pParameter)
    {
        if (pParameter is null)
        {
            return;
        }

        var notify = (NativeServiceNotify2W*)pParameter;
        if (notify->pszServiceNames is not null)
        {
            _ = PInvoke.LocalFree(new HLOCAL(notify->pszServiceNames));
            notify->pszServiceNames = null;
        }

        if (notify->pContext is not null)
        {
            var handle = GCHandle.FromIntPtr((nint)notify->pContext);
            if (handle.Target is ScmNotifyWaitState state)
            {
                Volatile.Write(ref state.Notified, 1);
            }
        }
    }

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

    public Task<bool> StopServiceAsync(
        string serviceName,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            try
            {
                using var sc = new ServiceController(serviceName);
                sc.Refresh();

                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    return true;
                }

                if (sc.Status != ServiceControllerStatus.StopPending)
                {
                    if (!sc.CanStop)
                    {
                        return false;
                    }

                    sc.Stop();
                }

                sc.WaitForStatus(ServiceControllerStatus.Stopped, waitTimeout);
                sc.Refresh();
                return sc.Status == ServiceControllerStatus.Stopped;
            }
            catch (InvalidOperationException)
            {
                // Service is not installed
                return true;
            }
            catch
            {
                return false;
            }
        }, cancellationToken);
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

            var service = PInvoke.OpenService(scm, serviceName, ServiceQueryStatus);
            if (service.IsInvalid)
            {
                service.Dispose();
                WaitBeforeRetryFallback(tcs, cancellationToken);
                return;
            }

            var waitState = new ScmNotifyWaitState();
            var stateHandle = GCHandle.Alloc(waitState);
            var notifyPtr = (NativeServiceNotify2W*)NativeMemory.AllocZeroed((nuint)sizeof(NativeServiceNotify2W));
            HANDLE currentThreadHandle = default;
            PAPCFUNC? wakeApc = null;
            CancellationTokenRegistration reg = default;
            bool notifyRegistered = false;

            try
            {
                notifyPtr->dwVersion = ServiceNotifyStatusChange;
                notifyPtr->pfnNotifyCallback = &OnServiceNotifyCallback;
                notifyPtr->pContext = (void*)GCHandle.ToIntPtr(stateHandle);

                var notifyMask =
                    SERVICE_NOTIFY.SERVICE_NOTIFY_STOPPED |
                    SERVICE_NOTIFY.SERVICE_NOTIFY_STOP_PENDING |
                    SERVICE_NOTIFY.SERVICE_NOTIFY_DELETE_PENDING;

                uint res;
                bool serviceAddRef = false;
                try
                {
                    service.DangerousAddRef(ref serviceAddRef);
                    res = NotifyServiceStatusChangeRaw(
                        service.DangerousGetHandle(),
                        (uint)notifyMask,
                        notifyPtr);
                }
                finally
                {
                    if (serviceAddRef)
                    {
                        service.DangerousRelease();
                    }
                }

                if (res == (uint)WIN32_ERROR.NO_ERROR)
                {
                    notifyRegistered = true;

                    var threadId = PInvoke.GetCurrentThreadId();
                    currentThreadHandle = PInvoke.OpenThread(
                        THREAD_ACCESS_RIGHTS.THREAD_SET_CONTEXT,
                        false,
                        threadId);

                    wakeApc = _ => { };
                    reg = cancellationToken.Register(() =>
                    {
                        if (!currentThreadHandle.IsNull)
                        {
                            _ = PInvoke.QueueUserAPC(wakeApc, currentThreadHandle, 0);
                        }
                    });

                    while (Volatile.Read(ref waitState.Notified) == 0 && !cancellationToken.IsCancellationRequested)
                    {
                        _ = PInvoke.SleepEx(InfiniteTimeout, true);
                    }
                }
            }
            finally
            {
                reg.Dispose();

                // 1. Close service handle first so SCM cancels pending notifications and stops queueing new APCs.
                service.Dispose();

                // 2. Drain any already-queued APCs while unmanaged notify buffer, GCHandle, and wakeApc are still alive.
                for (int i = 0; i < 8; i++)
                {
                    if (PInvoke.SleepEx(0, true) != WaitIoCompletion)
                    {
                        break;
                    }
                }

                if (wakeApc is not null)
                {
                    GC.KeepAlive(wakeApc);
                }

                // 3. Free GCHandle and unmanaged SERVICE_NOTIFY_2W buffer.
                if (stateHandle.IsAllocated)
                {
                    stateHandle.Free();
                }

                if (notifyPtr is not null)
                {
                    if (notifyPtr->pszServiceNames is not null)
                    {
                        _ = PInvoke.LocalFree(new HLOCAL(notifyPtr->pszServiceNames));
                        notifyPtr->pszServiceNames = null;
                    }

                    NativeMemory.Free(notifyPtr);
                }

                // 4. Close thread handle.
                if (!currentThreadHandle.IsNull)
                {
                    _ = PInvoke.CloseHandle(currentThreadHandle);
                }
            }

            if (!notifyRegistered)
            {
                WaitBeforeRetryFallback(tcs, cancellationToken);
                return;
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
