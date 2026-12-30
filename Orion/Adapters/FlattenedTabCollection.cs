using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// A read-only, flattened view of a TabGroup's tree structure. Reads
    /// enumerate the tree on demand; TabGroup changes it. Implements the
    /// non-generic IList because XAML item controls need that to bind to it.
    /// </summary>
    public class FlattenedTabCollection(TabGroup group) : IReadOnlyList<BrowserTab>, IList, INotifyCollectionChanged
    {
        private readonly TabGroup _group = group ?? throw new ArgumentNullException(nameof(group));

        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void Refresh()
        {
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public BrowserTab this[int index] => _group.FlattenedTabs.ElementAt(index);

        public int Count => _group.FlattenedTabs.Count();

        public IEnumerator<BrowserTab> GetEnumerator() => _group.FlattenedTabs.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public int IndexOf(BrowserTab item) => _group.FlattenedTabs.ToList().IndexOf(item);

        // IList (non-generic) - required for WinRT interop
        object? IList.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException();
        }
        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => false;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;

        bool IList.Contains(object? value) => value is BrowserTab tab && _group.TabExists(tab);

        int IList.IndexOf(object? value) => value is BrowserTab tab ? IndexOf(tab) : -1;

        void ICollection.CopyTo(Array array, int index) => _group.FlattenedTabs.ToList().CopyTo((BrowserTab[])array, index);

        int IList.Add(object? value) => throw new NotSupportedException();

        void IList.Insert(int index, object? value) => throw new NotSupportedException();

        void IList.Remove(object? value) => throw new NotSupportedException();

        void IList.RemoveAt(int index) => throw new NotSupportedException();

        void IList.Clear() => throw new NotSupportedException();
    }
}
