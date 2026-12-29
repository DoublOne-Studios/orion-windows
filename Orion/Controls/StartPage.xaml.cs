using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// The new tab / home page (orion://newtab): a greeting, a large search
    /// field, favourite sites, and two lists — recent pages to pick up again and
    /// the reading list. Everything is read fresh from the profile each time the
    /// page is shown.
    ///
    /// The core's profile APIs are UI-thread only, so the reads can't move to
    /// a worker. Instead a refresh is deferred to a low-priority dispatcher
    /// item (the tab switch paints first), the several triggers that fire on
    /// one show (Loaded, Visibility, theme) collapse into one refresh, and
    /// favicons load one per dispatcher turn after the tiles are on screen.
    /// </summary>
    public sealed partial class StartPage : UserControl
    {
        private const int MaxFavorites = 8;
        private const int MaxRecent = 4;
        private const int MaxReading = 3;

        /// <summary>Badge colours for sites without a favicon, picked by host.</summary>
        private static readonly Color[] BadgeColors =
        [
            Color.FromArgb(255, 0x4F, 0x7C, 0xF0),
            Color.FromArgb(255, 0xE0, 0x89, 0x4B),
            Color.FromArgb(255, 0x2F, 0xB5, 0x8C),
            Color.FromArgb(255, 0x5A, 0xA7, 0xFF),
            Color.FromArgb(255, 0xE3, 0x5D, 0x7A),
            Color.FromArgb(255, 0x6B, 0x7B, 0xD6),
            Color.FromArgb(255, 0xC9, 0xA2, 0x27),
            Color.FromArgb(255, 0x8B, 0x7C, 0xFF),
        ];

        private sealed record SiteItem(string Title, string Url);

        public StartPage()
        {
            InitializeComponent();
            Loaded += (_, _) => RequestRefresh();
            FavoritesGrid.SizeChanged += (_, _) => LayoutFavorites(force: false);
            // Rows and tiles are built in code with theme brushes: rebuild on theme change.
            ActualThemeChanged += (_, _) =>
            {
                // Focus handlers replace the search stroke's {ThemeResource}
                // with a fixed brush; re-pick it for the new theme.
                if (SearchTextBox.FocusState == FocusState.Unfocused)
                    SearchBox.BorderBrush = ThemeBrush("StartPageSearchStrokeBrush");
                if (IsLoaded)
                    RequestRefresh();
            };
            _ = RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
            {
                if (Visibility == Visibility.Visible && IsLoaded)
                    RequestRefresh();
            });
        }

        private bool _refreshQueued;

        /// <summary>Incremented per refresh; favicon loads from an older refresh stop.</summary>
        private int _refreshGeneration;

        /// <summary>Queues one refresh after pending input and layout; repeated requests coalesce.</summary>
        private void RequestRefresh()
        {
            if (_refreshQueued)
                return;
            _refreshQueued = true;
            bool queued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _refreshQueued = false;
                if (IsLoaded && Visibility == Visibility.Visible)
                    Refresh();
            });
            if (!queued)
                _refreshQueued = false;
        }

        public event EventHandler<string>? NavigateRequested;

        public bool IsPrivate { get; set; }

        /// <summary>
        /// The search URL template for the hosting window (its view model
        /// resolves the private-window engine override). Null falls back to the
        /// profile's default engine.
        /// </summary>
        public Func<string>? SearchUrlTemplateProvider { get; set; }

        /// <summary>
        /// Re-reads favourites, recent pages and the reading list if the page is
        /// on screen (e.g. after history was cleared); a no-op otherwise, since
        /// the page refreshes itself whenever it is shown.
        /// </summary>
        internal void RefreshIfVisible()
        {
            if (IsLoaded && Visibility == Visibility.Visible)
                RequestRefresh();
        }

        /// <summary>
        /// The key chord shown in the search field (the command bar's, e.g.
        /// "Ctrl+K"). Empty hides the hint, for when the shortcut is unbound.
        /// </summary>
        public string SearchShortcutHint
        {
            get => SearchShortcutHintText.Text;
            set
            {
                SearchShortcutHintText.Text = value ?? "";
                SearchShortcutHintBorder.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // ------------------------------------------------------------------
        // Refresh
        // ------------------------------------------------------------------

        private void Refresh()
        {
            _refreshGeneration++;

            if (IsPrivate)
            {
                if (AccessibilityInfo.HighContrast)
                {
                    StartPageRoot.Background = ThemeBrush("StartPageSurfaceBrush");
                }
                else
                {
                    bool light = ActualTheme == ElementTheme.Light;
                    StartPageRoot.Background = new SolidColorBrush(
                        light ? Color.FromArgb(255, 0xF3, 0xF0, 0xFA)
                              : Color.FromArgb(255, 0x16, 0x12, 0x22));
                }
                PrivateHeader.Visibility = Visibility.Visible;
                FavoritesGrid.Visibility = Visibility.Collapsed;
                ListsGrid.Visibility = Visibility.Collapsed;
                PlayEntrance();
                return;
            }

            StartPageRoot.Background = ThemeBrush("StartPageSurfaceBrush");
            PrivateHeader.Visibility = Visibility.Collapsed;
            FavoritesGrid.Visibility = Visibility.Visible;
            ListsGrid.Visibility = Visibility.Visible;

            long profileId = OrionBackend.GetCurrentProfileId();

            List<HistoryEntry> history = [];
            try
            {
                history = OrionBackend.GetHistoryForMenu(profileId, 30)
                    .Where(h => IsWebUrl(h.Address))
                    .OrderByDescending(h => h.VisitedAt)
                    .ToList();
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"StartPage: history unavailable: {ex.Message}");
            }

            BuildFavorites(LoadFavorites(profileId, history));
            BuildRecent(history);
            BuildReadingList(profileId);
            PlayEntrance();
        }

        internal static string GreetingFor(DateTime now) => now.Hour switch
        {
            >= 5 and < 12 => "Good morning",
            >= 12 and < 18 => "Good afternoon",
            >= 18 and < 23 => "Good evening",
            _ => "Hello, night owl",
        };

        /// <summary>Bookmarks-bar sites first, then the most visited hosts.</summary>
        private static List<SiteItem> LoadFavorites(long profileId, List<HistoryEntry> history)
        {
            var sites = new List<SiteItem>();
            try
            {
                var entries = new List<BookmarkEntry>(OrionBackend.GetBookmarkFolders(profileId));
                entries.AddRange(OrionBackend.GetBookmarks(profileId));
                var roots = new List<BookmarkTreeNode>();
                BookmarkTreeNode.BuildTree(roots, entries);
                BookmarkTreeNode? bar = roots.FirstOrDefault(n => n.IsFolder && n.Entry.FolderType == 1);
                IEnumerable<BookmarkTreeNode> barItems = bar?.Children ?? (IEnumerable<BookmarkTreeNode>)roots;
                sites.AddRange(barItems
                    .Where(n => !n.IsFolder && IsWebUrl(n.Url))
                    .Select(n => new SiteItem(n.Title, n.Url)));
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"StartPage: bookmarks unavailable: {ex.Message}");
            }

            // Sites are keyed by host and non-default port: localhost:3000 and
            // localhost:8080 are different services.
            var hosts = new HashSet<string>(sites.Select(s => SiteKeyOf(s.Url)), StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, HistoryEntry> group in history
                .GroupBy(h => SiteKeyOf(h.Address), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key.Length > 0)
                .OrderByDescending(g => g.Count()))
            {
                if (sites.Count >= MaxFavorites)
                    break;
                if (!hosts.Add(group.Key))
                    continue;
                HistoryEntry latest = group.First();
                if (!Uri.TryCreate(latest.Address, UriKind.Absolute, out Uri? uri))
                    continue;
                string name = ShortSiteName(HostOf(latest.Address));
                if (!uri.IsDefaultPort)
                    name += ":" + uri.Port;
                sites.Add(new SiteItem(name, $"{uri.Scheme}://{uri.Authority}/"));
            }

            if (sites.Count == 0)
            {
                foreach ((string title, string url) in StarterSites.All)
                    sites.Add(new SiteItem(title, url));
            }

            return sites.Take(MaxFavorites).ToList();
        }

        // ------------------------------------------------------------------
        // Favourites
        // ------------------------------------------------------------------

        /// <summary>Narrowest slot a tile fits in: the 72 DIP well plus its 84 DIP label's margin.</summary>
        private const double FavoriteSlotWidth = 88;

        private int _favoriteColumns;

        private void BuildFavorites(List<SiteItem> sites)
        {
            FavoritesGrid.Children.Clear();
            FavoritesGrid.Visibility = sites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (sites.Count == 0)
                return;

            // Evenly spread across the column like the board, but never wider
            // than ~96 px per tile, so 3 favourites don't drift to the edges.
            FavoritesGrid.MaxWidth = sites.Count * 96;
            foreach (SiteItem site in sites)
                FavoritesGrid.Children.Add(CreateFavoriteTile(site));
            LayoutFavorites(force: true);
        }

        /// <summary>
        /// Places the tiles in as many columns as fit the grid's width, wrapping
        /// into more rows when the window is narrow so tiles never overlap.
        /// </summary>
        private void LayoutFavorites(bool force)
        {
            int count = FavoritesGrid.Children.Count;
            if (count == 0)
                return;
            double width = FavoritesGrid.ActualWidth > 0 ? FavoritesGrid.ActualWidth : FavoritesGrid.MaxWidth;
            int columns = Math.Clamp((int)(width / FavoriteSlotWidth), 1, count);
            if (!force && columns == _favoriteColumns)
                return;
            _favoriteColumns = columns;

            FavoritesGrid.ColumnDefinitions.Clear();
            FavoritesGrid.RowDefinitions.Clear();
            FavoritesGrid.RowSpacing = 16;
            for (int c = 0; c < columns; c++)
                FavoritesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = (count + columns - 1) / columns;
            for (int r = 0; r < rows; r++)
                FavoritesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < count; i++)
            {
                var tile = (FrameworkElement)FavoritesGrid.Children[i];
                Grid.SetRow(tile, i / columns);
                Grid.SetColumn(tile, i % columns);
            }
        }

        private Button CreateFavoriteTile(SiteItem site)
        {
            var well = new Border
            {
                Width = 72,
                Height = 72,
                CornerRadius = new CornerRadius(14),
                Background = ThemeBrush("StartPageTileBrush"),
                BorderBrush = ThemeBrush("StartPageTileStrokeBrush"),
                BorderThickness = new Thickness(1),
                Child = CreateSiteIcon(site.Title, site.Url, 28, 8, 13),
            };
            var label = new TextBlock
            {
                Text = site.Title,
                FontSize = 12,
                MaxWidth = 84,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrush("StartPageLabelBrush"),
            };
            var tile = new Button
            {
                Style = (Style)Resources["StartPagePlainButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Center,
                Content = new StackPanel { Spacing = 8, Children = { well, label } },
            };
            ToolTipService.SetToolTip(tile, site.Url);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, site.Title);
            tile.Click += (_, _) => NavigateRequested?.Invoke(this, site.Url);
            AttachHoverLift(tile, well, "StartPageTileBrush", "StartPageTileHoverBrush");
            return tile;
        }

        // ------------------------------------------------------------------
        // Recent pages and reading list
        // ------------------------------------------------------------------

        private void BuildRecent(List<HistoryEntry> history)
        {
            RecentList.Children.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HistoryEntry entry in history)
            {
                if (RecentList.Children.Count >= MaxRecent)
                    break;
                if (!seen.Add(entry.Address))
                    continue;
                string title = string.IsNullOrWhiteSpace(entry.Website) ? HostOf(entry.Address) : entry.Website;
                string meta = $"{HostOf(entry.Address)} · {RelativeTime(entry.VisitedAt, DateTime.Now)}";
                RecentList.Children.Add(CreateListRow(title, meta, entry.Address, thumbnail: false));
            }
            RecentEmptyText.Visibility = RecentList.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildReadingList(long profileId)
        {
            ReadingList.Children.Clear();
            try
            {
                foreach (ReadingListEntry entry in OrionBackend.GetReadingList(profileId)
                    .Where(e => IsWebUrl(e.Address))
                    .OrderByDescending(e => e.IsUnread)
                    .ThenByDescending(e => e.AddedOn)
                    .Take(MaxReading))
                {
                    string title = string.IsNullOrWhiteSpace(entry.Title) ? HostOf(entry.Address) : entry.Title;
                    string meta = $"{HostOf(entry.Address)} · {(entry.IsUnread ? "unread" : "read")}";
                    ReadingList.Children.Add(CreateListRow(title, meta, entry.Address, thumbnail: true));
                }
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"StartPage: reading list unavailable: {ex.Message}");
            }
            ReadingEmptyText.Visibility = ReadingList.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private Button CreateListRow(string title, string meta, string url, bool thumbnail)
        {
            FrameworkElement icon = CreateSiteIcon(title, url, 20, 5, 10.5);
            FrameworkElement leading = thumbnail
                ? new Border
                {
                    Width = 52,
                    Height = 38,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Thumb(HostOf(url))),
                    BorderBrush = ThemeBrush("StartPageTileStrokeBrush"),
                    BorderThickness = new Thickness(1),
                }
                : icon;

            var text = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 14,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemeBrush("StartPageTitleTextBrush"),
                    },
                    new TextBlock
                    {
                        Text = meta,
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemeBrush("StartPageFaintBrush"),
                    },
                },
            };
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leading.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(leading);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var surface = new Border
            {
                Height = thumbnail ? 64 : 52,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = grid,
            };
            var row = new Button
            {
                Style = (Style)Resources["StartPagePlainButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = surface,
            };
            ToolTipService.SetToolTip(row, url);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
            row.Click += (_, _) => NavigateRequested?.Invoke(this, url);
            AttachHoverHighlight(row, surface);
            return row;
        }

        /// <summary>
        /// A site's favicon, or a rounded letter badge in a colour picked by
        /// host when there is none (the board's look for unknown sites).
        /// </summary>
        private FrameworkElement CreateSiteIcon(string title, string url, double size, double radius, double fontSize)
        {
            var badge = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(radius),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = SiteBadges.BrushFor(url, title),
                Child = new TextBlock
                {
                    Text = SiteBadges.InitialFor(title, url),
                    FontSize = fontSize,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var image = new Image
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var stack = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(badge);
            stack.Children.Add(image);
            _ = LoadFaviconAsync(url, image, badge, _refreshGeneration);
            return stack;
        }

        private async Task LoadFaviconAsync(string url, Image image, Border badge, int generation)
        {
            try
            {
                // Let the tiles paint (and earlier favicons land) before the
                // synchronous database read for this one.
                if (!await YieldLowPriorityAsync() || generation != _refreshGeneration)
                    return;
                OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
                if (result == null)
                    return;
                ImageSource? source = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
                if (source == null || generation != _refreshGeneration)
                    return;
                image.Source = source;
                if (badge.Child is UIElement letter)
                    letter.Visibility = Visibility.Collapsed;
                badge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            catch (Exception ex)
            {
                OrionBackend.LogDebug($"StartPage: favicon for {url} failed: {ex.Message}");
            }
        }

        /// <summary>Resumes on this page's UI thread after pending normal-priority work; false if it can't.</summary>
        private Task<bool> YieldLowPriorityAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => tcs.SetResult(true)))
                tcs.SetResult(false);
            return tcs.Task;
        }

        // ------------------------------------------------------------------
        // Search
        // ------------------------------------------------------------------

        private void SearchTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter || string.IsNullOrWhiteSpace(SearchTextBox.Text))
                return;
            e.Handled = true;

            string template;
            if (SearchUrlTemplateProvider != null)
            {
                template = SearchUrlTemplateProvider();
            }
            else
            {
                long profileId = OrionBackend.GetCurrentProfileId();
                var engine = (SearchEngine)OrionBackend.GetIntSetting(profileId,
                    "settings::search::search_engine", "settings::search", "search_engine", (int)SearchEngine.kagi);
                template = SearchEngines.Get(engine).UrlTemplate;
            }
            string url = MainWindowViewModel.NormalizeUrl(SearchTextBox.Text.Trim(), template);
            SearchTextBox.Text = "";
            NavigateRequested?.Invoke(this, url);
        }

        private void SearchTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            SearchBox.BorderBrush = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush;
            SearchBox.BorderThickness = new Thickness(1.5);
        }

        private void SearchTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            SearchBox.BorderBrush = ThemeBrush("StartPageSearchStrokeBrush");
            SearchBox.BorderThickness = new Thickness(1);
        }

        private void SearchBox_Tapped(object sender, TappedRoutedEventArgs e) =>
            _ = SearchTextBox.Focus(FocusState.Pointer);

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static readonly Windows.UI.ViewManagement.AccessibilitySettings AccessibilityInfo = new();

        /// <summary>A brush from this page's theme dictionaries, for the current theme (High Contrast first).</summary>
        private Brush ThemeBrush(string key)
        {
            string theme = AccessibilityInfo.HighContrast ? "HighContrast"
                : ActualTheme == ElementTheme.Light ? "Light" : "Default";
            if (Resources.ThemeDictionaries.TryGetValue(theme, out object? dict)
                && dict is ResourceDictionary rd
                && rd.TryGetValue(key, out object? value)
                && value is Brush brush)
            {
                return brush;
            }
            return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        internal static bool IsWebUrl(string? url) =>
            !string.IsNullOrEmpty(url)
            && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        internal static string HostOf(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.Host))
                return "";
            string host = uri.Host.ToLowerInvariant();
            return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        }

        /// <summary>HostOf plus a non-default port ("localhost:3000"); "" for non-URLs.</summary>
        internal static string SiteKeyOf(string url)
        {
            string host = HostOf(url);
            return host.Length > 0 && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !uri.IsDefaultPort
                ? $"{host}:{uri.Port}"
                : host;
        }

        /// <summary>"news.ycombinator.com" → "Ycombinator", "github.com" → "Github".</summary>
        internal static string ShortSiteName(string host)
        {
            string[] parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
            string label = parts.Length >= 2 ? parts[^2] : host;
            return label.Length == 0 ? host : char.ToUpperInvariant(label[0]) + label[1..];
        }

        internal static string RelativeTime(DateTime then, DateTime now)
        {
            TimeSpan ago = now - then;
            if (ago.TotalMinutes < 1)
                return "just now";
            if (ago.TotalMinutes < 60)
                return $"{(int)ago.TotalMinutes} min ago";
            if (ago.TotalHours < 24 && then.Date == now.Date)
                return $"{(int)ago.TotalHours} h ago";
            if (then.Date == now.Date.AddDays(-1))
                return "yesterday";
            return ago.TotalDays < 7 ? then.ToString("dddd") : then.ToString("d MMM");
        }

        private static int StableHash(string s)
        {
            unchecked
            {
                int h = 17;
                foreach (char c in s)
                    h = (h * 31) + c;
                return h & 0x7FFFFFFF;
            }
        }

        /// <summary>A dark, low-chroma tone per host for reading-list thumbnails.</summary>
        private static Color Thumb(string host)
        {
            Color c = BadgeColors[StableHash(host) % BadgeColors.Length];
            return Color.FromArgb(0x38, c.R, c.G, c.B);
        }
    }
}
