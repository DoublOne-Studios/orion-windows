using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// Main browser UI content. Extracted from MainWindow to enable x:Bind
    /// (UserControl is a FrameworkElement; Window is not).
    /// </summary>
    public sealed partial class MainWindowContent : UserControl
    {
        private readonly ObservableCollection<BookmarkTreeNode> _bookmarkNodes = [];
        private readonly ObservableCollection<ReadingListEntry> _readingList = [];

        /// <summary>
        /// ViewModel for data binding.
        /// </summary>
        public MainWindowViewModel ViewModel { get; }

        /// <summary>
        /// Reference to the parent Window for native interop (e.g., getting HWND).
        /// Also sets the HwndHostPanel's window handle so child HWNDs are parented correctly.
        /// </summary>
        public Window? ParentWindow
        {
            get;
            set
            {
                field = value;
                if (value != null)
                {
                    Win32.HWND hwnd = WinRT.Interop.WindowNative.GetWindowHandle(value);
                    WebViewHost.WindowHandle = hwnd;
                    DevToolsPane.WindowHandle = hwnd;
                }
            }
        }

        /// <summary>
        /// Exposes the TitleBar element for Window.SetTitleBar().
        /// </summary>
        internal UIElement TitleBarElement => AppTitleBar;

        public MainWindowContent()
        {
            // Resolve profile: MainWindow.PendingProfile is set before
            // InitializeComponent; fall back to the profile this process
            // hosts (one profile per process).
            Profile profile = MainWindow.PendingProfile
                ?? OrionBackend.GetProfiles().FirstOrDefault(p => p.Id == OrionBackend.GetCurrentProfileId())
                ?? OrionBackend.GetProfiles().First(p => p.IsDefault);

            // ViewModel must be created before InitializeComponent so x:Bind can resolve
            ViewModel = new MainWindowViewModel(profile, MainWindow.PendingTabGroups, MainWindow.PendingIsPrivate);

            // Load sidebar settings before InitializeComponent so IsPaneOpen binding
            // picks up the correct value immediately (avoids visual flicker)
            long initPid = ViewModel.ActiveProfileId;
            ViewModel.ShowSidebar = OrionBackend.GetBoolSetting(initPid,
                "settings::appearance::show_sidebar", "settings::appearance", "show_sidebar", false);
            ViewModel.SelectedSidebarPage = (SidebarPage)OrionBackend.GetIntSetting(initPid,
                "settings::appearance::sidebar_page", "settings::appearance", "sidebar_page",
                (int)SidebarPage.windows);

            InitializeComponent();
            InitializeTabTracking();
            InitializeTabGroupContextMenus();
            RegisterKeyboardAccelerators();
            PreviewKeyDown += OnTextFieldPreviewKeyDown;
            InitializeFullscreen();
            InitializeTabHoverPreview();
            InitializeHistoryRecording();
            InitializeFindBar();
            InitializeDevToolsPane();
            ThemeService.Register(this);

            // Build the hamburger menu and sidebar mode UI
            BuildMainMenu();
            BuildSidebarPageUI();
            SetSidebarPage(ViewModel.SelectedSidebarPage);

            // Wire up settings page
            SettingsPageContent.MainViewModel = ViewModel;

            // Wire up downloads page
            DownloadsPageContent.ProfileId = ViewModel.ActiveProfileId;

            // Wire up start page
            StartPageContent.IsPrivate = ViewModel.IsPrivate;
            StartPageContent.SearchUrlTemplateProvider = ViewModel.GetSearchUrlTemplate;
            StartPageContent.NavigateRequested += (_, url) => NavigateToUrl(url);
            if (ViewModel.IsPrivate)
            {
                PrivateModeBadge.Visibility = Visibility.Visible;
                TopPrivateBadge.Visibility = Visibility.Visible;
            }

            // Initialize profile-dependent settings
            long pid = ViewModel.ActiveProfileId;
            ViewModel.ShowTopFavorites = OrionBackend.GetBoolSetting(pid,
                "settings::appearance::show_top_tabs_favorites", "settings::appearance", "show_top_tabs_favorites", true);
            ViewModel.ShowBookmarksBar = OrionBackend.GetBoolSetting(pid,
                "settings::appearance::show_top_tabs_bookmarks_bar", "settings::appearance", "show_top_tabs_bookmarks_bar", false);
            ViewModel.TabLayout = MainWindowViewModel.TabLayoutFromSetting(OrionBackend.GetIntSetting(pid,
                "settings::tabs::tab_layout", "settings::tabs", "tab_layout", (int)TabLayout.vertical));
            MigrateToSidebarLayoutOnce(pid);
            ViewModel.ShowNestedVerticalTabs = OrionBackend.GetBoolSetting(pid,
                "settings::tabs::show_nested_vertical_tabs", "settings::tabs", "show_nested_vertical_tabs", true);
            ViewModel.ShowFaviconsInTabs = OrionBackend.GetBoolSetting(pid,
                "settings::tabs::show_favicons_inside_tabs", "settings::tabs", "show_favicons_inside_tabs", true);
            ViewModel.ShowWebsiteTitlesInTabs = OrionBackend.GetBoolSetting(pid,
                "settings::tabs::always_show_website_titles_in_tabs", "settings::tabs", "always_show_website_titles_in_tabs", true);

            InitializeSidebarLayout();

            // Set up scroll viewer height constraint
            SidebarSplitView.SizeChanged += SplitView_SizeChanged;
            SidebarSplitView.Loaded += (s, e) => UpdateVerticalTabScrollViewerHeight();

            // Initialize WebKit view when content is loaded
            WebViewHost.Loaded += OnWebViewHostLoaded;

            // Reading list (loaded lazily)
            ReadingListView.ItemsSource = _readingList;
            ReadingListChanged.Changed += InitializeReadingList;
            BookmarksChanged.Changed += OnBookmarksChanged;
            HistoryChanged.Changed += OnHistoryChanged;

            RefreshExtensionToolbarItems();
            ExtensionsChanged.Changed += RefreshExtensionToolbarItems;

            InitializeDownloadTracking();
        }

        /// <summary>
        /// 0.6.0 moves every profile to the sidebar layout once, with the
        /// sidebar shown: older builds persisted the classic layout and a
        /// hidden sidebar, which would otherwise hide the redesign. The user's
        /// later choices stick; the flag keeps this from running again.
        /// </summary>
        private void MigrateToSidebarLayoutOnce(long pid)
        {
            const string key = "settings::appearance::sidebar_layout_migrated";
            if (OrionBackend.GetBoolSettingOrNull(pid, key, "settings::appearance", "sidebar_layout_migrated") == true)
                return;

            ViewModel.TabLayout = TabLayout.vertical;
            ViewModel.ShowSidebar = true;
            OrionBackend.SetBoolSetting(pid, key, "settings::appearance", "sidebar_layout_migrated", true, false);
        }

        /// <summary>
        /// History was cleared or entries were deleted: drop or rebuild every
        /// view derived from it (command bar cache, history-based favourite
        /// tiles, the start page) so deleted pages don't linger.
        /// </summary>
        private void OnHistoryChanged()
        {
            InvalidateCommandPaletteLibrary();
            RefreshFavorites();
            StartPageContent.RefreshIfVisible();
        }

        private void OnBookmarksChanged()
        {
            InvalidateCommandPaletteLibrary();
            RefreshFavorites();
            RefreshBookmarksBar();
            if (ViewModel.SelectedSidebarPage == SidebarPage.bookmarks)
                InitializeBookmarks();
        }

        private void InitializeReadingList()
        {
            _readingList.Clear();
            foreach (ReadingListEntry entry in OrionBackend.GetReadingList(ViewModel.ActiveProfileId))
            {
                _readingList.Add(entry);
                _ = entry.LoadFaviconAsync();
            }
        }

        private void InitializeBookmarks()
        {
            _bookmarkNodes.Clear();
            try
            {
                var allEntries = new List<BookmarkEntry>(OrionBackend.GetBookmarkFolders(ViewModel.ActiveProfileId));
                allEntries.AddRange(OrionBackend.GetBookmarks(ViewModel.ActiveProfileId));
                BookmarkTreeNode.BuildTree(_bookmarkNodes, allEntries);
                LoadBookmarkFavicons(_bookmarkNodes);
            }
            catch
            {
                // Fall back to empty tree if core module not available
            }
        }

        private static void LoadBookmarkFavicons(IEnumerable<BookmarkTreeNode> nodes)
        {
            foreach (BookmarkTreeNode node in nodes)
            {
                _ = node.LoadFaviconAsync();
                if (node.IsFolder)
                    LoadBookmarkFavicons(node.Children);
            }
        }

        /// <summary>Bookmarks Bar folder contents in display order (favourites, bookmarks bar, Ctrl+1..9).</summary>
        private List<BookmarkTreeNode> GetBookmarkBarNodes()
        {
            var allEntries = new List<BookmarkEntry>(OrionBackend.GetBookmarkFolders(ViewModel.ActiveProfileId));
            allEntries.AddRange(OrionBackend.GetBookmarks(ViewModel.ActiveProfileId));
            var barNodes = new List<BookmarkTreeNode>();
            BookmarkTreeNode.BuildTree(barNodes, allEntries);

            // Find the Bookmarks Bar folder (FolderType == 1) and use its children
            BookmarkTreeNode? barFolder = barNodes.FirstOrDefault(n => n.IsFolder && n.Entry.FolderType == 1);
            IEnumerable<BookmarkTreeNode> items = barFolder != null
                ? barFolder.Children
                : barNodes.Where(n => !n.IsFolder);
            return [.. items];
        }

        private static async System.Threading.Tasks.Task LoadMenuFlyoutFaviconAsync(BookmarkTreeNode node, MenuFlyoutItem item)
        {
            await node.LoadFaviconAsync();
            if (node.FaviconImage != null)
                item.Icon = new ImageIcon { Source = node.FaviconImage };
        }

        private static async System.Threading.Tasks.Task LoadMenuFlyoutFaviconAsync(string url, MenuFlyoutItem item)
        {
            OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
            if (result != null)
            {
                Microsoft.UI.Xaml.Media.ImageSource? src = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
                if (src != null)
                    item.Icon = new ImageIcon { Source = src };
            }
        }

        /// <summary>
        /// Clean up native resources.
        /// </summary>
        public void Cleanup()
        {
            CloseWebContextMenu();
            StopHoverTimer();
            HideFullscreenToast();
            UnblockDisplaySleep();
            UnregisterFullscreenSettingObservers();
            UnregisterTabHoverPreview();
            UnregisterHistoryRecording();
            CleanupSidebarLayout();
            ReadingListChanged.Changed -= InitializeReadingList;
            BookmarksChanged.Changed -= OnBookmarksChanged;
            HistoryChanged.Changed -= OnHistoryChanged;
            ExtensionsChanged.Changed -= RefreshExtensionToolbarItems;
            EntityShortcuts.Changed -= RebuildEntityAccelerators;
            ViewModel.TabGroups.CollectionChanged -= OnTabGroupsChangedForShortcuts;
            ShortcutOverrides.Changed -= ApplyShortcutOverrides;
            CleanupDownloadTracking();

            WebViewHost.HideAll();
            DevToolsPane.Hide();
            ViewModel.DestroyAllWebViews();
        }

    }
}
