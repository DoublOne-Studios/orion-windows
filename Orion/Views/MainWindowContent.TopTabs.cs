using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Windows.Foundation;
using Windows.Graphics;

namespace Orion
{
    /// <summary>
    /// The Top tabs layout: spaces, favourites and tabs in the title bar, and
    /// the address bar in a toolbar under it. The colours, the page frame and
    /// the lists' data are shared with the sidebar layout
    /// (MainWindowContent.SidebarLayout.cs).
    /// </summary>
    public sealed partial class MainWindowContent
    {
        private const double TopTabMinWidth = 64;
        private const double TopTabMaxWidth = 220;
        /// <summary>A pinned tab, or any tab while titles are off: just the site badge.</summary>
        private const double TopTabIconWidth = 38;
        /// <summary>What favourites leave for the tabs: three narrow ones and the new tab button.</summary>
        private const double TopTabsMinRoom = 240;
        private const double TopFavoriteWidth = 36;
        /// <summary>From a tab's left edge to the middle of its site badge.</summary>
        private const double TopTabBadgeCenter = 19;

        /// <summary>
        /// The active space's tabs in strip order: a mirror of the tab tree,
        /// which the ListView reorders while the user drags.
        /// </summary>
        private readonly ObservableCollection<BrowserTab> _topTabs = [];
        private readonly Dictionary<BrowserTab, NestedTabRows.FlowSegment> _topTabFlows = [];
        private double _topTabWidth = TopTabMaxWidth;
        private bool _syncingTopTabs;
        /// <summary>No favourite tile fits, so tabs that opened from one need a row of their own.</summary>
        private bool _topFavoritesHidden;

        private void InitializeTopTabs()
        {
            TopTabStrip.ItemsSource = _topTabs;
            TopTabsHost.SizeChanged += (_, _) =>
            {
                UpdateTopFavoritesWidth();
                UpdateTopTabWidths();
            };
            AppTitleBar.SizeChanged += (_, _) =>
            {
                UpdateTopFavoritesWidth();
                QueueTitleBarRegions();
            };
            TitleLeftHeader.SizeChanged += (_, _) => QueueTitleBarRegions();
            foreach (FrameworkElement part in SidebarTitleBarParts.Concat(TopTabsTitleBarParts))
                part.SizeChanged += (_, _) => QueueTitleBarRegions();
            AppTitleBar.Loaded += (_, _) =>
            {
                XamlRoot.Changed -= OnXamlRootChangedForTitleBar;
                XamlRoot.Changed += OnXamlRootChangedForTitleBar;
                QueueTitleBarRegions();
            };
        }

        /// <summary>
        /// Favourites get up to a third of the title bar, in whole tiles, as
        /// long as the tabs keep enough room for a few of them.
        /// </summary>
        private void UpdateTopFavoritesWidth()
        {
            if (IsSidebarLayout)
                return;
            // The line after them goes when no tile fits. Its room counts either
            // way, or the two would take turns.
            double line = TopFavoritesDivider.Width + TopFavoritesDivider.Margin.Left + TopFavoritesDivider.Margin.Right;
            double shared = TopTabsHost.ActualWidth + TopFavoritesScroller.ActualWidth
                - (TopFavoritesDivider.Visibility == Visibility.Visible ? 0 : line);
            double room = Math.Min(AppTitleBar.ActualWidth * 0.35, shared - TopTabsMinRoom);
            double tiles = Math.Floor((room + TopFavoritesPanel.Spacing) / (TopFavoriteWidth + TopFavoritesPanel.Spacing));
            TopFavoritesDivider.Visibility = tiles < 1 ? Visibility.Collapsed : Visibility.Visible;
            TopFavoritesScroller.MaxWidth = tiles < 1
                ? 0 : (tiles * (TopFavoriteWidth + TopFavoritesPanel.Spacing)) - TopFavoritesPanel.Spacing;
            if (_topFavoritesHidden != tiles < 1)
            {
                _topFavoritesHidden = tiles < 1;
                // After this layout pass: it changes the strip's items.
                _ = DispatcherQueue.TryEnqueue(SyncTabLists);
            }
        }

        /// <summary>Whether a favourite tile that shows right now already stands for this tab.</summary>
        private bool HasFavoriteTile(BrowserTab tab) =>
            (IsSidebarLayout || !_topFavoritesHidden) && IsOwnedFavorite(tab);

        /// <summary>The strip's rows: pinned tabs first, then the tab tree in order.</summary>
        private List<NestedTabRows.Row> BuildTopTabRows()
        {
            if (ViewModel.ActiveGroup is not { } group)
                return [];
            BrowserTab[] tabs = [.. group.Model.FlattenedTabs.Where(t => !HasFavoriteTile(t))];
            IEnumerable<NestedTabRows.Row> pinned =
                tabs.Where(t => t.IsPinned).Select(t => new NestedTabRows.Row(t, 0, 0));
            IEnumerable<NestedTabRows.Row> others = ViewModel.ShowNestedVerticalTabs
                ? NestedTabRows.Build(group.Model.Tabs, t => t.IsPinned || HasFavoriteTile(t), showFolded: true)
                : tabs.Where(t => !t.IsPinned).Select(t => new NestedTabRows.Row(t, 0, 0));
            return [.. pinned, .. others];
        }

        private void SyncTopTabs()
        {
            PruneFavoriteTabs();
            List<NestedTabRows.Row> rows = BuildTopTabRows();
            List<NestedTabRows.FlowSegment> flows = NestedTabRows.FlowSegments([.. rows.Select(r => r.IndentLevel)]);
            _topTabFlows.Clear();
            for (int i = 0; i < rows.Count; i++)
                _topTabFlows[rows[i].Tab] = flows[i];

            _syncingTopTabs = true;
            try { _ = UpdateTabRows(_topTabs, [.. rows.Select(r => r.Tab)]); }
            finally { _syncingTopTabs = false; }

            SyncTopTabSelection();
            UpdateTopTabWidths();
        }

        private void ClearTopTabs()
        {
            _topTabFlows.Clear();
            _syncingTopTabs = true;
            try { _topTabs.Clear(); }
            finally { _syncingTopTabs = false; }
        }

        /// <summary>Marks the active tab in the strip; none when a favourite tile shows it.</summary>
        private void SyncTopTabSelection()
        {
            BrowserTab? active = ViewModel.ActiveTab is { } tab && _topTabs.Contains(tab) ? tab : null;
            if (ReferenceEquals(TopTabStrip.SelectedItem, active))
                return;
            _syncingTopTabs = true;
            try { TopTabStrip.SelectedItem = active; }
            finally { _syncingTopTabs = false; }
            if (active != null)
                TopTabStrip.ScrollIntoView(active);
        }

        private void TopTabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingTopTabs || IsSidebarLayout)
                return;
            if (TopTabStrip.SelectedItem is BrowserTab tab)
            {
                if (tab != ViewModel.ActiveTab)
                    SwitchToTab(tab);
            }
            else
            {
                // Ctrl+click deselects, but one tab is always the active one.
                _ = DispatcherQueue.TryEnqueue(SyncTopTabSelection);
            }
        }

        /// <summary>
        /// Shares the room between the tabs. The width goes on the containers,
        /// not on BrowserTab: windows that show the same saved space share its
        /// tabs, and each has its own width.
        /// </summary>
        private void UpdateTopTabWidths()
        {
            if (IsSidebarLayout || TopTabsHost.ActualWidth <= 0)
                return;
            double available = Math.Max(0, TopTabsHost.ActualWidth
                - TopNewTabButton.Width - TopNewTabButton.Margin.Left);
            int icons = _topTabs.Count(IsIconOnlyTopTab);
            int titled = _topTabs.Count - icons;
            double stripWidth = available;
            if (titled > 0)
            {
                double iconRoom = icons * TopTabIconWidth;
                double each = Math.Floor((available - iconRoom) / titled);
                if (each < TopTabMinWidth)
                {
                    // They scroll then: fit whole tabs, not a cut one at the end.
                    double visible = Math.Max(1, Math.Floor((available - iconRoom) / TopTabMinWidth));
                    each = Math.Floor((available - iconRoom) / visible);
                    stripWidth = Math.Min(available, iconRoom + (visible * Math.Max(each, TopTabMinWidth)));
                }
                _topTabWidth = Math.Clamp(each, TopTabMinWidth, TopTabMaxWidth);
            }
            bool resized = TopTabStrip.MaxWidth != stripWidth;
            TopTabStrip.MaxWidth = stripWidth;
            foreach (BrowserTab tab in _topTabs)
            {
                if (TopTabStrip.ContainerFromItem(tab) is SelectorItem container)
                    ApplyTopTab(container, tab);
            }
            if (resized)
            {
                // Once the new widths are laid out.
                _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (TopTabStrip.SelectedItem is { } active)
                        TopTabStrip.ScrollIntoView(active);
                });
            }
        }

        private bool IsIconOnlyTopTab(BrowserTab tab) => tab.IsPinned || !ViewModel.ShowWebsiteTitlesInTabs;

        private void TopTabStrip_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (!args.InRecycleQueue && args.Item is BrowserTab tab)
                ApplyTopTab(args.ItemContainer, tab);
        }

        /// <summary>Sets a tab container's width and its piece of the line under its flow.</summary>
        private void ApplyTopTab(SelectorItem container, BrowserTab tab)
        {
            bool iconOnly = IsIconOnlyTopTab(tab);
            container.Width = iconOnly ? TopTabIconWidth : _topTabWidth;
            if (container.ContentTemplateRoot is not FrameworkElement root)
                return;
            // No room next to the badge; middle-click and the menu still close it.
            if (root.FindName("CloseButton") is Button close)
                close.MaxWidth = iconOnly ? 0 : double.PositiveInfinity;
            if (root.FindName("FlowLine") is not Border line)
                return;

            const double Thickness = 1.5;
            const double Radius = 6;
            NestedTabRows.FlowSegment segment = _topTabFlows.GetValueOrDefault(tab);
            line.Visibility = segment == NestedTabRows.FlowSegment.None ? Visibility.Collapsed : Visibility.Visible;
            bool start = segment == NestedTabRows.FlowSegment.Start;
            bool end = segment == NestedTabRows.FlowSegment.End;
            line.HorizontalAlignment = end ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            line.Width = end ? TopTabBadgeCenter + (Thickness / 2) : double.NaN;
            line.Margin = new Thickness(start ? TopTabBadgeCenter - (Thickness / 2) : 0, 0, 0, 1);
            line.BorderThickness = new Thickness(start ? Thickness : 0, 0, end ? Thickness : 0, Thickness);
            line.CornerRadius = new CornerRadius(0, 0, end ? Radius : 0, start ? Radius : 0);
        }

        private void TopTabStrip_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            if (args.Items.FirstOrDefault() is BrowserTab tab
                && !_topTabs.SequenceEqual(BuildTopTabRows().Select(r => r.Tab)))
            {
                int next = _topTabs.IndexOf(tab) + 1;
                ViewModel.MoveTab(tab, next < _topTabs.Count ? _topTabs[next] : null);
            }
            // The tree decides: pinned tabs stay first, nested tabs move along.
            SyncTopTabs();
        }

        private void TopTab_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BrowserTab { IsPinned: false } tab }
                && e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
            {
                CloseTab(tab);
                e.Handled = true;
            }
        }

        private void TopTab_RightTapped(object sender, RightTappedRoutedEventArgs args)
        {
            if (sender is not FrameworkElement { Tag: BrowserTab tab } element)
                return;
            HideTabHoverPreview();
            BuildTabContextMenu(tab).ShowAt(element, new FlyoutShowOptions { Position = args.GetPosition(element) });
        }

        // The parts of the title bar that take clicks in each layout. The rest
        // of it drags the window.
        private FrameworkElement[] SidebarTitleBarParts =>
            [FlatSidebarToggleButton, TitleNavHost, TitleTrailingHost, TitleActionsHost];

        private FrameworkElement[] TopTabsTitleBarParts =>
            [FlatSidebarToggleButton, TopTabsLead, TopTabsPanel];

        private bool _titleBarRegionsQueued;

        private void OnXamlRootChangedForTitleBar(XamlRoot sender, XamlRootChangedEventArgs args) =>
            QueueTitleBarRegions();

        /// <summary>
        /// Updates which parts of the title bar take clicks. TitleBar only does
        /// this itself when its own size changes, and then hands its whole
        /// content area to the app, so nothing beside the tabs would drag the
        /// window. Queued to run after TitleBar's own update.
        /// </summary>
        private void QueueTitleBarRegions()
        {
            if (_titleBarRegionsQueued)
                return;
            _titleBarRegionsQueued = DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    _titleBarRegionsQueued = false;
                    UpdateTitleBarRegions();
                });
        }

        private void UpdateTitleBarRegions()
        {
            if (ParentWindow?.AppWindow is not { } appWindow || !AppTitleBar.IsLoaded
                || AppTitleBar.XamlRoot is not { } root || AppTitleBar.Visibility != Visibility.Visible)
                return;

            double scale = root.RasterizationScale;
            var rects = new List<RectInt32>();
            foreach (FrameworkElement part in IsSidebarLayout ? SidebarTitleBarParts : TopTabsTitleBarParts)
            {
                if (part.ActualWidth <= 0 || part.ActualHeight <= 0)
                    continue;
                Rect bounds = part.TransformToVisual(null)
                    .TransformBounds(new Rect(0, 0, part.ActualWidth, part.ActualHeight));
                rects.Add(new RectInt32(
                    (int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
                    (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale)));
            }
            InputNonClientPointerSource.GetForWindowId(appWindow.Id)
                .SetRegionRects(NonClientRegionKind.Passthrough, [.. rects]);
        }
    }
}
