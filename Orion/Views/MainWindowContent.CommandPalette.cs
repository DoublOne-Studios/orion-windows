using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Orion
{
    public sealed partial class MainWindowContent
    {
        private const int CommandPaletteHistoryLimit = 2000;

        private CommandPalette? _commandPalette;
        private readonly CommandPaletteViewModel _commandPaletteViewModel = new();
        private readonly Dictionary<string, ImageSource?> _commandPaletteFavicons = [];
        private Control? _commandPaletteRestoreControl;
        private bool _commandPaletteRestorePage;

        internal bool IsCommandPaletteOpen => _commandPalette?.IsOpen == true;

        /// <summary>
        /// Opens the command bar. Ctrl+T opens it with Enter opening pages in a
        /// new tab; Ctrl+K (replaceCurrentTab) with Enter replacing the current
        /// page. Calling it while open switches the mode and refocuses the input.
        /// </summary>
        internal void ShowCommandPalette(string? initialText = null, bool replaceCurrentTab = false)
        {
            if (XamlRoot == null)
                return;

            if (_commandPalette == null)
            {
                _commandPalette = new CommandPalette(_commandPaletteViewModel);
                _commandPalette.ItemInvoked += OnCommandPaletteItemInvoked;
                _commandPalette.Dismissed += RestoreFocusAfterCommandPalette;
                _commandPaletteViewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CommandPaletteViewModel.Groups))
                        LoadCommandPaletteFavicons();
                };
            }

            _commandPaletteViewModel.OpensInNewTab = !replaceCurrentTab;
            if (_commandPalette.IsOpen)
            {
                _commandPalette.FocusInput();
                return;
            }

            CaptureFocusForCommandPalette();
            _commandPaletteFavicons.Clear();

            SearchEngineInfo engine = ViewModel.GetSearchEngine();
            _commandPaletteViewModel.SearchUrlTemplate = engine.UrlTemplate;
            _commandPaletteViewModel.SearchEngineName = engine.Name;
            _commandPaletteViewModel.Begin(BuildCommandPaletteTabs(), BuildCommandPaletteActions(),
                ViewModel.ActiveTab, initialText ?? "");

            _commandPalette.Accent = CommandPaletteAccent();
            _commandPalette.Open(XamlRoot, initialText ?? "");

            // History and bookmarks round-trip the core database; fetch them
            // after the bar's first frame so opening never waits on them.
            _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_commandPalette?.IsOpen != true)
                    return;
                try
                {
                    long profileId = ViewModel.ActiveProfileId;
                    DateTime now = DateTime.Now;
                    List<CommandPaletteCandidate> history = CommandPaletteSearch.PrepareHistory(
                        OrionBackend.GetHistoryForMenu(profileId, CommandPaletteHistoryLimit)
                            .Select(h => (h.Website, h.Address, StartPage.RelativeTime(h.VisitedAt, now))));
                    Dictionary<long, BookmarkEntry> folders = OrionBackend.GetBookmarkFolders(profileId)
                        .ToDictionary(f => f.Id);
                    List<CommandPaletteCandidate> bookmarks = [.. OrionBackend.GetBookmarks(profileId)
                        .Where(b => !b.IsFolder && b.Url.Length > 0)
                        .Select(b => new CommandPaletteCandidate(CommandPaletteKind.Bookmark, b.Title, b.Url)
                        {
                            Subtitle = FormatBookmarkLocation(b, folders),
                        })];
                    _commandPaletteViewModel.SetLibrary(history, bookmarks);
                }
                catch (Exception ex)
                {
                    OrionBackend.LogError($"Command bar: loading history/bookmarks failed: {ex.Message}");
                }
            });
        }

        /// <summary>The active space colour, falling back to the profile colour or default violet.</summary>
        private Windows.UI.Color CommandPaletteAccent()
        {
            if (IsSidebarLayout && ViewModel.ActiveGroup is { } activeGroup)
                return SpaceColors.For(activeGroup.Model.Id);
            Windows.UI.Color color = ViewModel.ActiveProfile.IconForeground is SolidColorBrush brush
                ? brush.Color
                : Microsoft.UI.Colors.Black;
            return color == Microsoft.UI.Colors.Black ? Windows.UI.Color.FromArgb(0xFF, 0x8B, 0x7C, 0xFF) : color;
        }

        private static string FormatBookmarkLocation(BookmarkEntry bookmark, Dictionary<long, BookmarkEntry> folders)
        {
            if (bookmark.ParentFolderId != 0 && folders.TryGetValue(bookmark.ParentFolderId, out BookmarkEntry? folder))
            {
                if (folder.FolderType == 2)
                    return "Favorites";
                if (folder.FolderType == 1)
                    return "Bookmarks";
                return $"Bookmarks \u203a {folder.Title}";
            }
            string host = SiteBadges.HostOf(bookmark.Url);
            return host.Length > 0 ? host : CommandPaletteSearch.DisplayUrl(bookmark.Url);
        }

        /// <summary>Every tab in this window, the active group's first; other groups' tabs name their group.</summary>
        private List<CommandPaletteCandidate> BuildCommandPaletteTabs()
        {
            var tabs = new List<CommandPaletteCandidate>();
            IEnumerable<TabGroupViewModel> groups = ViewModel.TabGroups
                .OrderBy(g => g == ViewModel.ActiveGroup ? 0 : 1);
            foreach (TabGroupViewModel group in groups)
            {
                string detail = group == ViewModel.ActiveGroup ? "" : group.Model.DisplayName;
                foreach (BrowserTab tab in group.Model.FlattenedTabs)
                {
                    tabs.Add(new CommandPaletteCandidate(CommandPaletteKind.Tab, tab.Title, tab.Url)
                    {
                        Tag = tab,
                        Detail = detail,
                    });
                }
            }
            return tabs;
        }

        /// <summary>The actions, in empty-query order ("New tab" first: Ctrl+T, Enter opens a plain new tab).</summary>
        private List<CommandPaletteCandidate> BuildCommandPaletteActions()
        {
            CommandPaletteCandidate action(CommandPaletteAction id, string title, string glyph, string keywords, string? shortcut) =>
                new(CommandPaletteKind.Action, title, "")
                {
                    Action = id,
                    Glyph = glyph,
                    Keywords = keywords,
                    Detail = shortcut != null && Shortcuts.ContainsKey(shortcut) ? ShortcutText(shortcut) : "",
                };

            var list = new List<CommandPaletteCandidate>
            {
                action(CommandPaletteAction.NewTab, "New tab", PhosphorIcons.Plus, "open blank start page", null),
                action(CommandPaletteAction.ReopenClosedTab, "Reopen closed tab", PhosphorIcons.ArrowCounterClockwise, "undo restore last", "UndoCloseTab"),
                action(CommandPaletteAction.Settings, "Settings", PhosphorIcons.Gear, "preferences options", "Settings"),
                action(CommandPaletteAction.Downloads, "Downloads", PhosphorIcons.DownloadSimple, "files", "ShowDownloads"),
                action(CommandPaletteAction.History, "History", PhosphorIcons.ClockCounterClockwise, "library visited", "ShowHistory"),
                action(CommandPaletteAction.ToggleSidebar, ViewModel.ShowSidebar ? "Hide sidebar" : "Show sidebar",
                    PhosphorIcons.Sidebar, "toggle sidebar panel tabs", "ShowSidebar"),
                action(CommandPaletteAction.TabOverview, "Tab overview", PhosphorIcons.SquaresFour, "all tabs grid", "TabOverview"),
                action(CommandPaletteAction.AddBookmark, "Bookmark this page", PhosphorIcons.Star, "add star favorite save", "AddBookmark"),
                action(CommandPaletteAction.FindInPage, "Find in page", PhosphorIcons.MagnifyingGlass, "search text", "Find"),
                action(CommandPaletteAction.NewWindow, "New window", PhosphorIcons.AppWindow, "open", "NewWindow"),
            };

            foreach (TabGroupViewModel group in ViewModel.TabGroups)
            {
                if (ReferenceEquals(group, ViewModel.ActiveGroup))
                    continue;
                string spaceName = group.DisplayName.EndsWith("space", StringComparison.OrdinalIgnoreCase)
                    ? group.DisplayName
                    : $"{group.DisplayName} space";
                list.Add(new CommandPaletteCandidate(CommandPaletteKind.Action, $"Open a new tab in {spaceName}", "")
                {
                    Action = CommandPaletteAction.NewTabInSpace,
                    Tag = group.Model,
                    DotColor = SpaceColors.For(group.Model.Id),
                    Keywords = $"space group {group.DisplayName}",
                });
            }

            return list;
        }

        /// <summary>Favicons for the shown rows: tabs use their live icon, pages the favicon cache.</summary>
        private void LoadCommandPaletteFavicons()
        {
            foreach (CommandPaletteItem item in _commandPaletteViewModel.Items)
            {
                if (item.Candidate.Tag is BrowserTab tab)
                {
                    item.Favicon = tab.FaviconImage;
                    continue;
                }
                if (item.Kind is not (CommandPaletteKind.History or CommandPaletteKind.Bookmark))
                    continue;
                _ = LoadCommandPaletteFaviconAsync(item);
            }
        }

        private async System.Threading.Tasks.Task LoadCommandPaletteFaviconAsync(CommandPaletteItem item)
        {
            string url = item.Candidate.Url;
            if (!_commandPaletteFavicons.TryGetValue(url, out ImageSource? image))
            {
                _commandPaletteFavicons[url] = null;
                try
                {
                    OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
                    if (result != null)
                        image = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
                }
                catch (Exception ex)
                {
                    OrionBackend.LogDebug($"Command bar: favicon for {url} failed: {ex.Message}");
                }
                _commandPaletteFavicons[url] = image;
            }
            item.Favicon = image;
        }

        private void OnCommandPaletteItemInvoked(CommandPaletteItem item, bool alternate)
        {
            CommandPaletteCandidate c = item.Candidate;
            if (c.Kind == CommandPaletteKind.Tab && c.Tag is BrowserTab tab)
            {
                OnOverviewTabActivated(tab);
                FocusActivePageSoon();
                return;
            }

            if (_commandPaletteViewModel.OpensInNewTabFor(item, alternate) is { } newTab)
            {
                OpenCommandPaletteUrl(c.Url, newTab);
                return;
            }

            RunCommandPaletteAction(c);
        }

        private void OpenCommandPaletteUrl(string url, bool newTab)
        {
            if (newTab || ViewModel.ActiveTab == null)
            {
                if (ViewModel.CreateNewTab(url) != null)
                    FocusActivePageSoon();
                return;
            }
            NavigateToUrl(url);
            FocusActivePageSoon();
        }

        private void RunCommandPaletteAction(CommandPaletteCandidate candidate)
        {
            switch (candidate.Action)
            {
                case CommandPaletteAction.NewTab:
                    CreateNewTab(ViewModel.ResolveNewTabUrl());
                    break;
                case CommandPaletteAction.NewTabInSpace:
                    if (candidate.Tag is TabGroup targetGroup)
                        ViewModel.SelectTabGroup(targetGroup);
                    CreateNewTab(ViewModel.ResolveNewTabUrl());
                    break;
                case CommandPaletteAction.NewWindow:
                    MainWindow.OpenForProfile(ViewModel.ActiveProfile);
                    break;
                case CommandPaletteAction.ReopenClosedTab:
                    _ = ViewModel.UndoCloseTab();
                    break;
                case CommandPaletteAction.Settings:
                    OpenSettingsTab();
                    break;
                case CommandPaletteAction.Downloads:
                    OpenDownloadsTab();
                    break;
                case CommandPaletteAction.History:
                    LibraryWindow.ShowHistory(profileId: ViewModel.ActiveProfileId);
                    break;
                case CommandPaletteAction.ToggleSidebar:
                    ViewModel.ShowSidebar = !ViewModel.ShowSidebar;
                    RestoreFocusAfterCommandPalette();
                    break;
                case CommandPaletteAction.TabOverview:
                    ToggleTabOverview();
                    break;
                case CommandPaletteAction.AddBookmark:
                    _ = ShowAddBookmarkDialog();
                    break;
                case CommandPaletteAction.FindInPage:
                    OpenFindBar();
                    break;
                default:
                    RestoreFocusAfterCommandPalette();
                    break;
            }
        }

        /// <summary>Remembers whether the page or a XAML control had focus, to give it back on Esc.</summary>
        private void CaptureFocusForCommandPalette()
        {
            NativeWebView? webView = ViewModel.ActiveTabViewModel?.NativeWebView;
            IntPtr focus = Win32.GetFocus();
            _commandPaletteRestorePage = webView != null && focus != IntPtr.Zero
                && (focus == webView.Hwnd.Value || Win32.IsChild(webView.Hwnd, focus));
            _commandPaletteRestoreControl = _commandPaletteRestorePage
                ? null
                : FocusManager.GetFocusedElement(XamlRoot) as Control;
        }

        private void RestoreFocusAfterCommandPalette()
        {
            if (_commandPaletteRestorePage)
                FocusActivePageSoon();
            else if (_commandPaletteRestoreControl is { XamlRoot: not null } control)
                _ = control.Focus(FocusState.Programmatic);
            _commandPaletteRestoreControl = null;
        }

        /// <summary>
        /// Gives Win32 focus to the active page once tab activation settles;
        /// otherwise focus stays in the XAML island and typing goes nowhere.
        /// </summary>
        private void FocusActivePageSoon()
        {
            _isEditingAddressBar = false;
            UpdateSidebarAddressDisplay();
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                NativeWebView? webView = ViewModel.ActiveTabViewModel?.NativeWebView;
                if (webView != null && Win32.IsWindow(webView.Hwnd))
                    _ = Win32.SetFocus(webView.Hwnd);
            });
        }
    }
}
