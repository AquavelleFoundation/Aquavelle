// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace Aquavelle.UI.Platform;

/// <summary>ObservableCollection that delivers notifications to multiple subscribers without BCL reentrancy blocks.</summary>
internal sealed class ReentrantObservableCollection<T> : ObservableCollection<T>
{
    public ReentrantObservableCollection() { }
    public ReentrantObservableCollection(IEnumerable<T> collection) : base(collection) { }

    public override event NotifyCollectionChangedEventHandler? CollectionChanged;

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e) =>
        CollectionChanged?.Invoke(this, e);
}
