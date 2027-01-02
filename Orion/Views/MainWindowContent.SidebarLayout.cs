using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Windows.Foundation;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// The window's two layouts and what they share. In the sidebar layout
    /// (TabLayout.vertical) the address bar, favourites and tabs live in a
    /// sidebar, and the title bar shrinks to navigation buttons plus the page
    /// title. Top tabs puts them above the page instead, see
    /// MainWindowContent.TopTabs.cs. Both sit on the window's Mica, tinted in
    /// the space's colour, with the page in a rounded frame. ApplyLayout
    /// switches by moving the same controls between two sets of hosts.
    /// </summary>
    public sealed partial class MainWindowContent
    {
        private const double PageFrameInset = 8;
        private const double PageFrameRadius = 10;

        private static readonly Windows.UI.ViewManagement.AccessibilitySettings s_accessibility = new();

        private bool _wasSidebarLayout;
        private bool _layoutApplied;
        private BrowserTab? _observedSidebarTab;
        private TabGroup? _observedSidebarGroup;
        private readonly Dictionary<string, (Button Tile, Image Img, TextBlock Initial, Border Badge)> _favoriteTileSlots =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The tab a favourite tile opened, per space and host. Kept per group
        /// so switching spaces neither loses nor reuses another space's tab.
        /// </summary>
        private readonly Dictionary<TabGroup, Dictionary<string, BrowserTab>> _favoriteTabsByGroup = [];
        private readonly System.Collections.ObjectModel.ObservableCollection<BrowserTab> _sidebarTodayTabs = [];

        // Pinned rows are built in code; each rendered pinned tab is observed
        // so its row keeps the live title (and icon) while another tab is active.
        private readonly List<BrowserTab> _observedPinnedTabs = [];
        private readonly Dictionary<BrowserTab, TextBlock> _pinnedTitleTexts = [];

        private bool IsSidebarLayout => ViewModel.TabLayout == TabLayout.vertical;

        private void InitializeSidebarLayout()
        {
            // Always a flat list: SyncSidebarTodayTabs indents nested tabs itself.
            VerticalTabStrip.ItemsSource = _sidebarTodayTabs;
            InitializeTopTabs();
            ViewModel.PropertyChanged += OnSidebarLayoutViewModelChanged;
            ViewModel.TabGroups.CollectionChanged += (_, _) => RefreshSpaceDots();
            ViewModel.SpaceStylePersistenceFailed += ShowSpaceStyleSaveError;
            ViewModel.GroupSaveFailed += ShowGroupSaveError;
            SpaceColors.Changed += OnSpaceStyleChanged;
            SettingsPageContent.CategoryChanged += (_, _) =>
            {
                UpdateSidebarAddressDisplay();
                UpdatePageTitleDisplay();
            };
            ActualThemeChanged += (_, _) =>
            {
                UpdateSpaceTint();
                UpdatePageFrame();
                RefreshPinnedTabs();
                RefreshFavoriteTileStates();
                QueueNestedTabLines();
            };
            SidebarPaneHeader.SizeChanged += (_, _) => UpdateVerticalTabScrollViewerHeight();
            ObserveActiveGroupForPinned(ViewModel.ActiveGroup?.Model);
            ObserveActiveTabForChrome(ViewModel.ActiveTab);
            ApplyLayout();
        }

        private void OnSidebarLayoutViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainWindowViewModel.TabLayout):
                    ApplyLayout();
                    break;
                case nameof(MainWindowViewModel.ActiveGroup):
                    ObserveActiveGroupForPinned(ViewModel.ActiveGroup?.Model);
                    UpdateSpaceTint();
                    RefreshSpaceDots();
                    RefreshPinnedTabs();
                    SyncTabLists();
                    RefreshFavoriteTileStates();
                    break;
                case nameof(MainWindowViewModel.ActiveTab):
                    ObserveActiveTabForChrome(ViewModel.ActiveTab);
                    UpdateSidebarAddressDisplay();
                    UpdatePageTitleDisplay();
                    RefreshPinnedTabs();
                    RefreshFavoriteTileStates();
                    break;
                case nameof(MainWindowViewModel.ShowSidebar):
                case nameof(MainWindowViewModel.IsChromeHiddenForFullscreen):
                    UpdateSidebarTitleHeaderWidth();
                    UpdatePageFrame();
                    QueueTitleBarRegions();
                    break;
                case nameof(MainWindowViewModel.ShowNestedVerticalTabs):
                    SyncTabLists();
                    break;
                case nameof(MainWindowViewModel.ShowTopFavorites):
                    if (!IsSidebarLayout)
                        RefreshFavorites();
                    break;
                case nameof(MainWindowViewModel.ShowBookmarksBar):
                    RefreshBookmarksBar();
                    break;
                case nameof(MainWindowViewModel.ShowWebsiteTitlesInTabs):
                    UpdateTopTabWidths();
                    break;
            }
        }

        private void ObserveActiveTabForChrome(BrowserTab? tab)
        {
            if (_observedSidebarTab != null)
                _observedSidebarTab.PropertyChanged -= OnObservedSidebarTabChanged;
            _observedSidebarTab = tab;
            if (tab != null)
                tab.PropertyChanged += OnObservedSidebarTabChanged;
        }

        private void OnObservedSidebarTabChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(BrowserTab.Title) or nameof(BrowserTab.Url))
            {
                UpdateSidebarAddressDisplay();
                UpdatePageTitleDisplay();
            }
            if (e.PropertyName == nameof(BrowserTab.IsPinned) || e.PropertyName == nameof(BrowserTab.FaviconImage))
            {
                RefreshPinnedTabs();
                if (e.PropertyName == nameof(BrowserTab.IsPinned))
                    SyncTabLists();
            }
        }

        private void ObserveActiveGroupForPinned(TabGroup? group)
        {
            // Root changes arrive on Tabs; child-tab changes only through
            // NotifyTreeChanged (FlattenedTabCollection's Reset), which the
            // flat tab lists need too.
            if (_observedSidebarGroup != null)
            {
                _observedSidebarGroup.Tabs.CollectionChanged -= OnActiveGroupTabsChangedForPinned;
                _observedSidebarGroup.FlattenedTabCollection.CollectionChanged -= OnActiveGroupTabsChangedForPinned;
            }
            _observedSidebarGroup = group;
            if (group != null)
            {
                group.Tabs.CollectionChanged += OnActiveGroupTabsChangedForPinned;
                group.FlattenedTabCollection.CollectionChanged += OnActiveGroupTabsChangedForPinned;
            }
        }

        /// <summary>Detaches from the observed group, tab and view model (window close).</summary>
        private void CleanupSidebarLayout()
        {
            SpaceColors.Changed -= OnSpaceStyleChanged;
            ViewModel.SpaceStylePersistenceFailed -= ShowSpaceStyleSaveError;
            ViewModel.GroupSaveFailed -= ShowGroupSaveError;
            ViewModel.PropertyChanged -= OnSidebarLayoutViewModelChanged;
            ObserveActiveGroupForPinned(null);
            ObserveActiveTabForChrome(null);
            UnobservePinnedTabs();
        }

        private void ShowSpaceStyleSaveError(string message) =>
            _ = PopupDialog.ShowMessageAsync(this, "Could not save space style", message);

        private void ShowGroupSaveError(string message) =>
            _ = PopupDialog.ShowMessageAsync(this, "Could not save space", message);

        private void OnSpaceStyleChanged(long groupId)
        {
            if (ViewModel.ActiveGroup?.Model.Id == groupId)
            {
                UpdateSpaceTint();
                QueueNestedTabLines();
            }
            RefreshSpaceDots();
        }

        private void OnActiveGroupTabsChangedForPinned(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RefreshPinnedTabs();
            SyncTabLists();
            RefreshFavoriteTileStates();
        }

        /// <summary>Brings the visible tab list in line with the active space's tabs.</summary>
        private void SyncTabLists()
        {
            if (IsSidebarLayout)
                SyncSidebarTodayTabs();
            else
                SyncTopTabs();
        }

        private void SyncSidebarTodayTabs()
        {
            if (!IsSidebarLayout || ViewModel.ActiveGroup is not { } group)
                return;

            PruneFavoriteTabs();
            // A pinned or favourite-owned tab is listed above Today.
            bool ListedAbove(BrowserTab tab) => tab.IsPinned || IsOwnedFavorite(tab);
            List<NestedTabRows.Row> rows = ViewModel.ShowNestedVerticalTabs
                ? NestedTabRows.Build(group.Model.Tabs, ListedAbove)
                : [.. group.Model.FlattenedTabs.Where(t => !ListedAbove(t)).Select(t => new NestedTabRows.Row(t, 0, 0))];
            foreach (NestedTabRows.Row row in rows)
            {
                row.Tab.IndentLevel = row.IndentLevel;
                row.Tab.NestedCount = row.NestedCount;
            }

            if (UpdateTabRows(_sidebarTodayTabs, [.. rows.Select(r => r.Tab)]))
            {
                // Rows changed under the selection. Deferred: TreeView makes
                // the new rows' containers on the next layout pass.
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (IsSidebarLayout && ViewModel.ActiveTab is { } active)
                        VerticalTabStrip.SelectedItem = SidebarRowFor(active);
                });
            }
            QueueNestedTabLines();
        }

        /// <summary>
        /// Brings a list of tabs in line with <paramref name="desired"/>,
        /// touching only what changed so the other rows keep their state.
        /// False when nothing changed.
        /// </summary>
        private static bool UpdateTabRows(
            System.Collections.ObjectModel.ObservableCollection<BrowserTab> rows, List<BrowserTab> desired)
        {
            if (rows.SequenceEqual(desired))
                return false;

            var keep = new HashSet<BrowserTab>(desired);
            BrowserTab[] kept = [.. rows.Where(keep.Contains)];
            var keptSet = new HashSet<BrowserTab>(kept);
            if (kept.Length == 0 || !kept.SequenceEqual(desired.Where(keptSet.Contains)))
            {
                // Another space, or a new order: start over.
                rows.Clear();
                foreach (BrowserTab tab in desired)
                    rows.Add(tab);
                return true;
            }

            for (int i = rows.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(rows[i]))
                    rows.RemoveAt(i);
            }
            for (int i = 0; i < desired.Count; i++)
            {
                if (!keptSet.Contains(desired[i]))
                    rows.Insert(i, desired[i]);
            }
            return true;
        }

        /// <summary>
        /// The Today row that stands for a tab: its own, the folded tab it is
        /// nested under, or null when it is pinned or a favourite.
        /// </summary>
        private BrowserTab? SidebarRowFor(BrowserTab tab)
        {
            if (tab.IsPinned || IsOwnedFavorite(tab) || ViewModel.ActiveGroup is not { } group)
                return null;
            BrowserTab? row = tab;
            while (row != null && !_sidebarTodayTabs.Contains(row))
            {
                if (!group.Model.TryFindParentTab(row, out row))
                    return null;
            }
            return row;
        }

        private void VerticalTabStrip_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            QueueNestedTabLines();
            // At startup the active tab is selected before the list's first
            // layout. TreeView stores that SelectedItem without highlighting
            // the row, and setting the same value again does nothing.
            if (e.PreviousSize.Width == 0)
                _ = DispatcherQueue.TryEnqueue(ReselectSidebarRow);
        }

        /// <summary>Selects the active tab's row afresh, so that it is highlighted.</summary>
        private void ReselectSidebarRow()
        {
            if (!IsSidebarLayout || ViewModel.ActiveTab is not { } active)
                return;
            VerticalTabStrip.SelectedItem = null;
            VerticalTabStrip.SelectedItem = SidebarRowFor(active);
        }

        private bool _nestedTabLinesQueued;

        /// <summary>Redraws the lines between nested tabs once the rows have been laid out.</summary>
        private void QueueNestedTabLines()
        {
            if (_nestedTabLinesQueued)
                return;
            _nestedTabLinesQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _nestedTabLinesQueued = false;
                DrawNestedTabLines();
            });
        }

        // Where a row's site badge sits: TreeViewItem's side margin (4) plus the
        // gutter left by BrowserTab.SidebarRowMargin, and the badge's own size.
        private const double RowBadgeLeft = 12;
        private const double RowBadgeSize = 19;

        /// <summary>
        /// Draws, in the space's colour, a line from each tab down to the tabs
        /// nested under it. All rows are the same height, so their places
        /// follow from the list's own height.
        /// </summary>
        private void DrawNestedTabLines()
        {
            NestedTabLines.Children.Clear();
            int count = _sidebarTodayTabs.Count;
            double rowHeight = count > 0 ? VerticalTabStrip.ActualHeight / count : 0;
            if (!IsSidebarLayout || !ViewModel.ShowNestedVerticalTabs || rowHeight <= 0
                || VerticalTabStrip.Visibility != Visibility.Visible)
                return;

            const double Radius = 6;
            const double Gap = 3;
            // TreeViewItem's padding is 2 px deeper below the content than above.
            double CenterY(int row) => (rowHeight * row) + (rowHeight / 2) - 1;

            Brush? stroke = s_accessibility.HighContrast
                ? ThemeBrush("OrionTextTertiaryBrush")
                : new SolidColorBrush(SpaceAccent());

            foreach (NestedTabRows.Line line in NestedTabRows.Lines([.. _sidebarTodayTabs.Select(t => t.IndentLevel)]))
            {
                double x = RowBadgeLeft + (line.IndentLevel * NestedTabRows.IndentStep) + (RowBadgeSize / 2);
                double childBadgeLeft = RowBadgeLeft + ((line.IndentLevel + 1) * NestedTabRows.IndentStep);
                var geometry = new PathGeometry();

                var trunk = new PathFigure
                {
                    StartPoint = new Point(x, CenterY(line.ParentRow) + (RowBadgeSize / 2) + Gap),
                    IsFilled = false,
                };
                trunk.Segments.Add(new LineSegment { Point = new Point(x, CenterY(line.ChildRows[^1]) - Radius) });
                geometry.Figures.Add(trunk);

                foreach (int child in line.ChildRows)
                {
                    double y = CenterY(child);
                    var branch = new PathFigure { StartPoint = new Point(x, y - Radius), IsFilled = false };
                    branch.Segments.Add(new ArcSegment
                    {
                        Point = new Point(x + Radius, y),
                        Size = new Size(Radius, Radius),
                        SweepDirection = SweepDirection.Counterclockwise,
                    });
                    branch.Segments.Add(new LineSegment { Point = new Point(childBadgeLeft - Gap, y) });
                    geometry.Figures.Add(branch);
                }

                NestedTabLines.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = geometry,
                    Stroke = stroke,
                    StrokeThickness = 1.5,
                    Opacity = 0.8,
                });
            }
        }

        private void ApplyLayout()
        {
            bool sidebar = IsSidebarLayout;
            PlaceIn(sidebar, SidebarAddressHost, TopAddressHost, AddressPill);
            PlaceIn(sidebar, TitleNavHost, TopNavHost, TitleNavCluster);
            PlaceIn(sidebar, TitleTrailingHost, TopTrailingHost, TitleTrailingButtons);
            PlaceIn(sidebar, TitleActionsHost, TopActionsHost, TitleActions);
            PlaceIn(sidebar, SidebarSpaceDotsHost, TopSpaceDotsHost, SpaceDotsScroller);
            AddressPill.Height = sidebar ? 38 : 36;

            Visibility inSidebar = sidebar ? Visibility.Visible : Visibility.Collapsed;
            Visibility inTopTabs = sidebar ? Visibility.Collapsed : Visibility.Visible;
            SidebarTitleContent.Visibility = inSidebar;
            SidebarAddressHost.Visibility = inSidebar;
            TodayDivider.Visibility = inSidebar;
            SidebarInlineNewTabButton.Visibility = inSidebar;
            SidebarDownloadsFooterButton.Visibility = inSidebar;
            SidebarSettingsFooterButton.Visibility = inSidebar;
            TopTabsLead.Visibility = inTopTabs;
            DownloadsButton.Visibility = inTopTabs;
            SidebarPageTitle.Visibility = inTopTabs;
            SidebarNavButtons.Visibility = inTopTabs;
            _sidebarContextMenuItems[SidebarPage.tabs].Visibility = inSidebar;

            UpdateSidebarTitleHeaderWidth();

            // The sidebar lists the tabs in its own layout, and bookmarks, the
            // reading list or tab groups next to Top tabs. Switching layouts
            // shows or hides it to match; at startup the saved choice stands.
            if (!_layoutApplied || sidebar != _wasSidebarLayout)
            {
                if (_layoutApplied)
                    ViewModel.ShowSidebar = sidebar;
                if (sidebar && (_layoutApplied || ViewModel.SelectedSidebarPage == SidebarPage.windows))
                    SetSidebarPage(SidebarPage.tabs);
                else if (!sidebar)
                    SetSidebarPage(ViewModel.SelectedSidebarPage);
            }
            _wasSidebarLayout = sidebar;
            _layoutApplied = true;

            if (sidebar)
                ClearTopTabs();
            else
                _sidebarTodayTabs.Clear();
            RefreshFavorites();
            RefreshBookmarksBar();
            RefreshPinnedTabs();
            RefreshSpaceDots();
            UpdateSidebarAddressDisplay();
            UpdatePageTitleDisplay();
            UpdatePageFrame();
            UpdateSpaceTint();
            UpdateVerticalTabScrollViewerHeight();
            QueueTitleBarRegions();
        }

        /// <summary>Moves a control to its place in the current layout.</summary>
        private static void PlaceIn(bool sidebar, Border sidebarHost, Border topTabsHost, FrameworkElement control)
        {
            Border host = sidebar ? sidebarHost : topTabsHost;
            if (ReferenceEquals(host.Child, control))
                return;
            // Not through control.Parent: that can be missing at startup, and
            // WinUI throws when a control is still the child of another host.
            sidebarHost.Child = null;
            topTabsHost.Child = null;
            host.Child = control;
        }

        private void UpdateSidebarTitleHeaderWidth()
        {
            TitleLeftHeader.Width = IsSidebarLayout && ViewModel.ShowSidebar
                ? SidebarSplitView.OpenPaneLength
                : double.NaN;
        }

        private void RevealEditableAddressBar()
        {
            AddressDisplayOverlay.Visibility = Visibility.Collapsed;
            AddressBarTextBox.Opacity = 1;
            AddressBarTextBox.IsHitTestVisible = true;
        }

        private void UpdateSidebarAddressDisplay()
        {
            string url = ViewModel.ActiveTab?.Url ?? "";
            AddressInlineIcon.Glyph = InlineAddressGlyphFor(url);

            if (_isEditingAddressBar)
            {
                RevealEditableAddressBar();
                return;
            }

            (string primary, string secondary) = FormatAddressParts(url);
            if (primary.Length == 0)
            {
                RevealEditableAddressBar();
                return;
            }

            AddressPrimaryRun.Text = primary;
            AddressSecondaryRun.Text = secondary.Length > 0 ? "  " + secondary : "";
            AddressDisplayOverlay.Visibility = Visibility.Visible;
            AddressBarTextBox.Opacity = 0;
            AddressBarTextBox.IsHitTestVisible = false;
        }

        private (string Primary, string Secondary) FormatAddressParts(string url)
        {
            if (url.StartsWith("orion://settings", StringComparison.OrdinalIgnoreCase))
            {
                string slug = SettingsPageContent.CurrentCategorySlug;
                return ("Settings", slug.Length > 0 ? "/" + slug : "");
            }
            return SiteBadges.SplitAddressDisplay(url);
        }

        private static string InlineAddressGlyphFor(string url)
        {
            if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTabUrl(url))
                return PhosphorIcons.MagnifyingGlass;
            if (url.StartsWith("orion://settings", StringComparison.OrdinalIgnoreCase))
                return PhosphorIcons.SlidersHorizontal;
            if (url.StartsWith("orion://downloads", StringComparison.OrdinalIgnoreCase))
                return PhosphorIcons.DownloadSimple;
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return PhosphorIcons.LockSimple;
            return PhosphorIcons.GlobeSimple;
        }

        private void UpdatePageTitleDisplay()
        {
            BrowserTab? tab = ViewModel.ActiveTab;
            string url = tab?.Url ?? "";
            bool isInternal = string.IsNullOrEmpty(url) || url.StartsWith("orion://", StringComparison.OrdinalIgnoreCase) || url == "about:blank";

            string titleText;
            if (url.StartsWith("orion://settings", StringComparison.OrdinalIgnoreCase))
            {
                string cat = SettingsPageContent.CurrentCategoryDisplayName;
                titleText = cat.Length > 0 ? $"Settings \u00b7 {cat}" : "Settings";
            }
            else if (BrowserTab.IsNewTabUrl(url))
            {
                titleText = "New tab";
            }
            else
            {
                titleText = tab?.Title ?? "";
            }

            PageTitleText.Text = ViewModel.IsPrivate
                ? (titleText.Length > 0 ? $"Private \u00b7 {titleText}" : "Private")
                : titleText;

            // Next to the page title the page's buttons come and go with it. In
            // the Top tabs toolbar they keep their place.
            Visibility pageButtons = isInternal && IsSidebarLayout ? Visibility.Collapsed : Visibility.Visible;
            TitleBookmarkButton.Visibility = pageButtons;
            TitleCopyLinkButton.Visibility = pageButtons;
            ExtensionsButton.Visibility = pageButtons;
            MenuButton.Visibility = pageButtons;
            TitleBookmarkButton.IsEnabled = !isInternal;
            TitleCopyLinkButton.IsEnabled = !isInternal;
        }

        /// <summary>
        /// The rounded, inset page frame. The web page is a native window, so
        /// HwndHostPanel clips it to the same radius with a window region.
        /// </summary>
        private void UpdatePageFrame()
        {
            bool framed = !ViewModel.IsChromeHiddenForFullscreen;
            if (framed)
            {
                double left = ViewModel.ShowSidebar ? 0 : PageFrameInset;
                ContentAreaGrid.Margin = new Thickness(left, 0, PageFrameInset, PageFrameInset);
                ContentAreaGrid.CornerRadius = new CornerRadius(PageFrameRadius);
                ContentAreaGrid.BorderThickness = new Thickness(1);
                ContentAreaGrid.BorderBrush = ThemeBrush("OrionFrameStrokeBrush");
                ContentAreaGrid.Shadow ??= new ThemeShadow();
                ContentAreaGrid.Translation = new System.Numerics.Vector3(0, 0, 16);
                WebViewHost.ContentCornerRadius = PageFrameRadius - 1;
            }
            else
            {
                ContentAreaGrid.Margin = new Thickness(0);
                ContentAreaGrid.CornerRadius = new CornerRadius(0);
                ContentAreaGrid.BorderThickness = new Thickness(0);
                ContentAreaGrid.BorderBrush = null;
                ContentAreaGrid.Translation = System.Numerics.Vector3.Zero;
                WebViewHost.ContentCornerRadius = 0;
            }
        }

        /// <summary>Gives selected text in this window's text fields the active space's colour.</summary>
        private void UpdateTextHighlight()
        {
            if (Resources[PopupDialog.TextHighlightKey] is SolidColorBrush brush)
                brush.Color = SpaceColors.TextHighlight(SpaceAccent());
        }

        /// <summary>Draws the lines under Top tabs' flows in the active space's colour.</summary>
        private void UpdateFlowLineColor()
        {
            if (Resources["FlowLineBrush"] is not SolidColorBrush brush)
                return;
            brush.Color = s_accessibility.HighContrast
                && ThemeBrush("OrionTextTertiaryBrush") is SolidColorBrush contrast
                    ? contrast.Color
                    : SpaceAccent();
        }

        /// <summary>Washes the window in the active space's colour.</summary>
        private void UpdateSpaceTint()
        {
            UpdateTextHighlight();
            UpdateFlowLineColor();
            if (ViewModel.ActiveGroup is not { } group || s_accessibility.HighContrast)
            {
                SpaceTintLayer.Background = null;
                return;
            }

            bool light = ActualTheme == ElementTheme.Light;
            if (ViewModel.IsPrivate)
            {
                SpaceTintLayer.Background = new SolidColorBrush(
                    light ? Color.FromArgb(255, 0xEC, 0xE7, 0xF6)
                          : Color.FromArgb(255, 0x1A, 0x14, 0x29));
                return;
            }
            Color baseColor = light ? Color.FromArgb(255, 0xF1, 0xF1, 0xF4) : Color.FromArgb(255, 0x10, 0x11, 0x15);
            Color color = SpaceColors.For(group.Model.Id);
            SpaceTintLayer.Background = new SolidColorBrush(SpaceColors.Mix(baseColor, color, light ? 0.10 : 0.14));
        }

        /// <summary>
        /// Favourites: a 4x2 uniform grid at the top of the sidebar, or a row left
        /// of Top tabs. Reads the bookmarks bar, then top visited hosts, then
        /// starter sites on a blank profile.
        /// </summary>
        private void RefreshFavorites()
        {
            FavoritesPanel.Children.Clear();
            FavoritesPanel.RowDefinitions.Clear();
            FavoritesPanel.ColumnDefinitions.Clear();
            _favoriteTileSlots.Clear();

            TopFavoritesPanel.Children.Clear();

            if (!ViewModel.IsPrivate && (IsSidebarLayout || ViewModel.ShowTopFavorites))
            {
                List<(string Url, string Title)> sites = LoadFavoriteSites();
                if (IsSidebarLayout)
                    FillFavoritesGrid(sites);
                else
                    FillTopFavorites(sites);
            }
            FavoritesPanel.Visibility = FavoritesPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TopFavorites.Visibility = TopFavoritesPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            // A tile that went away (bookmark edit, history cleared) releases
            // the tab it opened, which then shows in the tab list again.
            SyncTabLists();
            RefreshFavoriteTileStates();
        }

        private void FillFavoritesGrid(List<(string Url, string Title)> sites)
        {
            if (sites.Count == 0)
                return;
            for (int c = 0; c < 4; c++)
                FavoritesPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int rows = (sites.Count + 3) / 4;
            for (int r = 0; r < rows; r++)
                FavoritesPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < sites.Count; i++)
            {
                Button tile = CreateFavoriteTile(sites[i].Url, sites[i].Title);
                Grid.SetRow(tile, i / 4);
                Grid.SetColumn(tile, i % 4);
                FavoritesPanel.Children.Add(tile);
            }
        }

        private void FillTopFavorites(List<(string Url, string Title)> sites)
        {
            foreach ((string url, string title) in sites)
            {
                Button tile = CreateFavoriteTile(url, title);
                tile.Width = TopFavoriteWidth;
                tile.Height = 34;
                TopFavoritesPanel.Children.Add(tile);
            }
        }

        private List<(string Url, string Title)> LoadFavoriteSites()
        {
            var sites = new List<(string Url, string Title)>();
            var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddUnique(string url, string title)
            {
                if (sites.Count >= 8 || string.IsNullOrEmpty(url))
                    return;
                string host = SiteBadges.HostOf(url);
                if (host.Length > 0 && !seenHosts.Add(host))
                    return;
                sites.Add((url, string.IsNullOrWhiteSpace(title) ? SiteBadges.ShortSiteName(host) : title));
            }

            try
            {
                foreach (BookmarkTreeNode node in GetBookmarkBarNodes().Where(n => !n.IsFolder && StartPage.IsWebUrl(n.Url)))
                    AddUnique(node.Url, node.Title);

                if (sites.Count < 8)
                {
                    foreach (var top in OrionBackend.GetHistoryForMenu(ViewModel.ActiveProfileId, 40)
                        .Where(h => StartPage.IsWebUrl(h.Address))
                        .GroupBy(h => SiteBadges.HostOf(h.Address), StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Key.Length > 0)
                        .OrderByDescending(g => g.Count()))
                    {
                        if (sites.Count >= 8)
                            break;
                        HistoryEntry entry = top.First();
                        string root = new Uri(entry.Address).GetLeftPart(UriPartial.Authority) + "/";
                        AddUnique(root, SiteBadges.ShortSiteName(top.Key));
                    }
                }
            }
            catch
            {
                // Core module unavailable in unit test contexts.
            }

            if (sites.Count == 0)
            {
                foreach ((string title, string url) in StarterSites.All)
                    AddUnique(url, title);
            }

            return sites;
        }

        /// <summary>Renders pinned tabs in a dedicated "Pinned" section above Today.</summary>
        private void RefreshPinnedTabs()
        {
            PinnedTabsPanel.Children.Clear();
            UnobservePinnedTabs();
            if (!IsSidebarLayout || ViewModel.ActiveGroup is not { } group)
            {
                PinnedSection.Visibility = Visibility.Collapsed;
                return;
            }

            // Today leaves out every pinned tab, nested ones included.
            List<BrowserTab> pinned = [.. group.Model.FlattenedTabs.Where(t => t.IsPinned)];
            foreach (BrowserTab tab in pinned)
            {
                bool active = ReferenceEquals(tab, ViewModel.ActiveTab);
                var badge = new Border
                {
                    Width = 19,
                    Height = 19,
                    CornerRadius = new CornerRadius(5),
                    Background = tab.SiteBadgeBrush,
                    Margin = new Thickness(0, 0, 10, 0),
                    Child = tab.FaviconImage != null
                        ? new Image
                        {
                            Width = 16,
                            Height = 16,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Source = tab.FaviconImage,
                            Stretch = Stretch.Uniform,
                        }
                        : BrowserTab.IsNewTabUrl(tab.Url)
                        ? new FontIcon
                        {
                            FontFamily = Application.Current.Resources["OrionIconFont"] as FontFamily,
                            FontSize = 13,
                            Glyph = PhosphorIcons.Plus,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        }
                        : new TextBlock
                        {
                            Text = tab.SiteBadgeText,
                            FontSize = 10.5,
                            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                };
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(badge);
                var titleText = new TextBlock
                {
                    Text = tab.Title,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = ThemeBrush(active ? "OrionTextPrimaryBrush" : "OrionTextSecondaryBrush"),
                };
                Grid.SetColumn(titleText, 1);
                row.Children.Add(titleText);
                _pinnedTitleTexts[tab] = titleText;
                tab.PropertyChanged += OnPinnedTabChanged;
                _observedPinnedTabs.Add(tab);

                var btn = new Button
                {
                    Height = 33,
                    Padding = new Thickness(10, 0, 10, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(0),
                    Background = active ? ThemeBrush("OrionRowSelectedBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Content = row,
                };
                BrowserTab captured = tab;
                btn.Click += (_, _) => SwitchToTab(captured);
                // Built when asked for: what it closes and can reload changes
                // while this button stays.
                MenuFlyout? menu = null;
                btn.ContextRequested += (_, e) =>
                {
                    menu = BuildTabContextMenu(captured);
                    if (e.TryGetPosition(btn, out Point position))
                        menu.ShowAt(btn, new FlyoutShowOptions { Position = position });
                    else
                        menu.ShowAt(btn);
                    e.Handled = true;
                };
                // Press and hold that turns into a drag.
                btn.ContextCanceled += (_, _) => menu?.Hide();
                PinnedTabsPanel.Children.Add(btn);
            }

            PinnedSection.Visibility = pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UnobservePinnedTabs()
        {
            foreach (BrowserTab tab in _observedPinnedTabs)
                tab.PropertyChanged -= OnPinnedTabChanged;
            _observedPinnedTabs.Clear();
            _pinnedTitleTexts.Clear();
        }

        private void OnPinnedTabChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not BrowserTab tab)
                return;
            if (e.PropertyName == nameof(BrowserTab.Title))
            {
                if (_pinnedTitleTexts.TryGetValue(tab, out TextBlock? text))
                    text.Text = tab.Title;
                return;
            }
            // The active tab's icon and pin changes already rebuild via
            // OnObservedSidebarTabChanged; this covers the background ones.
            if (ReferenceEquals(tab, _observedSidebarTab))
                return;
            if (e.PropertyName is nameof(BrowserTab.FaviconImage) or nameof(BrowserTab.IsPinned))
            {
                RefreshPinnedTabs();
                if (e.PropertyName == nameof(BrowserTab.IsPinned))
                    SyncTabLists();
            }
        }

        private void FlatSidebarToggle_Click(object sender, RoutedEventArgs e) =>
            ViewModel.ShowSidebar = !ViewModel.ShowSidebar;

        private void SidebarInlineNewTab_Click(object sender, RoutedEventArgs e) =>
            ShowCommandPalette();

        private void SidebarSettingsFooter_Click(object sender, RoutedEventArgs e) =>
            OpenSettingsTab();

        /// <summary>
        /// Space switcher: a coloured dot per tab group in the sidebar footer (or left of Top tabs), plus a '+' button.
        /// </summary>
        private void RefreshSpaceDots()
        {
            SpaceDotsPanel.Children.Clear();
            Button? activeButton = null;
            foreach (TabGroupViewModel group in ViewModel.TabGroups)
            {
                bool active = ReferenceEquals(group, ViewModel.ActiveGroup);
                Color color = SpaceColors.For(group.Model.Id);
                string? emoji = SpaceColors.GetEmoji(group.Model.Id);
                UIElement dotContent;
                if (emoji != null)
                {
                    dotContent = new TextBlock
                    {
                        Text = emoji,
                        FontSize = active ? 13 : 11,
                        Opacity = active ? 1.0 : 0.75,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                }
                else
                {
                    dotContent = new Microsoft.UI.Xaml.Shapes.Ellipse
                    {
                        Width = active ? 9 : 7,
                        Height = active ? 9 : 7,
                        Fill = new SolidColorBrush(active ? color : SpaceColors.WithAlpha(color, 0x8C)),
                    };
                }
                var ring = new Border
                {
                    Padding = new Thickness(active ? 2 : 0),
                    CornerRadius = new CornerRadius(99),
                    BorderThickness = new Thickness(active ? 1.5 : 0),
                    BorderBrush = active ? new SolidColorBrush(SpaceColors.WithAlpha(color, 0x80)) : null,
                    Child = dotContent,
                };
                var button = new Button
                {
                    Style = ChromeIconButtonStyle,
                    Width = 22,
                    Height = 26,
                    Padding = new Thickness(0),
                    Content = ring,
                    Tag = group,
                };
                string label = emoji != null ? $"{emoji} {group.DisplayName}" : group.DisplayName;
                ToolTipService.SetToolTip(button, label);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Space " + group.DisplayName);
                button.Click += (_, _) => ViewModel.SelectTabGroup(group.Model);
                MenuFlyout flyout = CreateTabGroupContextMenu(group.Model, g => _ = ShowEditGroupDialog(g));
                button.ContextFlyout = flyout;
                SpaceDotsPanel.Children.Add(button);
                if (active)
                    activeButton = button;

                // Space styles are written to disk: a private window's
                // in-memory space never gets them.
                if (ViewModel.IsPrivate)
                    continue;

                flyout.Items.Add(new MenuFlyoutSeparator());

                long groupId = group.Model.Id;
                var colorMenu = new MenuFlyoutSubItem { Text = "Space Color" };
                for (int i = 0; i < SpaceColors.NamedPalette.Length; i++)
                {
                    int idx = i;
                    var (name, swatchColor) = SpaceColors.NamedPalette[i];
                    var item = new MenuFlyoutItem { Text = name };
                    item.Icon = new FontIcon
                    {
                        FontFamily = PhosphorIcons.FillFont,
                        Glyph = "\uE18C", // Circle
                        Foreground = new SolidColorBrush(swatchColor),
                        FontSize = 12,
                    };
                    item.Click += (_, _) =>
                    {
                        if (!SpaceColors.SetColorOverride(groupId, idx))
                            ShowSpaceStyleSaveError("Could not write space color preference to disk.");
                    };
                    colorMenu.Items.Add(item);
                }
                var resetColor = new MenuFlyoutItem { Text = "Default Color" };
                resetColor.Click += (_, _) =>
                {
                    if (!SpaceColors.SetColorOverride(groupId, null))
                        ShowSpaceStyleSaveError("Could not write space color preference to disk.");
                };
                colorMenu.Items.Add(new MenuFlyoutSeparator());
                colorMenu.Items.Add(resetColor);
                flyout.Items.Add(colorMenu);

                var iconMenu = new MenuFlyoutSubItem { Text = "Space Icon" };
                string[] quickEmojis = ["\uD83D\uDCBC", "\uD83D\uDE80", "\uD83D\uDCDA", "\u2728", "\uD83C\uDFE0", "\uD83C\uDFA8"];
                foreach (string e in quickEmojis)
                {
                    string chosen = e;
                    var item = new MenuFlyoutItem { Text = chosen };
                    item.Click += (_, _) =>
                    {
                        if (!SpaceColors.SetEmojiOverride(groupId, chosen))
                            ShowSpaceStyleSaveError("Could not write space icon preference to disk.");
                    };
                    iconMenu.Items.Add(item);
                }
                var clearIcon = new MenuFlyoutItem { Text = "Use Dot" };
                clearIcon.Click += (_, _) =>
                {
                    if (!SpaceColors.SetEmojiOverride(groupId, null))
                        ShowSpaceStyleSaveError("Could not write space icon preference to disk.");
                };
                iconMenu.Items.Add(new MenuFlyoutSeparator());
                iconMenu.Items.Add(clearIcon);
                flyout.Items.Add(iconMenu);
            }

            var add = new Button
            {
                Style = ChromeIconButtonStyle,
                Width = 22,
                Height = 26,
                Padding = new Thickness(0),
                Content = new FontIcon
                {
                    FontFamily = PhosphorIcons.RegularFont,
                    FontSize = 11,
                    Glyph = PhosphorIcons.Plus,
                    Opacity = 0.7,
                },
            };
            ToolTipService.SetToolTip(add, "New space");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "New space");
            add.Click += (_, _) => _ = ViewModel.CreateTabGroup();
            SpaceDotsPanel.Children.Add(add);

            // Many spaces scroll inside the footer; keep the current one in view.
            if (activeButton != null)
                _ = DispatcherQueue.TryEnqueue(() => activeButton.StartBringIntoView());
        }

        private Style? ChromeIconButtonStyle => Application.Current.Resources["OrionChromeIconButtonStyle"] as Style;

        /// <summary>
        /// A brush from Theme.xaml for this control's current theme, including
        /// HighContrast (falling back to Default for keys HC does not define).
        /// </summary>
        private Brush? ThemeBrush(string key)
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries
                .Select(d => d.ThemeDictionaries)
                .FirstOrDefault(t => t.ContainsKey("Default") && ((ResourceDictionary)t["Default"]).ContainsKey(key));
            if (dictionaries == null)
                return null;
            string theme = s_accessibility.HighContrast ? "HighContrast"
                : ActualTheme == ElementTheme.Light ? "Light" : "Default";
            if (dictionaries.TryGetValue(theme, out object? themed)
                && themed is ResourceDictionary themedDictionary
                && themedDictionary.TryGetValue(key, out object? brush))
            {
                return brush as Brush;
            }
            return ((ResourceDictionary)dictionaries["Default"])[key] as Brush;
        }

        private Button CreateFavoriteTile(string url, string title)
        {
            var initial = new TextBlock
            {
                Text = SiteBadges.InitialFor(title, url),
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var img = new Image
            {
                Width = 18,
                Height = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
            };
            var badgeGrid = new Grid();
            badgeGrid.Children.Add(initial);
            badgeGrid.Children.Add(img);

            var badge = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = SiteBadges.BrushFor(url, title),
                Child = badgeGrid,
            };

            var tile = new Button
            {
                Style = Application.Current.Resources["OrionFavoriteTileStyle"] as Style,
                Content = badge,
            };
            ToolTipService.SetToolTip(tile, title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, title);
            tile.Click += (_, _) => OpenFavoriteTile(url, title);
            tile.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
                {
                    OpenLink(url, OrionBackend.OpenDisposition.NewBackgroundTab, title);
                    e.Handled = true;
                }
            };
            _ = LoadFavoriteIconAsync(url, img, initial, badge);
            string host = SiteBadges.HostOf(url);
            if (host.Length > 0)
                _favoriteTileSlots[host] = (tile, img, initial, badge);
            return tile;
        }

        private void OpenFavoriteTile(string url, string title)
        {
            if (MainWindowViewModel.BookmarkGestureDisposition(GetCurrentCtrlShiftModifiers()) is { } disposition)
            {
                OpenLink(url, disposition, title);
                return;
            }

            if (ViewModel.ActiveGroup is not { } group)
                return;

            string host = SiteBadges.HostOf(url);
            if (host.Length > 0 && FavoriteTabFor(group.Model, host) is { } existing)
            {
                SwitchToTab(existing);
                RefreshFavoriteTileStates();
                return;
            }

            // A tab already open on the site (from Today or Pinned) is reused
            // rather than duplicated; it stays where it is listed.
            if (host.Length > 0 && group.Model.FlattenedTabs.FirstOrDefault(t =>
                string.Equals(SiteBadges.HostOf(t.Url), host, StringComparison.OrdinalIgnoreCase)) is { } open)
            {
                SwitchToTab(open);
                return;
            }

            BrowserTab? created = ViewModel.CreateNewTab(url, title, activate: true);
            if (created == null)
                return;

            if (host.Length > 0)
            {
                if (!_favoriteTabsByGroup.TryGetValue(group.Model, out Dictionary<string, BrowserTab>? map))
                    _favoriteTabsByGroup[group.Model] = map = new(StringComparer.OrdinalIgnoreCase);
                map[host] = created;
            }
            SyncTabLists();
            RefreshFavoriteTileStates();
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(ViewModel.ActiveTab, created))
                    VerticalTabStrip.SelectedItem = null;
            });
        }

        private void RefreshFavoriteTileStates()
        {
            TabGroup? activeGroup = ViewModel.ActiveGroup?.Model;
            BrowserTab? activeTab = ViewModel.ActiveTab;
            bool light = ActualTheme == ElementTheme.Light;
            Brush? restBg = ThemeBrush("OrionTileFillBrush");
            Brush? restBorder = ThemeBrush("OrionChromeStrokeBrush");
            Brush activeBg = new SolidColorBrush(light
                ? Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            Brush activeBorder = new SolidColorBrush(light
                ? Color.FromArgb(0x28, 0x00, 0x00, 0x00)
                : Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
            Brush openBg = new SolidColorBrush(light
                ? Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Brush openBorder = new SolidColorBrush(light
                ? Color.FromArgb(0x14, 0x00, 0x00, 0x00)
                : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

            foreach ((string host, (Button Tile, Image Img, TextBlock Initial, Border Badge) slot) in _favoriteTileSlots)
            {
                BrowserTab? favTab = activeGroup != null ? FavoriteTabFor(activeGroup, host) : null;
                bool isActive = favTab != null && ReferenceEquals(favTab, activeTab);
                if (isActive)
                {
                    slot.Tile.Background = activeBg;
                    slot.Tile.BorderBrush = activeBorder;
                    slot.Tile.BorderThickness = new Thickness(1);
                }
                else if (favTab != null)
                {
                    slot.Tile.Background = openBg;
                    slot.Tile.BorderBrush = openBorder;
                    slot.Tile.BorderThickness = new Thickness(1);
                }
                else
                {
                    slot.Tile.Background = restBg;
                    slot.Tile.BorderBrush = restBorder;
                    slot.Tile.BorderThickness = new Thickness(1);
                }
            }
        }

        /// <summary>The live tab <paramref name="group"/>'s tile for <paramref name="host"/> opened, if any.</summary>
        private BrowserTab? FavoriteTabFor(TabGroup group, string host) =>
            _favoriteTabsByGroup.TryGetValue(group, out Dictionary<string, BrowserTab>? map)
                && map.TryGetValue(host, out BrowserTab? tab)
                && group.TabExists(tab)
                ? tab
                : null;

        /// <summary>
        /// True when one of this window's favourite tiles owns <paramref name="tab"/>
        /// (it is shown by the tile instead of in the tab list). Placement is per
        /// window: saved spaces share BrowserTab instances across windows.
        /// </summary>
        private bool IsOwnedFavorite(BrowserTab tab) =>
            _favoriteTabsByGroup.Values.Any(map => map.ContainsValue(tab));

        /// <summary>
        /// Forgets favourite tabs that were closed or moved to another space,
        /// and those whose tile no longer exists (bookmark edit, history
        /// cleared, tiles switched off), so the tab shows up in the tab list
        /// again instead of vanishing.
        /// </summary>
        private void PruneFavoriteTabs()
        {
            var live = new HashSet<TabGroup>(ViewModel.TabGroups.Select(g => g.Model));
            foreach (TabGroup gone in _favoriteTabsByGroup.Keys.Where(g => !live.Contains(g)).ToList())
                _ = _favoriteTabsByGroup.Remove(gone);

            foreach ((TabGroup group, Dictionary<string, BrowserTab> map) in _favoriteTabsByGroup)
            {
                foreach (string host in map
                    .Where(kv => !group.TabExists(kv.Value) || !_favoriteTileSlots.ContainsKey(kv.Key))
                    .Select(kv => kv.Key)
                    .ToList())
                {
                    _ = map.Remove(host);
                }
            }
        }

        internal void UpdateFavoriteTileIcon(string pageUrl, ImageSource source)
        {
            string host = SiteBadges.HostOf(pageUrl);
            if (host.Length == 0 || !_favoriteTileSlots.TryGetValue(host, out (Button Tile, Image Img, TextBlock Initial, Border Badge) slot))
                return;
            slot.Img.Source = source;
            slot.Img.Visibility = Visibility.Visible;
            slot.Initial.Visibility = Visibility.Collapsed;
            slot.Badge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        private static async System.Threading.Tasks.Task LoadFavoriteIconAsync(
            string url, Image img, TextBlock initial, Border badge)
        {
            try
            {
                OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
                if (result != null)
                {
                    ImageSource? source = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
                    if (source != null)
                    {
                        img.Source = source;
                        img.Visibility = Visibility.Visible;
                        initial.Visibility = Visibility.Collapsed;
                        badge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    }
                }
            }
            catch
            {
                // Keep the coloured initial badge when no cached favicon is available.
            }
        }
    }
}
