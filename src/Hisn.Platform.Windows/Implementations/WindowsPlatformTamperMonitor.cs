using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.WindowsFilteringPlatform;
using Windows.Win32.System.Diagnostics.Etw;
using Windows.Win32.System.Registry;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsPlatformTamperMonitor : IPlatformTamperMonitor, IDisposable
{
    private const uint RpcCAuthnWinnt = 10;
    private const uint ErrorSuccess = 0;
    private const uint FwpmSubscriptionNotifyOnAdd = 0x00000001;
    private const uint FwpmSubscriptionNotifyOnDelete = 0x00000002;
    private const string PoliciesRootPath = @"SOFTWARE\Policies";
    private const string ProcessTraceSessionName = "HisnProcessGuardEtwSession";
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventControlCodeEnableProvider = 1;
    private const ulong KernelProcessKeywordProcess = 0x10;
    private const ushort KernelProcessStartEventId = 1;

    private static readonly Guid KernelProcessProviderGuid = new("22FB2CD6-0E7B-422B-A0C7-2FAD1FD0E716");

    private readonly ILogger<WindowsPlatformTamperMonitor> _logger;
    private readonly object _subscribersLock = new();
    private readonly List<Action<HealTrigger>> _subscribers = [];
    private readonly object _lifecycleLock = new();
    private long _lastWfpAddDispatchTick64 = -1;
    private const long WfpAddDebounceMs = 1000;

    private bool _started;
    private int _disposed;

    private RegistryKey? _watchedRegistryKey;
    private AutoResetEvent? _registrySignalEvent;
    private RegisteredWaitHandle? _registryWaitHandle;

    private FwpmEngineClose0SafeHandle? _wfpEngineHandle;
    private HANDLE _wfpChangeHandle;
    private FWPM_FILTER_CHANGE_CALLBACK0? _wfpCallbackDelegate;

    private CONTROLTRACE_HANDLE _etwSessionHandle;
    private PROCESSTRACE_HANDLE _etwConsumerHandle;
    private Thread? _etwThread;
    private GCHandle _etwSelfHandle;

    public WindowsPlatformTamperMonitor(ILogger<WindowsPlatformTamperMonitor>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsPlatformTamperMonitor>.Instance;
    }

    public IDisposable Subscribe(Action<HealTrigger> onTrigger)
    {
        ArgumentNullException.ThrowIfNull(onTrigger);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        lock (_subscribersLock)
        {
            _subscribers.Add(onTrigger);
        }

        EnsureStarted();
        return new Subscription(this, onTrigger);
    }

    private void EnsureStarted()
    {
        lock (_lifecycleLock)
        {
            if (_started || Volatile.Read(ref _disposed) == 1)
            {
                return;
            }

            _started = true;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

            StartRegistryWatcher();
            StartWfpWatcher();
            StartProcessWatcher();
        }
    }

    private void StartRegistryWatcher()
    {
        try
        {
            _registrySignalEvent = new AutoResetEvent(initialState: false);
            _registryWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _registrySignalEvent,
                OnRegistrySignaled,
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: false);

            ArmRegistryNotification();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize registry tamper watcher.");
        }
    }

    private void ArmRegistryNotification()
    {
        if (Volatile.Read(ref _disposed) == 1 || _registrySignalEvent is null)
        {
            return;
        }

        _watchedRegistryKey?.Dispose();
        _watchedRegistryKey = Registry.LocalMachine.OpenSubKey(PoliciesRootPath, writable: false)
            ?? Registry.LocalMachine.OpenSubKey("SOFTWARE", writable: false);

        if (_watchedRegistryKey is null)
        {
            return;
        }

        const REG_NOTIFY_FILTER filter =
            REG_NOTIFY_FILTER.REG_NOTIFY_CHANGE_NAME
            | REG_NOTIFY_FILTER.REG_NOTIFY_CHANGE_LAST_SET
            | REG_NOTIFY_FILTER.REG_NOTIFY_CHANGE_SECURITY
            | REG_NOTIFY_FILTER.REG_NOTIFY_THREAD_AGNOSTIC;

        var err = PInvoke.RegNotifyChangeKeyValue(
            _watchedRegistryKey.Handle,
            bWatchSubtree: true,
            dwNotifyFilter: filter,
            hEvent: _registrySignalEvent.SafeWaitHandle,
            fAsynchronous: true);

        if (err != WIN32_ERROR.ERROR_SUCCESS)
        {
            _logger.LogWarning("RegNotifyChangeKeyValue returned {ErrorCode}.", (uint)err);
        }
    }

    private void OnRegistrySignaled(object? state, bool timedOut)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        try
        {
            lock (_lifecycleLock)
            {
                if (Volatile.Read(ref _disposed) == 1)
                {
                    return;
                }

                ArmRegistryNotification();
            }

            Dispatch(HealTrigger.BrowserPolicies);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Registry tamper watcher callback failed.");
        }
    }

    private unsafe void StartWfpWatcher()
    {
        try
        {
            var err = PInvoke.FwpmEngineOpen0(RpcCAuthnWinnt, null, null, out var engineHandle);
            if (err != ErrorSuccess)
            {
                engineHandle.Dispose();
                _logger.LogWarning("WFP tamper monitor could not open BFE engine (0x{Error:X8}).", err);
                return;
            }

            _wfpEngineHandle = engineHandle;
            _wfpCallbackDelegate = OnWfpFilterChanged;

            var subscription = new FWPM_FILTER_SUBSCRIPTION0
            {
                enumTemplate = null,
                flags = FwpmSubscriptionNotifyOnAdd | FwpmSubscriptionNotifyOnDelete,
                sessionKey = Guid.Empty
            };

            var addRef = false;
            try
            {
                engineHandle.DangerousAddRef(ref addRef);
                var rawEngine = (FWPM_ENGINE_HANDLE)engineHandle.DangerousGetHandle();
                HANDLE changeHandle = default;
                var subErr = PInvoke.FwpmFilterSubscribeChanges0(
                    rawEngine,
                    &subscription,
                    _wfpCallbackDelegate,
                    context: null,
                    &changeHandle);

                if (subErr == ErrorSuccess)
                {
                    _wfpChangeHandle = changeHandle;
                }
                else
                {
                    _logger.LogWarning("FwpmFilterSubscribeChanges0 failed with 0x{Error:X8}.", subErr);
                }
            }
            finally
            {
                if (addRef)
                {
                    engineHandle.DangerousRelease();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize WFP filter change monitor.");
        }
    }

    private unsafe void StartProcessWatcher()
    {
        try
        {
            var propsBufferSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + ((ProcessTraceSessionName.Length + 1) * sizeof(char));
            var propsPtr = Marshal.AllocHGlobal(propsBufferSize);
            try
            {
                new Span<byte>((void*)propsPtr, propsBufferSize).Clear();
                var props = (EVENT_TRACE_PROPERTIES*)propsPtr;
                props->Wnode.BufferSize = (uint)propsBufferSize;
                props->Wnode.Flags = WnodeFlagTracedGuid;
                props->Wnode.ClientContext = 1; // QPC clock
                props->LogFileMode = EventTraceRealTimeMode;
                props->LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();

                // Clean up any orphaned session from an unclean shutdown first.
                _ = PInvoke.ControlTrace(default, ProcessTraceSessionName, ref *props, EVENT_TRACE_CONTROL.EVENT_TRACE_CONTROL_STOP);

                new Span<byte>((void*)propsPtr, propsBufferSize).Clear();
                props->Wnode.BufferSize = (uint)propsBufferSize;
                props->Wnode.Flags = WnodeFlagTracedGuid;
                props->Wnode.ClientContext = 1;
                props->LogFileMode = EventTraceRealTimeMode;
                props->LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();

                var startErr = PInvoke.StartTrace(out var sessionHandle, ProcessTraceSessionName, ref *props);
                if (startErr != WIN32_ERROR.ERROR_SUCCESS)
                {
                    _logger.LogWarning("ETW process monitor StartTrace failed with error {ErrorCode}.", (uint)startErr);
                    return;
                }

                _etwSessionHandle = (CONTROLTRACE_HANDLE)sessionHandle;

                var providerGuid = KernelProcessProviderGuid;
                var enableErr = PInvoke.EnableTraceEx2(
                    _etwSessionHandle,
                    &providerGuid,
                    EventControlCodeEnableProvider,
                    4, // TRACE_LEVEL_INFORMATION
                    KernelProcessKeywordProcess,
                    0,
                    0,
                    null);

                if (enableErr != WIN32_ERROR.ERROR_SUCCESS)
                {
                    _logger.LogWarning("ETW process monitor EnableTraceEx2 failed with error {ErrorCode}.", (uint)enableErr);
                    StopEtwSessionOnly();
                    return;
                }

                _etwSelfHandle = GCHandle.Alloc(this);

                fixed (char* sessionNamePtr = ProcessTraceSessionName)
                {
                    var logFile = new EVENT_TRACE_LOGFILEW
                    {
                        LoggerName = sessionNamePtr,
                        Context = (void*)GCHandle.ToIntPtr(_etwSelfHandle),
                        Anonymous1 = new EVENT_TRACE_LOGFILEW._Anonymous1_e__Union
                        {
                            ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord
                        },
                        Anonymous2 = new EVENT_TRACE_LOGFILEW._Anonymous2_e__Union
                        {
                            EventRecordCallback = &OnEtwEventRecordStatic
                        }
                    };

                    var consumerHandle = PInvoke.OpenTrace(ref logFile);
                    if (consumerHandle.Value == ulong.MaxValue)
                    {
                        _logger.LogWarning("ETW process monitor OpenTrace failed (Win32 error {ErrorCode}).", Marshal.GetLastWin32Error());
                        if (_etwSelfHandle.IsAllocated)
                        {
                            _etwSelfHandle.Free();
                        }
                        StopEtwSessionOnly();
                        return;
                    }

                    _etwConsumerHandle = consumerHandle;
                }

                var consumerThreadHandle = _etwConsumerHandle;
                var selfHandleToFree = _etwSelfHandle;
                _etwThread = new Thread(() =>
                {
                    try
                    {
                        PROCESSTRACE_HANDLE* handles = stackalloc PROCESSTRACE_HANDLE[1];
                        handles[0] = consumerThreadHandle;
                        _ = PInvoke.ProcessTrace(handles, 1, null, null);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "ETW ProcessTrace loop exited.");
                    }
                    finally
                    {
                        if (selfHandleToFree.IsAllocated)
                        {
                            selfHandleToFree.Free();
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "HisnEtwProcessMonitor"
                };
                _etwThread.Start();
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize ETW process creation monitor.");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnEtwEventRecordStatic(EVENT_RECORD* eventRecord)
    {
        if (eventRecord is null || eventRecord->UserContext is null)
        {
            return;
        }

        if (eventRecord->EventHeader.EventDescriptor.Id != KernelProcessStartEventId)
        {
            return;
        }

        var handle = GCHandle.FromIntPtr((nint)eventRecord->UserContext);
        if (handle.Target is WindowsPlatformTamperMonitor monitor && Volatile.Read(ref monitor._disposed) == 0)
        {
            monitor.Dispatch(HealTrigger.ProcessGuard);
        }
    }

    private unsafe void OnWfpFilterChanged(void* context, FWPM_FILTER_CHANGE0* change)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        // FWPM_FILTER_CHANGE0 only exposes changeType/filterKey/filterId (no subLayerKey),
        // and Fwpm* APIs cannot be called inside this RPC callback.
        // Always dispatch deletions immediately; debounce noisy OS-wide filter additions.
        if (change is not null && change->changeType == FWPM_CHANGE_TYPE.FWPM_CHANGE_ADD)
        {
            var nowTick64 = Environment.TickCount64;
            var lastTick64 = Interlocked.Read(ref _lastWfpAddDispatchTick64);
            if ((lastTick64 >= 0 && nowTick64 - lastTick64 < WfpAddDebounceMs) ||
                Interlocked.CompareExchange(ref _lastWfpAddDispatchTick64, nowTick64, lastTick64) != lastTick64)
            {
                return;
            }
        }

        // Never invoke Fwpm* APIs inside a WFP RPC notification callback.
        Dispatch(HealTrigger.WfpFilters);
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Dispatch(HealTrigger.NetworkAdapters);

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Dispatch(HealTrigger.NetworkAdapters);

    private void Dispatch(HealTrigger trigger)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        Action<HealTrigger>[] snapshot;
        lock (_subscribersLock)
        {
            snapshot = [.. _subscribers];
        }

        foreach (var subscriber in snapshot)
        {
            try
            {
                subscriber(trigger);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Tamper monitor subscriber threw an exception.");
            }
        }
    }

    private void Unsubscribe(Action<HealTrigger> handler)
    {
        lock (_subscribersLock)
        {
            _subscribers.Remove(handler);
        }
    }

    private unsafe void StopEtwSessionOnly()
    {
        if (_etwSessionHandle.Value == 0)
        {
            return;
        }

        var propsBufferSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + ((ProcessTraceSessionName.Length + 1) * sizeof(char));
        var propsPtr = Marshal.AllocHGlobal(propsBufferSize);
        try
        {
            new Span<byte>((void*)propsPtr, propsBufferSize).Clear();
            var props = (EVENT_TRACE_PROPERTIES*)propsPtr;
            props->Wnode.BufferSize = (uint)propsBufferSize;
            props->LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
            _ = PInvoke.ControlTrace(_etwSessionHandle, ProcessTraceSessionName, ref *props, EVENT_TRACE_CONTROL.EVENT_TRACE_CONTROL_STOP);
        }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
            _etwSessionHandle = default;
        }
    }

    public unsafe void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;

        FwpmEngineClose0SafeHandle? wfpEngineToDispose;
        HANDLE changeHandleToUnsubscribe;
        CONTROLTRACE_HANDLE etwSessionToStop;
        PROCESSTRACE_HANDLE etwConsumerToClose;
        Thread? etwThreadToJoin;

        lock (_lifecycleLock)
        {
            _registryWaitHandle?.Unregister(null);
            _registryWaitHandle = null;

            _watchedRegistryKey?.Dispose();
            _watchedRegistryKey = null;

            _registrySignalEvent?.Dispose();
            _registrySignalEvent = null;

            wfpEngineToDispose = _wfpEngineHandle;
            _wfpEngineHandle = null;
            changeHandleToUnsubscribe = _wfpChangeHandle;
            _wfpChangeHandle = default;

            etwSessionToStop = _etwSessionHandle;
            _etwSessionHandle = default;
            etwConsumerToClose = _etwConsumerHandle;
            _etwConsumerHandle = default;
            etwThreadToJoin = _etwThread;
            _etwThread = null;
            _etwSelfHandle = default;
        }

        // Stop ETW outside locks so ProcessTrace unblocks cleanly before freeing GCHandle.
        if (etwSessionToStop.Value != 0)
        {
            var propsBufferSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + ((ProcessTraceSessionName.Length + 1) * sizeof(char));
            var propsPtr = Marshal.AllocHGlobal(propsBufferSize);
            try
            {
                new Span<byte>((void*)propsPtr, propsBufferSize).Clear();
                var props = (EVENT_TRACE_PROPERTIES*)propsPtr;
                props->Wnode.BufferSize = (uint)propsBufferSize;
                props->LoggerNameOffset = (uint)Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
                _ = PInvoke.ControlTrace(etwSessionToStop, ProcessTraceSessionName, ref *props, EVENT_TRACE_CONTROL.EVENT_TRACE_CONTROL_STOP);
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }

        if (etwConsumerToClose.Value != 0 && etwConsumerToClose.Value != ulong.MaxValue)
        {
            _ = PInvoke.CloseTrace(etwConsumerToClose);
        }

        etwThreadToJoin?.Join(TimeSpan.FromSeconds(2));

        // Unsubscribe outside locks: FwpmFilterUnsubscribeChanges0 waits for active RPC callbacks.
        if (wfpEngineToDispose is not null)
        {
            using (wfpEngineToDispose)
            {
                if (changeHandleToUnsubscribe != default)
                {
                    var addRef = false;
                    try
                    {
                        wfpEngineToDispose.DangerousAddRef(ref addRef);
                        var rawEngine = (FWPM_ENGINE_HANDLE)wfpEngineToDispose.DangerousGetHandle();
                        _ = PInvoke.FwpmFilterUnsubscribeChanges0(rawEngine, changeHandleToUnsubscribe);
                    }
                    finally
                    {
                        if (addRef)
                        {
                            wfpEngineToDispose.DangerousRelease();
                        }
                    }
                }
            }
        }

        _wfpCallbackDelegate = null;
    }

    private sealed class Subscription(WindowsPlatformTamperMonitor owner, Action<HealTrigger> handler) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Unsubscribe(handler);
            }
        }
    }
}
