using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Hisn.UI.Collections;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> that supports replacing all items
/// with a single <see cref="NotifyCollectionChangedAction.Reset"/> notification,
/// avoiding per-item layout storms in WPF views.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public RangeObservableCollection()
    {
    }

    public RangeObservableCollection(IEnumerable<T> collection)
        : base(collection)
    {
    }

    /// <summary>
    /// Replaces all items in the collection and raises a single reset notification.
    /// </summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        CheckReentrancy();

        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
