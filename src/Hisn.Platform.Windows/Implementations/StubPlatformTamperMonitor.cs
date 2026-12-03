using Hisn.Platform.Windows.Gateways;

namespace Hisn.Platform.Windows.Implementations;

public sealed class StubPlatformTamperMonitor : IPlatformTamperMonitor
{
    private readonly object _syncRoot = new();
    private readonly List<Action<HealTrigger>> _subscribers = [];

    public IDisposable Subscribe(Action<HealTrigger> onTrigger)
    {
        ArgumentNullException.ThrowIfNull(onTrigger);

        lock (_syncRoot)
        {
            _subscribers.Add(onTrigger);
        }

        return new Subscription(this, onTrigger);
    }

    public void Emit(HealTrigger trigger)
    {
        Action<HealTrigger>[] snapshot;
        lock (_syncRoot)
        {
            snapshot = [.. _subscribers];
        }

        foreach (var subscriber in snapshot)
        {
            subscriber(trigger);
        }
    }

    private void Unsubscribe(Action<HealTrigger> handler)
    {
        lock (_syncRoot)
        {
            _subscribers.Remove(handler);
        }
    }

    private sealed class Subscription(StubPlatformTamperMonitor owner, Action<HealTrigger> handler) : IDisposable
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
