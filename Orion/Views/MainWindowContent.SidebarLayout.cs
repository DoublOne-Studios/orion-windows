using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.ComponentModel;
using System.Linq;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// The sidebar layout (TabLayout.vertical): the address bar, favourites and
    /// tabs live in a sidebar on the window's Mica, the top strip shrinks to
    /// navigation buttons plus the page title, and the page sits in a rounded
    /// frame inset from the window edges. Other layouts keep the classic chrome;
    /// this file switches between the two by moving and restyling elements.
    /// </summary>
    public sealed partial class MainWindowContent
    {
        private const double PageFrameInset = 8;
        private const double PageFrameRadius = 10;

        private Brush? _classicPaneBackground;
        private Brush? _classicSplitPaneBackground;
        private bool _wasSidebarLayout;

        private bool IsSidebarLayout => ViewModel.TabLayout == TabLayout.vertical;

        private void InitializeSidebarLayout()
        {
            _classicPaneBackground = SidebarPaneRoot.Background;
            _classicSplitPaneBackground = SidebarSplitView.PaneBackground;
            ViewModel.PropertyChanged += OnSidebarLayoutViewModelChanged;
            ViewModel.TabGroups.CollectionChanged += (_, _) => RefreshSpaceDots();
            ActualThemeChanged += (_, _) =>
            {
                UpdateSpaceTint();
                UpdatePageFrame();
            };
            SidebarPaneHeader.SizeChanged += (_, _) => UpdateVerticalTabScrollViewerHeight();
            ApplySidebarLayout();
        }

        private void OnSidebarLayoutViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainWindowViewModel.TabLayout):
                    ApplySidebarLayout();
                    break;
                case nameof(MainWindowViewModel.ActiveGroup):
                    UpdateSpaceTint();
                    RefreshSpaceDots();
                    break;
                case nameof(MainWindowViewModel.ShowSidebar):
                case nameof(MainWindowViewModel.IsChromeHiddenForFullscreen):
                    UpdatePageFrame();
                    break;
            }
        }

        private void ApplySidebarLayout()
        {
            bool sidebar = IsSidebarLayout;

            // The address cluster lives in exactly one host.
            Border target = sidebar ? SidebarAddressHost : TitleAddressHost;
            if (!ReferenceEquals(target.Child, AddressCluster))
            {
                // Detach from whichever host holds it (Parent isn't reliable
                // before the TitleBar template is applied).
                TitleAddressHost.Child = null;
                SidebarAddressHost.Child = null;
                target.Child = AddressCluster;
            }

            Visibility inSidebar = sidebar ? Visibility.Visible : Visibility.Collapsed;
            Visibility classic = sidebar ? Visibility.Collapsed : Visibility.Visible;
            SidebarAddressHost.Visibility = inSidebar;
            PageTitleText.Visibility = inSidebar;
            TabGroupSwitcherButton.Visibility = classic;
            TitleNewTabButton.Visibility = classic;
            TitleHistoryButton.Visibility = classic;
            PaneToggleButton.Visibility = classic;
            FlatSidebarToggleButton.Visibility = inSidebar;
            SidebarTitleRow.Visibility = classic;
            SidebarGroupsRow.Visibility = classic;
            SpaceDotsPanel.Visibility = inSidebar;
            TodayDivider.Visibility = inSidebar;

            // Flat, borderless chrome buttons on the window background.
            Style? flat = sidebar ? ChromeIconButtonStyle : null;
            BackButton.Style = flat;
            ForwardButton.Style = flat;
            ProfileButton.Style = flat;
            foreach (Button button in new[] { DownloadsButton, ExtensionsButton, TabOverviewButton, MenuButton, TitleBookmarkButton })
                button.Style = flat;
            if (sidebar)
                ProfileButton.Width = double.NaN;

            AddressPill.Height = sidebar ? 40 : 32;
            AddressPill.CornerRadius = new CornerRadius(sidebar ? 10 : 4);
            AddressPill.BorderThickness = new Thickness(1);

            // Let the Mica (and the space tint) show through the sidebar.
            SidebarPaneRoot.Background = sidebar ? null : _classicPaneBackground;
            SidebarSplitView.PaneBackground = sidebar
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : _classicSplitPaneBackground;

            // The navigation buttons sit above the sidebar, so the page title
            // starts where the page does.
            TitleLeftHeader.MinWidth = sidebar ? SidebarSplitView.OpenPaneLength - 8 : 0;

            // Entering the sidebar layout always shows the sidebar.
            if (sidebar && !_wasSidebarLayout)
            {
                ViewModel.ShowSidebar = true;
                if (ViewModel.SelectedSidebarPage == SidebarPage.windows)
                    SetSidebarPage(SidebarPage.tabs);
            }
            _wasSidebarLayout = sidebar;

            RefreshFavorites();
            RefreshSpaceDots();
            UpdatePageFrame();
            UpdateSpaceTint();
        }

        /// <summary>
        /// The rounded, inset page frame. The web page is a native window, so
        /// HwndHostPanel clips it to the same radius with a window region.
        /// </summary>
        private void UpdatePageFrame()
        {
            bool framed = IsSidebarLayout && !ViewModel.IsChromeHiddenForFullscreen;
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

        /// <summary>Washes the window in the active space's colour.</summary>
        private void UpdateSpaceTint()
        {
            if (!IsSidebarLayout || ViewModel.ActiveGroup is not { } group)
            {
                SpaceTintLayer.Background = null;
                return;
            }

            // The boards' window colour: the space colour mixed into a near-black
            // (dark) or near-white (light) base, opaque, like color-mix(14%).
            bool light = ActualTheme == ElementTheme.Light;
            Color baseColor = light ? Color.FromArgb(255, 0xF1, 0xF1, 0xF4) : Color.FromArgb(255, 0x10, 0x11, 0x15);
            Color color = SpaceColors.For(group.Model.Id);
            SpaceTintLayer.Background = new SolidColorBrush(SpaceColors.Mix(baseColor, color, light ? 0.10 : 0.14));
        }

        /// <summary>
        /// Favourites: the first sites of the bookmarks bar as icon tiles at the
        /// top of the sidebar (the bookmarks bar itself is hidden in this layout).
        /// </summary>
        private void RefreshFavorites()
        {
            FavoritesPanel.Children.Clear();
            if (IsSidebarLayout)
            {
                try
                {
                    var sites = GetBookmarkBarNodes()
                        .Where(n => !n.IsFolder && !string.IsNullOrEmpty(n.Url))
                        .Select(n => (n.Url, n.Title))
                        .Take(8)
                        .ToList();

                    // No bookmarks-bar sites: fall back to the most visited sites
                    // of the last two weeks, one per host.
                    if (sites.Count < 4)
                    {
                        foreach (var top in OrionBackend.GetHistoryForMenu(ViewModel.ActiveProfileId, 14)
                            .Where(h => Uri.TryCreate(h.Address, UriKind.Absolute, out Uri? u) && u.Scheme.StartsWith("http", StringComparison.Ordinal))
                            .GroupBy(h => new Uri(h.Address).Host)
                            .OrderByDescending(g => g.Count())
                            .Take(8 - sites.Count))
                        {
                            HistoryEntry entry = top.First();
                            string root = new Uri(entry.Address).GetLeftPart(UriPartial.Authority) + "/";
                            if (!sites.Any(s => s.Url.Contains(top.Key, StringComparison.OrdinalIgnoreCase)))
                                sites.Add((root, string.IsNullOrEmpty(entry.Website) ? top.Key : entry.Website));
                        }
                    }

                    foreach ((string url, string title) in sites)
                        FavoritesPanel.Children.Add(CreateFavoriteTile(url, title));
                }
                catch
                {
                    // No favourites when the core module is unavailable.
                }
            }
            FavoritesPanel.Visibility = FavoritesPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FlatSidebarToggle_Click(object sender, RoutedEventArgs e) =>
            ViewModel.ShowSidebar = !ViewModel.ShowSidebar;

        /// <summary>
        /// Space switcher: a dot per tab group in the sidebar footer, coloured
        /// with the space's colour; the active space is a wider pill.
        /// </summary>
        private void RefreshSpaceDots()
        {
            SpaceDotsPanel.Children.Clear();
            if (!IsSidebarLayout)
                return;

            foreach (TabGroupViewModel group in ViewModel.TabGroups)
            {
                bool active = ReferenceEquals(group, ViewModel.ActiveGroup);
                Color color = SpaceColors.For(group.Model.Id);
                var dot = new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Width = active ? 18 : 8,
                    Height = 8,
                    RadiusX = 4,
                    RadiusY = 4,
                    Fill = new SolidColorBrush(active ? color : SpaceColors.WithAlpha(color, 0x90)),
                };
                var button = new Button
                {
                    Style = ChromeIconButtonStyle,
                    Width = active ? 30 : 22,
                    Height = 28,
                    Padding = new Thickness(0),
                    Content = dot,
                    Tag = group,
                };
                ToolTipService.SetToolTip(button, group.DisplayName);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Space " + group.DisplayName);
                button.Click += (_, _) => ViewModel.SelectTabGroup(group.Model);
                button.ContextFlyout = CreateTabGroupContextMenu(group.Model, g => _ = ShowEditGroupDialog(g));
                SpaceDotsPanel.Children.Add(button);
            }

            var add = new Button
            {
                Style = ChromeIconButtonStyle,
                Width = 26,
                Height = 28,
                Padding = new Thickness(0),
                Content = new FontIcon { FontSize = 10, Glyph = "\uE710" },
            };
            ToolTipService.SetToolTip(add, "New space");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "New space");
            add.Click += (_, _) => _ = ViewModel.CreateTabGroup();
            SpaceDotsPanel.Children.Add(add);
        }

        private Style? ChromeIconButtonStyle => Application.Current.Resources["OrionChromeIconButtonStyle"] as Style;

        /// <summary>A brush from Theme.xaml for this control's current theme.</summary>
        private Brush? ThemeBrush(string key)
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries
                .Select(d => d.ThemeDictionaries)
                .FirstOrDefault(t => t.ContainsKey("Default") && ((ResourceDictionary)t["Default"]).ContainsKey(key));
            if (dictionaries == null)
                return null;
            string theme = ActualTheme == ElementTheme.Light ? "Light" : "Default";
            return ((ResourceDictionary)dictionaries[theme])[key] as Brush;
        }

        private Button CreateFavoriteTile(string url, string title)
        {
            var img = new Image { Width = 20, Height = 20, Stretch = Stretch.UniformToFill };
            var tile = new Button
            {
                Style = Application.Current.Resources["OrionFavoriteTileStyle"] as Style,
                Width = 59,
                Content = img,
            };
            ToolTipService.SetToolTip(tile, title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, title);
            tile.Click += (_, _) => OpenBookmark(url, title);
            tile.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
                {
                    OpenLink(url, OrionBackend.OpenDisposition.NewBackgroundTab, title);
                    e.Handled = true;
                }
            };
            _ = LoadFavoriteIconAsync(url, img);
            return tile;
        }

        private static async System.Threading.Tasks.Task LoadFavoriteIconAsync(string url, Image img)
        {
            OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
            if (result != null)
                img.Source = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
        }
    }
}
