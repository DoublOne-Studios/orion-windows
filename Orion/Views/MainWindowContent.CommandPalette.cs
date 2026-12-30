using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Orion
{
    public sealed partial class MainWindowContent
    {
        private const int CommandPaletteHistoryLimit = 2000;
        private const int CommandPaletteFaviconCacheLimit = 400;

        /// <summary>
        /// How long a loaded history/bookmark list is reused: reopening the bar
        /// within this window costs no database round trip on the UI thread.
        /// Pages visited in the meantime are mostly still open, so they show as tabs.
        /// </summary>
        private static readonly TimeSpan CommandPaletteLibraryMaxAge = TimeSpan.FromSeconds(30);

        private CommandPalette? _commandPalette;
        private readonly CommandPaletteViewModel _commandPaletteViewModel = new();

        // A Task per URL, so concurrent requests share one load instead of
        // the second one seeing a "loading" placeholder and keeping no icon.
        private readonly Dictionary<string, Task<ImageSource?>> _commandPaletteFavicons = [];
        private bool _commandPaletteFaviconPassQueued;

        private (long ProfileId, DateTime LoadedAt, List<CommandPaletteCandidate> History, List<CommandPaletteCandidate> Bookmarks)? _commandPaletteLibrary;
        private Control? _commandPaletteRestoreControl;
        private NativeWebView? _commandPaletteRestorePage;
        // The page a closed palette is about to give focus back to, until that
        // queued return runs. A palette reopened meanwhile inherits it.
        private NativeWebView? _commandPalettePendingPage;

        // Bumped on every opening, so focus queued for a palette session that
        // has since been replaced by a reopened palette stays put.
        private int _commandPaletteSession;

        internal bool IsCommandPaletteOpen => _commandPalette?.IsOpen == true;

        /// <summary>
        /// Drops the cached history and bookmarks after they change, so the
        /// next opening never shows deleted entries (cleared history must not
        /// reappear, even briefly).
        /// </summary>
        private void InvalidateCommandPaletteLibrary() => _commandPaletteLibrary = null;

        /// <summary>Closes the bar without a choice (window closing, layout teardown).</summary>
        internal void CloseCommandPalette() => _commandPalette?.Close();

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
                _commandPalette = new CommandPalette(_commandPaletteViewModel)
                {
                    HostShortcut = DispatchCommandPaletteShortcut,
                };
                _commandPalette.ItemInvoked += OnCommandPaletteItemInvoked;
                _commandPalette.Dismissed += RestoreFocusAfterCommandPalette;
                _commandPaletteViewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CommandPaletteViewModel.Groups))
                        QueueCommandPaletteFavicons();
                };
                // The bar is a windowed popup: it would outlive a closing window.
                Unloaded += (_, _) => CloseCommandPalette();
            }

            if (_commandPalette.IsOpen)
            {
                _commandPaletteViewModel.OpensInNewTab = !replaceCurrentTab;
                _commandPalette.FocusInput();
                return;
            }

            _commandPaletteSession++;
            CaptureFocusForCommandPalette();
            if (_commandPaletteFavicons.Count > CommandPaletteFaviconCacheLimit)
                _commandPaletteFavicons.Clear();

            long profileId = ViewModel.ActiveProfileId;
            List<CommandPaletteCandidate>? cachedHistory = null;
            List<CommandPaletteCandidate>? cachedBookmarks = null;
            bool fresh = ViewModel.IsPrivate;
            if (!ViewModel.IsPrivate && _commandPaletteLibrary is { } library && library.ProfileId == profileId)
            {
                cachedHistory = library.History;
                cachedBookmarks = library.Bookmarks;
                fresh = DateTime.UtcNow - library.LoadedAt < CommandPaletteLibraryMaxAge;
            }

            SearchEngineInfo engine = ViewModel.GetSearchEngine();
            _commandPaletteViewModel.SearchUrlTemplate = engine.UrlTemplate;
            _commandPaletteViewModel.SearchEngineName = engine.Name;
            _commandPaletteViewModel.Begin(BuildCommandPaletteTabs(), BuildCommandPaletteActions(),
                ViewModel.ActiveTab, initialText ?? "", opensInNewTab: !replaceCurrentTab,
                history: cachedHistory, bookmarks: cachedBookmarks);

            _commandPalette.Accent = SpaceAccent();
            _commandPalette.Open(XamlRoot, initialText ?? "");

            if (fresh)
                return;

            // History and bookmarks round-trip the core database on this
            // thread; fetch them after the bar's first frame (showing the
            // last copy meanwhile) so opening never waits on them.
            _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_commandPalette?.IsOpen != true || ViewModel.ActiveProfileId != profileId)
                    return;
                try
                {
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
                    _commandPaletteLibrary = (profileId, DateTime.UtcNow, history, bookmarks);
                    if (_commandPalette?.IsOpen == true)
                        _commandPaletteViewModel.SetLibrary(history, bookmarks);
                }
                catch (Exception ex)
                {
                    OrionBackend.LogError($"Command bar: loading history/bookmarks failed: {ex.Message}");
                }
            });
        }

        /// <summary>The active space colour, falling back to the profile colour or default violet.</summary>
        private Windows.UI.Color SpaceAccent()
        {
            if (ViewModel.IsPrivate)
                return Windows.UI.Color.FromArgb(255, 0x8B, 0x7C, 0xFF);
            if (ViewModel.ActiveGroup is { } activeGroup)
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
                action(CommandPaletteAction.MarkTabDone, "Mark tab as done", PhosphorIcons.Check, "done archive complete clear finish", "MarkTabDone"),
                action(CommandPaletteAction.Settings, "Settings", PhosphorIcons.Gear, "preferences options", "Settings"),
                action(CommandPaletteAction.Downloads, "Downloads", PhosphorIcons.DownloadSimple, "files", "ShowDownloads"),
                action(CommandPaletteAction.History, "History", PhosphorIcons.ClockCounterClockwise, "library visited", "ShowHistory"),
                action(CommandPaletteAction.ToggleSidebar, ViewModel.ShowSidebar ? "Hide sidebar" : "Show sidebar",
                    PhosphorIcons.Sidebar, "toggle sidebar panel tabs", "ShowSidebar"),
                action(CommandPaletteAction.FocusMode, _isFocusMode ? "Exit focus mode" : "Focus mode",
                    PhosphorIcons.Eye, "distraction free zen hide chrome", "FocusMode"),
                action(CommandPaletteAction.TabOverview, "Tab overview", PhosphorIcons.SquaresFour, "all tabs grid", "TabOverview"),
                action(CommandPaletteAction.AddBookmark, "Bookmark this page", PhosphorIcons.Star, "add star favorite save", "AddBookmark"),
                action(CommandPaletteAction.FindInPage, "Find in page", PhosphorIcons.MagnifyingGlass, "search text", "Find"),
                action(CommandPaletteAction.NewWindow, "New window", PhosphorIcons.AppWindow, "open", "NewWindow"),
#if !PACKAGED
                action(CommandPaletteAction.CheckForUpdates, "Check for updates", PhosphorIcons.ArrowsClockwise, "upgrade new version release", null),
#endif
            };

            if (OrionBackend.IsBlinkEngine)
                list.Insert(1, action(CommandPaletteAction.NewPrivateWindow, "New private window", PhosphorIcons.LockSimple, "incognito private anonymous", "NewPrivateWindow"));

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

        /// <summary>
        /// Favicons for the shown rows: tabs use their live icon at once;
        /// history and bookmark rows read the favicon database, which is a
        /// synchronous call on this thread, so that waits for one low-priority
        /// pass after the re-rank (typing re-ranks often; only the rows still
        /// shown by then are looked up, one per dispatcher turn).
        /// </summary>
        private void QueueCommandPaletteFavicons()
        {
            bool needsLookup = false;
            foreach (CommandPaletteItem item in _commandPaletteViewModel.Items)
            {
                if (item.Candidate.Tag is BrowserTab tab)
                    item.Favicon = tab.FaviconImage;
                else if (item.Kind is CommandPaletteKind.History or CommandPaletteKind.Bookmark)
                {
                    if (_commandPaletteFavicons.TryGetValue(item.Candidate.Url, out Task<ImageSource?>? known)
                        && known.IsCompletedSuccessfully)
                        item.Favicon = known.Result;
                    else
                        needsLookup = true;
                }
            }

            if (!needsLookup || _commandPaletteFaviconPassQueued)
                return;
            _commandPaletteFaviconPassQueued = true;
            _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _ = LoadCommandPaletteFaviconsAsync());
        }

        private async Task LoadCommandPaletteFaviconsAsync()
        {
            IReadOnlyList<CommandPaletteItem> items = _commandPaletteViewModel.Items;
            try
            {
                foreach (CommandPaletteItem item in items)
                {
                    if (_commandPalette?.IsOpen != true || !ReferenceEquals(items, _commandPaletteViewModel.Items))
                        return;
                    if (item.Kind is not (CommandPaletteKind.History or CommandPaletteKind.Bookmark)
                        || item.Candidate.Tag is BrowserTab)
                        continue;

                    string url = item.Candidate.Url;
                    if (!_commandPaletteFavicons.TryGetValue(url, out Task<ImageSource?>? load))
                    {
                        load = LoadCommandPaletteFaviconAsync(url);
                        _commandPaletteFavicons[url] = load;
                        // Give input and rendering a turn between database reads.
                        await YieldToDispatcherAsync();
                    }
                    item.Favicon = await load;
                }
            }
            finally
            {
                _commandPaletteFaviconPassQueued = false;
                // Rows re-ranked while this pass ran were skipped by the queued flag.
                if (_commandPalette?.IsOpen == true && !ReferenceEquals(items, _commandPaletteViewModel.Items))
                    QueueCommandPaletteFavicons();
            }
        }

        private static async Task<ImageSource?> LoadCommandPaletteFaviconAsync(string url)
        {
            try
            {
                OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(url);
                return result != null ? await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl) : null;
            }
            catch (Exception ex)
            {
                OrionBackend.LogDebug($"Command bar: favicon for {url} failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Resumes on this thread after already-queued work (input, layout) has run.</summary>
        private Task YieldToDispatcherAsync()
        {
            var done = new TaskCompletionSource();
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => done.SetResult()))
                done.SetResult();
            return done.Task;
        }

        private void OnCommandPaletteItemInvoked(CommandPaletteItem item, bool alternate)
        {
            CommandPaletteCandidate c = item.Candidate;
            if (c.Kind == CommandPaletteKind.Tab && c.Tag is BrowserTab tab)
            {
                OnOverviewTabActivated(tab);
                FocusActivePageSoon(afterCommandPalette: true);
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
                    FocusActivePageSoon(afterCommandPalette: true);
                return;
            }
            NavigateToUrl(url);
            FocusActivePageSoon(afterCommandPalette: true);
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
                case CommandPaletteAction.NewPrivateWindow:
                    _ = MainWindow.OpenPrivateForProfile(ViewModel.ActiveProfile);
                    break;
                case CommandPaletteAction.ReopenClosedTab:
                    _ = ViewModel.UndoCloseTab();
                    break;
                case CommandPaletteAction.MarkTabDone:
                    if (ViewModel.ActiveTab is { } doneTab)
                        MarkTabDone(doneTab);
                    RestoreFocusAfterCommandPalette();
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
                case CommandPaletteAction.FocusMode:
                    ToggleFocusMode();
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
#if !PACKAGED
                case CommandPaletteAction.CheckForUpdates:
                    _ = CheckForUpdatesAsync();
                    break;
#endif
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
            bool pageFocused = webView != null && focus != IntPtr.Zero
                && (focus == webView.Hwnd.Value || Win32.IsChild(webView.Hwnd, focus));
            // Reopened before the previous palette's focus return ran: native
            // focus hasn't reached the page yet, so inherit that return
            // instead of capturing the interim state.
            // A control that took focus meanwhile (e.g. Find in Page) is newer
            // than that return and wins.
            Control? focusedControl = FocusManager.GetFocusedElement(XamlRoot) as Control;
            // Containers that merely hold focus in between (not tab stops) don't count.
            bool controlTookFocus = focusedControl is { IsTabStop: true, Visibility: Visibility.Visible };
            if (!pageFocused && !controlTookFocus && webView != null
                && ReferenceEquals(_commandPalettePendingPage, webView))
                pageFocused = true;
            _commandPalettePendingPage = null;
            _commandPaletteRestorePage = pageFocused ? webView : null;
            _commandPaletteRestoreControl = pageFocused ? null : focusedControl;
        }

        private void RestoreFocusAfterCommandPalette()
        {
            // The page the palette was opened from, not whichever tab is active
            // by then: a tab close landing meanwhile must not hand focus to its
            // successor.
            if (_commandPaletteRestorePage is { } page)
                FocusPageIfStillCurrent(page);
            else if (_commandPaletteRestoreControl is { XamlRoot: not null } control && !control.Focus(FocusState.Programmatic))
                FocusPageIfStillCurrent(ViewModel.ActiveTabViewModel?.NativeWebView);
            _commandPaletteRestorePage = null;
            _commandPaletteRestoreControl = null;
        }

        /// <summary>
        /// Gives focus back to <paramref name="target"/> (the page the palette
        /// was opened from, or the page standing in for a chrome control that
        /// can't take focus back, e.g. one Focus Mode hid), but only if it is
        /// still the active tab's page and no other page has taken focus
        /// meanwhile. (Focus moving within the app's own UI, as when the
        /// palette's popup closes, doesn't count.) Nor if the palette has
        /// reopened by then: its search box keeps focus. Nor if a control
        /// took focus after the restore was requested (e.g. Find in Page
        /// opened meanwhile): a newer command put it there on purpose.
        /// </summary>
        private void FocusPageIfStillCurrent(NativeWebView? target)
        {
            if (target == null || ViewModel.ActiveTabViewModel?.NativeWebView != target)
                return;
            _isEditingAddressBar = false;
            UpdateSidebarAddressDisplay();
            int session = _commandPaletteSession;
            object? focusedAtRequest = XamlRoot != null ? FocusManager.GetFocusedElement(XamlRoot) : null;
            _commandPalettePendingPage = target;
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                // A superseded callback leaves the marker to the newer palette session.
                if (session == _commandPaletteSession && ReferenceEquals(_commandPalettePendingPage, target))
                    _commandPalettePendingPage = null;
                if (session != _commandPaletteSession || IsCommandPaletteOpen)
                    return;
                if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focusedNow
                    && !ReferenceEquals(focusedNow, focusedAtRequest))
                    return;
                if (ViewModel.ActiveTabViewModel?.NativeWebView != target || !Win32.IsWindow(target.Hwnd))
                    return;
                if (FocusedHostedBrowser() is { } focused && focused != target.Hwnd)
                    return;
                _ = Win32.SetFocus(target.Hwnd);
            });
        }

        /// <summary>The hosted browser window holding keyboard focus, if any.</summary>
        private Win32.HWND? FocusedHostedBrowser()
        {
            for (IntPtr h = Win32.GetFocus(); h != IntPtr.Zero; h = Win32.GetParent(h))
            {
                if (WebViewHost.Contains(h))
                    return h;
            }
            return null;
        }

        /// <summary>
        /// Gives Win32 focus to the active page once tab activation settles;
        /// otherwise focus stays in the XAML island and typing goes nowhere.
        /// With <paramref name="afterCommandPalette"/>, skipped if the palette
        /// has reopened by then, so its search box keeps focus.
        /// </summary>
        private void FocusActivePageSoon(bool afterCommandPalette = false)
        {
            _isEditingAddressBar = false;
            UpdateSidebarAddressDisplay();
            int session = _commandPaletteSession;
            NativeWebView? pending = afterCommandPalette ? ViewModel.ActiveTabViewModel?.NativeWebView : null;
            if (pending != null)
                _commandPalettePendingPage = pending;
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (pending != null && session == _commandPaletteSession
                    && ReferenceEquals(_commandPalettePendingPage, pending))
                    _commandPalettePendingPage = null;
                if (afterCommandPalette && (session != _commandPaletteSession || IsCommandPaletteOpen))
                    return;
                if (ActivePageView is { } webView && Win32.IsWindow(webView.Hwnd))
                {
                    _ = Win32.SetFocus(webView.Hwnd);
                }
                else if (AddressBarTextBox.FocusState != FocusState.Unfocused)
                {
                    // The address bar hides its text box when not in use, so
                    // typing there would go unseen.
                    FrameworkElement? page = new FrameworkElement[] { SettingsPageContent, DownloadsPageContent, StartPageContent }
                        .FirstOrDefault(p => p.Visibility == Visibility.Visible);
                    if (page != null && FocusManager.FindFirstFocusableElement(page) is Control first)
                        _ = first.Focus(FocusState.Programmatic);
                }
            });
        }
    }
}
