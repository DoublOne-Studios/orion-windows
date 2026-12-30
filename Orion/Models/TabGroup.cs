using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// Represents a group of browser tabs with a name, color, and collapse state.
    /// </summary>
    public partial class TabGroup : ObservableObject
    {
        /// <summary>
        /// Database ID from the core module (maps to WindowId in the DB).
        /// </summary>
        [ObservableProperty]
        public partial long Id { get; set; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayName))]
        public partial string Name { get; set; } = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayName))]
        public partial bool IsSaved { get; set; }

        [ObservableProperty]
        public partial int Order { get; set; }

        /// <summary>
        /// GTK accelerator name for switching to this group (see KeyCombo);
        /// "" = unbound. Mirrors windows.keyboard_shortcut in the core DB.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(KeyboardShortcutDisplay))]
        public partial string KeyboardShortcut { get; set; } = string.Empty;

        /// <summary>
        /// Windows-style display of the shortcut ("Ctrl+Alt+1"); "" when
        /// unbound or stored in a form this port cannot parse.
        /// </summary>
        public string KeyboardShortcutDisplay =>
            KeyCombo.TryParseGtkAccel(KeyboardShortcut, out KeyCombo combo)
                ? combo.ToDisplayString() : string.Empty;

        public TabGroup()
        {
            Tabs.CollectionChanged += OnTabsCollectionChanged;
            FlattenedTabCollection = new FlattenedTabCollection(this);
        }

        /// <summary>
        /// Display name: saved groups show name + tab count; unsaved show tab count only.
        /// Counts all tabs including nested children.
        /// </summary>
        public string DisplayName
        {
            get
            {
                int count = FlattenedTabs.Count();
                return IsSaved
                    ? $"{Name} ({count})"
                    : $"{count} {(count == 1 ? "tab" : "tabs")}";
            }
        }

        /// <summary>
        /// Observable collection of tabs in this group.
        /// </summary>
        public ObservableCollection<BrowserTab> Tabs { get; } = [];

        /// <summary>
        /// Flattened collection of all tabs including children (depth-first order).
        /// </summary>
        public IEnumerable<BrowserTab> FlattenedTabs => FlattenTabs(Tabs);

        /// <summary>The first tab that isn't marked as done; the first of all when every one is.</summary>
        public BrowserTab? FirstOpenTab => FlattenedTabs.FirstOrDefault(t => !t.IsDone) ?? FlattenedTabs.FirstOrDefault();

        /// <summary>Flattened collection as a bindable, indexable list.</summary>
        public FlattenedTabCollection FlattenedTabCollection { get; }

        private static IEnumerable<BrowserTab> FlattenTabs(IEnumerable<BrowserTab> tabs)
        {
            foreach (BrowserTab tab in tabs)
            {
                yield return tab;
                foreach (BrowserTab child in FlattenTabs(tab.Children))
                {
                    yield return child;
                }
            }
        }

        /// <summary>
        /// Finds the collection that contains the specified tab.
        /// </summary>
        public ObservableCollection<BrowserTab> FindContainingCollection(BrowserTab tab)
        {
            if (Tabs.Contains(tab))
                return Tabs;

            foreach (BrowserTab parent in FlattenedTabs)
            {
                if (parent.Children.Contains(tab))
                    return parent.Children;
            }

            throw new ArgumentException("Tab not found in tree", nameof(tab));
        }

        /// <summary>
        /// Returns the parent tab, or null if the tab is at the root level.
        /// </summary>
        public BrowserTab? FindParentTab(BrowserTab tab)
        {
            if (Tabs.Contains(tab))
                return null;

            foreach (BrowserTab parent in FlattenedTabs)
            {
                if (parent.Children.Contains(tab))
                    return parent;
            }

            throw new ArgumentException("Tab not found in tree", nameof(tab));
        }

        /// <summary>
        /// Non-throwing <see cref="FindParentTab"/>: false when the tab is not
        /// in this group's tree; otherwise <paramref name="parent"/> is the
        /// parent tab, or null at the root level.
        /// </summary>
        public bool TryFindParentTab(BrowserTab tab, out BrowserTab? parent)
        {
            parent = null;
            if (Tabs.Contains(tab))
                return true;

            foreach (BrowserTab candidate in FlattenedTabs)
            {
                if (candidate.Children.Contains(tab))
                {
                    parent = candidate;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The top-level tab that <paramref name="tab"/> is nested under, or the tab itself.</summary>
        public BrowserTab TopLevelTab(BrowserTab tab)
        {
            while (TryFindParentTab(tab, out BrowserTab? parent) && parent != null)
                tab = parent;
            return tab;
        }

        public void AddTab(BrowserTab tab)
        {
            Tabs.Add(tab);
            NotifyTreeChanged();
        }

        public void InsertTabAfter(BrowserTab newTab, BrowserTab referenceTab)
        {
            ObservableCollection<BrowserTab> collection;
            try { collection = FindContainingCollection(referenceTab); }
            catch (ArgumentException) { collection = Tabs; }
            int index = collection.IndexOf(referenceTab);
            collection.Insert(index + 1, newTab);
            NotifyTreeChanged();
        }

        /// <summary>
        /// Removes a tab from the tree. Its children take its place, in order,
        /// which is also where the core's delete leaves their saved rows.
        /// Does not handle active tab switching — callers should use
        /// TabGroupViewModel.RemoveTab() for that.
        /// </summary>
        public void RemoveTab(BrowserTab tab)
        {
            ObservableCollection<BrowserTab> containingCollection;
            try
            {
                containingCollection = FindContainingCollection(tab);
            }
            catch (ArgumentException)
            {
                return; // Tab not found
            }

            int index = containingCollection.IndexOf(tab);
            containingCollection.RemoveAt(index);
            foreach (BrowserTab child in tab.Children)
                containingCollection.Insert(index++, child);
            NotifyTreeChanged();
        }

        /// <summary>
        /// Adds a tab as the last one nested under <paramref name="parent"/>.
        /// </summary>
        public void AddChildTab(BrowserTab parent, BrowserTab tab)
        {
            parent.Children.Add(tab);
            NotifyTreeChanged();
        }

        /// <summary>
        /// Pinned tabs live at the root and nest nothing, as in the core. Lifts
        /// a tab that was just pinned out of its parent and lets its children
        /// take its place.
        /// </summary>
        public void LiftPinnedTab(BrowserTab tab)
        {
            if (!TryFindParentTab(tab, out BrowserTab? parent) || (parent == null && tab.Children.Count == 0))
                return;

            int rootIndex = Tabs.IndexOf(TopLevelTab(tab));

            BrowserTab[] children = [.. tab.Children];
            ObservableCollection<BrowserTab> siblings = parent?.Children ?? Tabs;
            int index = siblings.IndexOf(tab);
            siblings.RemoveAt(index);
            tab.Children.Clear();
            foreach (BrowserTab child in children)
                siblings.Insert(index++, child);
            Tabs.Insert(rootIndex, tab);
            NotifyTreeChanged();
        }

        /// <summary>
        /// Moves a tab, with everything nested under it, to just before
        /// <paramref name="before"/> and next to it in the tree, or to the end
        /// of the top level when that is null. Pinned tabs stay ahead of the
        /// others. False when there is nothing to move.
        /// </summary>
        public bool MoveTabBefore(BrowserTab tab, BrowserTab? before)
        {
            if (!TabExists(tab) || tab == before
                || (before != null && (!TabExists(before) || FlattenTabs(tab.Children).Contains(before))))
                return false;

            _ = FindContainingCollection(tab).Remove(tab);
            if (before != null && before.IsPinned == tab.IsPinned)
            {
                ObservableCollection<BrowserTab> siblings = FindContainingCollection(before);
                siblings.Insert(siblings.IndexOf(before), tab);
            }
            else if (tab.IsPinned)
            {
                BrowserTab? lastPinned = Tabs.LastOrDefault(t => t.IsPinned);
                Tabs.Insert(lastPinned == null ? 0 : Tabs.IndexOf(lastPinned) + 1, tab);
            }
            else if (before != null && Tabs.FirstOrDefault(t => !t.IsPinned) is { } firstUnpinned)
            {
                Tabs.Insert(Tabs.IndexOf(firstUnpinned), tab);
            }
            else
            {
                Tabs.Add(tab);
            }
            NotifyTreeChanged();
            return true;
        }

        /// <summary>
        /// The saved tab that follows <paramref name="tab"/> and everything
        /// nested under it, or 0 at the end: the core's "insert before" row for
        /// this place in the tree. Pinned tabs don't count, because their rows
        /// aren't in the group's own order.
        /// </summary>
        public long NextSavedTabId(BrowserTab tab)
        {
            var nested = new HashSet<BrowserTab>(FlattenTabs(tab.Children)) { tab };
            return FlattenedTabs
                .SkipWhile(t => t != tab)
                .FirstOrDefault(t => !nested.Contains(t) && !t.IsPinned && t.Id != 0)?.Id ?? 0;
        }

        /// <summary>
        /// Removes a tab, promoting its first child to take its place.
        /// Remaining children become children of the promoted first child.
        /// </summary>
        public void RemoveTabConvertFirstChild(BrowserTab tab)
        {
            ObservableCollection<BrowserTab> containingCollection;
            try
            {
                containingCollection = FindContainingCollection(tab);
            }
            catch (ArgumentException)
            {
                return;
            }

            int index = containingCollection.IndexOf(tab);
            _ = containingCollection.Remove(tab);

            if (tab.Children.Count > 0)
            {
                BrowserTab firstChild = tab.Children[0];
                containingCollection.Insert(index, firstChild);
                for (int i = 1; i < tab.Children.Count; i++)
                    firstChild.Children.Add(tab.Children[i]);
            }

            NotifyTreeChanged();
        }

        public bool TabExists(BrowserTab tab)
        {
            foreach (BrowserTab t in FlattenedTabs)
            {
                if (t == tab)
                    return true;
            }

            return false;
        }

        private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(DisplayName));

        /// <summary>
        /// Refreshes FlattenedTabCollection after the tab tree structure has changed.
        /// </summary>
        public void NotifyTreeChanged()
        {
            FlattenedTabCollection.Refresh();
            OnPropertyChanged(nameof(DisplayName));
        }
    }
}
