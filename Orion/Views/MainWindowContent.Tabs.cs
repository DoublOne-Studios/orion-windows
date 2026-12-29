using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace Orion
{
    public sealed partial class MainWindowContent
    {
        /// <summary>
        /// Guard flag: suppresses TabView.SelectionChanged while we are
        /// programmatically modifying the tab collection (close, close others,
        /// close to the right, move to group). Without this, the
        /// CollectionChanged(Reset) fired by each removal causes TabView to
        /// auto-select a tab and fire SelectionChanged synchronously — before
        /// our code sets the intended ActiveTab — producing double activations,
        /// spurious WebView creation, and flicker.
        /// </summary>
        private bool _suppressTabStripSelection;

        /// <summary>
        /// Subscribes to ViewModel.PropertyChanged so that all ActiveTab
        /// changes (from any source) are handled in one place.
        /// </summary>
        private void InitializeTabTracking()
        {
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.TabResetToStartPage += OnTabResetToStartPage;
            UpdateCompactTabsColumn();
            UpdateVerticalTabStripSource();

            // Subscribe to horizontal tab reorder events for each group
            foreach (TabGroupViewModel vm in ViewModel.TabGroups)
                vm.Model.FlattenedTabCollection.Reordered += OnHorizontalTabReordered;
            ViewModel.TabGroups.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null)
                {
                    foreach (TabGroupViewModel vm in e.NewItems)
                        vm.Model.FlattenedTabCollection.Reordered += OnHorizontalTabReordered;
                }

                if (e.OldItems != null)
                {
                    foreach (TabGroupViewModel vm in e.OldItems)
                        vm.Model.FlattenedTabCollection.Reordered -= OnHorizontalTabReordered;
                }
            };
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ActiveTab))
            {
                BrowserTab? tab = ViewModel.ActiveTab;
                if (tab != null)
                    OnActiveTabChanged(tab);
                else
                    UpdateWindowTitle();
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.TabLayout))
            {
                UpdateCompactTabsColumn();
                if (ViewModel.ActiveTab is { } tab)
                {
                    _ = DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ViewModel.TabLayout == TabLayout.standard)
                            HorizontalTabStrip.SelectedItem = tab;
                        else if (ViewModel.TabLayout == TabLayout.compact)
                            CompactTabStrip.SelectedItem = tab;
                    });
                }
            }
            else if (e.PropertyName is nameof(MainWindowViewModel.ShowNestedVerticalTabs)
                or nameof(MainWindowViewModel.ActiveGroupTabs))
            {
                UpdateVerticalTabStripSource();
            }
        }

        private DataTemplate? _nestedVerticalTabTemplate;

        private void UpdateVerticalTabStripSource()
        {
            _nestedVerticalTabTemplate ??= VerticalTabStrip.ItemTemplate;

            if (IsSidebarLayout)
            {
                // Always flat: SyncSidebarTodayTabs indents nested tabs itself.
                VerticalTabStrip.ItemTemplate = (DataTemplate)Resources["FlatVerticalTabTemplate"];
                VerticalTabStrip.ItemsSource = _sidebarTodayTabs;
            }
            else if (ViewModel.ShowNestedVerticalTabs)
            {
                VerticalTabStrip.ItemTemplate = _nestedVerticalTabTemplate;
                VerticalTabStrip.ItemsSource = ViewModel.ActiveGroupTabs;
            }
            else
            {
                foreach (BrowserTab tab in ViewModel.ActiveGroup?.Model.FlattenedTabs ?? [])
                    SetSidebarRow(tab, indentLevel: 0, nestedCount: 0);
                VerticalTabStrip.ItemTemplate = (DataTemplate)Resources["FlatVerticalTabTemplate"];
                VerticalTabStrip.ItemsSource = ViewModel.FlattenedActiveGroupTabs;
            }

            // The sidebar layout's Today list is a filtered mirror, not the
            // tab tree: a TreeView drop would reorder the mirror (or nest a
            // root tab into a real Children collection) behind the model's
            // back. Reordering stays available in the other layouts.
            bool canDrag = !IsSidebarLayout;
            VerticalTabStrip.CanDragItems = canDrag;
            VerticalTabStrip.CanReorderItems = canDrag;
            if (IsSidebarLayout)
            {
                // Which pinned tabs show in Pinned depends on nesting too.
                RefreshPinnedTabs();
                SyncSidebarTodayTabs();
            }
            QueueNestedTabLines();
        }

        private void UpdateCompactTabsColumn()
        {
            CompactTabsColumn.Width = ViewModel.TabLayout == TabLayout.compact
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
        }

        /// <summary>The previously active tab, captured on switch-away.</summary>
        private BrowserTab? _lastActiveTab;

        /// <summary>
        /// Reacts to any ActiveTab change: ensures web view exists, navigates, and syncs the horizontal tab strip.
        /// </summary>
        private void OnActiveTabChanged(BrowserTab tab)
        {
            // Capture the outgoing web tab's thumbnail while its view is
            // still the visible one (hidden views can't paint). Internal
            // tabs capture at activation instead — their async XAML render
            // would run only after this handler has already hidden them.
            if (_lastActiveTab != null && _lastActiveTab != tab && !_lastActiveTab.IsInternalPage)
                RequestTabThumbnail(_lastActiveTab);
            _lastActiveTab = tab;
            if (tab.IsInternalPage)
                ScheduleInternalPageThumbnail(tab);

            tab.IsHibernated = false;
            CloseWebContextMenu();
            // An open consent prompt belongs to the outgoing tab; closing it
            // denies that request once.
            PermissionPromptControl.Close();
            ExitElementFullscreenOnTabSwitch(tab);
            SyncFindBarToActiveTab(tab);

            bool alreadyLoaded = ViewModel.GetOrCreateTabViewModel(tab).NativeWebView != null;
            if (alreadyLoaded)
                ShowActiveTab(tab);
            else
                NavigateToUrl(tab.Url);
            SyncDevToolsPaneToActiveTab(tab);

            // Mirror the active tab's title into the OS window title.
            // -= then += keeps this at one handler per tab no matter how often
            // the tab is re-activated; the handler itself filters on sender.
            tab.PropertyChanged -= OnActiveTabTitleChanged;
            tab.PropertyChanged += OnActiveTabTitleChanged;
            UpdateWindowTitle();

            // Defer tab strip sync — nodes may not exist yet for newly added tabs
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (tab != ViewModel.ActiveTab)
                    return;
                if (ViewModel.TabLayout == TabLayout.standard)
                    HorizontalTabStrip.SelectedItem = tab;
                else if (ViewModel.TabLayout == TabLayout.compact)
                    CompactTabStrip.SelectedItem = tab;
                if (ViewModel.ShowSidebar && ViewModel.SelectedSidebarPage == SidebarPage.tabs)
                    VerticalTabStrip.SelectedItem = IsSidebarLayout ? SidebarRowFor(tab) : tab;
                RescueLostFocus();
                if (tab.Url == "about:blank")
                    _ = FocusAddressBar();
            });
        }

        /// <summary>
        /// Closing or leaving a tab whose page had the keyboard leaves focus on
        /// a destroyed or hidden window, and shortcuts stop working until the
        /// next click. Hands focus to the active tab in that case only: focus
        /// that is on something visible stays where it is.
        /// </summary>
        private void RescueLostFocus()
        {
            if (ParentWindow == null || IsCommandPaletteOpen
                || Win32.GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(ParentWindow))
                return;
            IntPtr focus = Win32.GetFocus();
            if (focus != IntPtr.Zero && Win32.IsWindowVisible(focus))
                return;

            FrameworkElement? page =
                SettingsPageContent.Visibility == Visibility.Visible ? SettingsPageContent
                : DownloadsPageContent.Visibility == Visibility.Visible ? DownloadsPageContent
                : StartPageContent.Visibility == Visibility.Visible ? StartPageContent
                : null;
            if (page != null)
                _ = (FocusManager.FindFirstFocusableElement(page) as Control)?.Focus(FocusState.Programmatic);
            else if (ViewModel.ActiveTabViewModel?.NativeWebView is NativeWebView webView && Win32.IsWindow(webView.Hwnd))
                _ = Win32.SetFocus(webView.Hwnd);
        }

        private void OnActiveTabTitleChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(BrowserTab.Title) && sender == ViewModel.ActiveTab)
                UpdateWindowTitle();
        }

        /// <summary>
        /// Writes the current active tab's title to the parent Window's title bar.
        /// Falls back to "DoublOne Orion" when no active tab or no title yet.
        /// </summary>
        private void UpdateWindowTitle()
        {
            if (ParentWindow == null)
                return;
            string? title = ViewModel.ActiveTab?.Title;
            ParentWindow.Title = string.IsNullOrEmpty(title)
                ? "DoublOne Orion"
                : $"{title} — DoublOne Orion";
        }

        /// <summary>
        /// Creates a new browser tab in response to a user gesture (Ctrl+T, the +
        /// button) and focuses the address bar so the user can start typing a URL.
        /// Deferred so the focus lands after the tab activation/strip sync settles.
        /// </summary>
        private void CreateNewTab(string url = "about:blank")
        {
            if (ViewModel.CreateNewTab(url) != null)
                _ = DispatcherQueue.TryEnqueue(() => _ = FocusAddressBar());
        }

        /// <summary>
        /// Opens a link diverted out of its originating view (modifier-clicked
        /// link or engine-computed disposition) as a new standalone tab or
        /// window. Background-gesture tabs are focused only when
        /// settings::tabs::when_opening_link_in_new_tab_make_it_active is on;
        /// settings::tabs::open_new_tab_next_to_current_tab picks the position.
        /// </summary>
        /// <param name="opener">The tab whose page holds the link; null for bookmarks, history and the like.</param>
        internal void OpenLink(string url, OrionBackend.OpenDisposition disposition, string? title = null,
            BrowserTab? opener = null)
        {
            if (disposition == OrionBackend.OpenDisposition.NewWindow)
            {
                OpenLinkInNewWindow(url, title);
                return;
            }

            bool makeActive = OrionBackend.GetBoolSetting(ViewModel.ActiveProfileId,
                "settings::tabs::when_opening_link_in_new_tab_make_it_active", "settings::tabs",
                "when_opening_link_in_new_tab_make_it_active", false);
            bool nextToCurrent = OrionBackend.GetBoolSetting(ViewModel.ActiveProfileId,
                "settings::tabs::open_new_tab_next_to_current_tab", "settings::tabs",
                "open_new_tab_next_to_current_tab", false);

            if (disposition == OrionBackend.OpenDisposition.NewForegroundTab || makeActive)
                _ = ViewModel.CreateNewTab(url, title, insertAfterActive: nextToCurrent, opener: NestingOpener(opener));
            else
                OpenNewBackgroundTab(url, insertAfterActive: nextToCurrent, title, NestingOpener(opener));
        }

        /// <summary>
        /// The tab a page opened from <paramref name="opener"/> should nest
        /// under. A favourite's tab shows as a tile, not as a row, so there is
        /// nothing to nest under.
        /// </summary>
        private BrowserTab? NestingOpener(BrowserTab? opener) =>
            opener != null && !IsOwnedFavorite(opener) ? opener : null;

        private void OpenLinkInNewWindow(string url, string? title = null)
        {
            // A link from a private window opens in a private window.
            var newWindow = new MainWindow(ViewModel.ActiveProfile, tabGroups: null, isPrivate: ViewModel.IsPrivate);
            newWindow.Activate();
            MainWindowViewModel vm = newWindow.MainWindowContent.ViewModel;
            // Replace the default blank tab created by the constructor
            BrowserTab? blankTab = vm.ActiveTab;
            _ = vm.CreateNewTab(url, title);
            if (blankTab != null)
                _ = vm.CloseTab(blankTab);
        }

        /// <summary>
        /// Switches to a different tab
        /// </summary>
        private void SwitchToTab(BrowserTab tab) => ViewModel.SwitchToTab(tab);

        /// <summary>
        /// Switches to the next or previous tab in the active group, wrapping around.
        /// </summary>
        private void SwitchToAdjacentTab(bool forward)
        {
            if (ViewModel.ActiveGroup is not { } activeGroup)
                return;

            FlattenedTabCollection tabs = activeGroup.Model.FlattenedTabCollection;
            int count = tabs.Count;
            if (count <= 1)
                return;

            int current = activeGroup.ActiveTab != null ? tabs.IndexOf(activeGroup.ActiveTab) : 0;
            int next = forward
                ? (current + 1) % count
                : (current - 1 + count) % count;
            ViewModel.SwitchToTab(tabs[next]);
        }

        /// <summary>
        /// Ctrl+1..9: switches to the Nth displayed tab when
        /// settings::tabs::use_ctrl_1_to_9_to_switch_tabs is on, else opens the
        /// Nth bookmarks bar bookmark in the current tab.
        /// </summary>
        private void HandleCtrlNumberShortcut(int num)
        {
            bool switchTabs = OrionBackend.GetBoolSetting(ViewModel.ActiveProfileId,
                "settings::tabs::use_ctrl_1_to_9_to_switch_tabs", "settings::tabs",
                "use_ctrl_1_to_9_to_switch_tabs", true);

            if (switchTabs)
                SwitchToTabByNumber(num);
            else
                OpenBookmarkBarBookmarkByNumber(num);
        }

        private void SwitchToTabByNumber(int num)
        {
            if (ViewModel.ActiveGroup is not { } activeGroup)
                return;

            FlattenedTabCollection tabs = activeGroup.Model.FlattenedTabCollection;
            int count = tabs.Count;
            if (count == 0)
                return;

            // 9 means the last tab; 1..8 past the end clamp to the last tab
            int index = num == 9 ? count - 1 : Math.Min(num - 1, count - 1);
            ViewModel.SwitchToTab(tabs[index]);
        }

        private void OpenBookmarkBarBookmarkByNumber(int num)
        {
            List<BookmarkTreeNode> bookmarks = [.. GetBookmarkBarNodes().Where(n => !n.IsFolder)];
            if (bookmarks.Count == 0)
                return;

            BookmarkTreeNode bookmark = bookmarks[Math.Min(num - 1, bookmarks.Count - 1)];
            if (!string.IsNullOrEmpty(bookmark.Url))
                NavigateCurrentTabToBookmark(bookmark.Url, bookmark.Title);
        }

        private void MarkTabDone(BrowserTab tab)
        {
            // Like SigmaOS's "Done" workflow: archive the unpinned tab into
            // recently closed (undoable via Ctrl+Shift+T). Pinned tabs stay put.
            if (tab.IsPinned)
                return;

            string archivedTitle = tab.Title;
            string archivedUrl = tab.Url;
            CloseTab(tab, force: false, onParentPreserved: () =>
            {
                // As in a regular close: a private tab leaves no record.
                if (!ViewModel.IsPrivate
                    && !string.IsNullOrEmpty(archivedUrl)
                    && archivedUrl != "about:blank"
                    && !BrowserTab.IsStartPageUrl(archivedUrl))
                {
                    OrionBackend.CreateRecentlyClosedTab(ViewModel.ActiveProfileId, archivedTitle, archivedUrl);
                }
            });
        }

        /// <summary>
        /// Closes a tab. If the last tab was closed, closes the window.
        /// Pinned tabs are locked against accidental close (Ctrl+W, close button,
        /// middle-click) unless <paramref name="force"/> is true (explicit menu action).
        /// </summary>
        private void CloseTab(BrowserTab tab) => CloseTab(tab, force: false);

        private void CloseTab(BrowserTab tab, bool force, Action? onParentPreserved = null)
        {
            _suppressTabStripSelection = true;
            try
            {
                if (ViewModel.CloseTab(tab, out BrowserTab? navigateToStartPage, force))
                    ParentWindow?.Close();
                else if (navigateToStartPage != null && ViewModel.ResetTabToStartPage(navigateToStartPage))
                {
                    // Only once the reset is saved: if it failed, the page is
                    // still open and must not show up as closed.
                    onParentPreserved?.Invoke();
                }
            }
            finally
            {
                _suppressTabStripSelection = false;
            }
            SyncTabStripSelection();
        }

        /// <summary>
        /// A tab of this window was reset to the Start Page, here or in another
        /// window showing the same tab.
        /// </summary>
        private void OnTabResetToStartPage(BrowserTab tab)
        {
            // Park the native view on about:blank (selected or not): the old
            // page, left loaded behind the Start Page, could otherwise report
            // a new title or URL and overwrite the reset.
            ViewModel.FindTabViewModel(tab)?.NativeWebView?.LoadUrl("about:blank");
            if (tab == ViewModel.ActiveTab)
                NavigateToUrl(BrowserTab.StartPageUrl);
        }

        private void VerticalTabClose_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is BrowserTab tab)
                CloseTab(tab);
        }

        private void VerticalTabFold_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: BrowserTab tab })
                ViewModel.SetTabCollapsed(tab, !tab.IsCollapsed);
        }

        private void VerticalTab_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed
                && sender is TreeViewItem item && item.DataContext is BrowserTab tab
                && !tab.IsPinned)
            {
                CloseTab(tab);
                e.Handled = true;
            }
        }

        private void VerticalTabTreeView_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
        {
            if (args.InvokedItem is BrowserTab tab)
                SwitchToTab(tab);
        }


        /// <summary>
        /// Builds a context menu flyout for a tab with standard browser actions.
        /// </summary>
        private MenuFlyout BuildTabContextMenu(BrowserTab tab)
        {
            var flyout = new MenuFlyout();

            var bookmark = new MenuFlyoutItem { Text = "Bookmark Tab" };
            bookmark.Click += (s, e) => _ = ShowAddBookmarkDialog(tab);
            flyout.Items.Add(bookmark);

            var duplicate = new MenuFlyoutItem { Text = "Duplicate Tab" };
            duplicate.Click += (s, e) => ViewModel.DuplicateTab(tab);
            flyout.Items.Add(duplicate);

            var copyLink = new MenuFlyoutItem { Text = "Copy Link" };
            copyLink.Click += (s, e) =>
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(tab.Url);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            };
            flyout.Items.Add(copyLink);

            var moveTab = new MenuFlyoutSubItem { Text = "Move Tab" };
            foreach (TabGroupViewModel groupVm in ViewModel.TabGroups)
            {
                if (groupVm == ViewModel.ActiveGroup)
                    continue;
                TabGroup moveTarget = groupVm.Model;
                var groupItem = new MenuFlyoutItem { Text = moveTarget.DisplayName };
                groupItem.Click += (s, e) =>
                {
                    _suppressTabStripSelection = true;
                    try { ViewModel.MoveTabToGroup(tab, moveTarget); }
                    finally { _suppressTabStripSelection = false; }
                    SyncTabStripSelection();
                };
                moveTab.Items.Add(groupItem);
            }
            if (moveTab.Items.Count == 0)
                moveTab.Items.Add(new MenuFlyoutItem { Text = "(No other groups)", IsEnabled = false });
            flyout.Items.Add(moveTab);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var pin = new MenuFlyoutItem { Text = tab.IsPinned ? "Unpin Tab" : "Pin Tab" };
            pin.Click += (s, e) =>
            {
                tab.IsPinned = !tab.IsPinned;
                if (tab.IsPinned)
                    ViewModel.ActiveGroup?.Model.LiftPinnedTab(tab);
                // The sidebar only watches the active tab, so a pin change on
                // any other tab must refresh Pinned and Today here.
                RefreshPinnedTabs();
                SyncSidebarTodayTabs();
            };
            flyout.Items.Add(pin);

            var reload = new MenuFlyoutItem { Text = "Reload Tab" };
            BrowserTabViewModel? tabVm = ViewModel.FindTabViewModel(tab);
            reload.IsEnabled = tabVm?.HasNativeWebView ?? false;
            reload.Click += (s, e) => tabVm?.ReloadCommand.Execute(null);
            flyout.Items.Add(reload);

            var suspend = new MenuFlyoutItem { Text = "Suspend Tab", IsEnabled = false };
            flyout.Items.Add(suspend);

            var suspendOthers = new MenuFlyoutItem { Text = "Suspend Other Tabs", IsEnabled = false };
            flyout.Items.Add(suspendOthers);

            flyout.Items.Add(new MenuFlyoutSeparator());

            if (!tab.IsPinned)
            {
                var markDone = new MenuFlyoutItem { Text = "Mark as Done", KeyboardAcceleratorTextOverride = ShortcutText("MarkTabDone") };
                markDone.Click += (s, e) => MarkTabDone(tab);
                flyout.Items.Add(markDone);
            }

            var close = new MenuFlyoutItem { Text = tab.IsPinned ? "Close Pinned Tab" : "Close Tab" };
            close.Click += (s, e) => CloseTab(tab, force: true);
            flyout.Items.Add(close);

            BrowserTab[] allTabs = ViewModel.ActiveGroup?.Model.FlattenedTabs.ToArray() ?? [];
            int tabIndex = Array.IndexOf(allTabs, tab);

            var closeOthers = new MenuFlyoutItem
            {
                Text = "Close Other Tabs",
                IsEnabled = allTabs.Length > 1
            };
            closeOthers.Click += (s, e) =>
            {
                _suppressTabStripSelection = true;
                try { ViewModel.CloseOtherTabs(tab); }
                finally { _suppressTabStripSelection = false; }
                SyncTabStripSelection();
            };
            flyout.Items.Add(closeOthers);

            var closeRight = new MenuFlyoutItem
            {
                Text = ViewModel.TabLayout != TabLayout.vertical ? "Close Tabs to the Right" : "Close Tabs Below",
                IsEnabled = tabIndex >= 0 && tabIndex < allTabs.Length - 1
            };
            closeRight.Click += (s, e) =>
            {
                _suppressTabStripSelection = true;
                try { ViewModel.CloseTabsToTheRight(tab); }
                finally { _suppressTabStripSelection = false; }
                SyncTabStripSelection();
            };
            flyout.Items.Add(closeRight);

            return flyout;
        }

        private void VerticalTab_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs args)
        {
            if (sender is not TreeViewItem treeItem || treeItem.DataContext is not BrowserTab tab)
                return;

            HideTabHoverPreview();
            MenuFlyout flyout = BuildTabContextMenu(tab);
            flyout.ShowAt(treeItem, new FlyoutShowOptions
            {
                Position = args.GetPosition(treeItem)
            });
        }

        private void HorizontalTab_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs args)
        {
            if (sender is not FrameworkElement element || element.Tag is not BrowserTab tab)
                return;

            HideTabHoverPreview();
            MenuFlyout flyout = BuildTabContextMenu(tab);
            flyout.ShowAt(element, new FlyoutShowOptions
            {
                Position = args.GetPosition(element)
            });
        }

        private void VerticalTabStrip_DragItemsCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
        {
            // Drag is off in the sidebar layout; if one slips through, restore
            // the mirror from the model instead of persisting a mirror order.
            if (IsSidebarLayout)
            {
                SyncSidebarTodayTabs();
                return;
            }

            ViewModel.ActiveGroup?.Model.EnforcePinnedConstraints();
            ViewModel.ActiveGroup?.Model.NotifyTreeChanged();

            // TreeView can restructure parent-child relationships. Use
            // is_nested=true so the core moves descendants atomically.
            foreach (object item in args.Items)
            {
                if (item is BrowserTab tab)
                    PersistTabMove(tab, isNested: true);
            }
        }

        private void OnHorizontalTabReordered(BrowserTab tab) => PersistTabMove(tab);

        /// <summary>
        /// Persists a tab's new position after a drag-drop reorder via the core's
        /// move_tab API.
        /// </summary>
        private void PersistTabMove(BrowserTab tab, bool isNested = false)
        {
            if (tab.Id == 0 || ViewModel.ActiveGroup is not { } activeGroup)
                return;

            TabGroup group = activeGroup.Model;
            if (!group.TryFindParentTab(tab, out BrowserTab? parent))
            {
                OrionBackend.LogWarning($"PersistTabMove: tab {tab.Id} is not in the active group's tree");
                return;
            }
            ObservableCollection<BrowserTab> siblings = parent?.Children ?? group.Tabs;
            int index = siblings.IndexOf(tab);
            if (index < 0)
                return;
            long afterTabId = index + 1 < siblings.Count ? siblings[index + 1].Id : 0;

            OrionBackend.MoveTab(tab.Id, group.Id, parent?.Id ?? 0, afterTabId, isNested);
        }

        private void NewTab_Click(object sender, RoutedEventArgs e) => CreateNewTab(ViewModel.ResolveNewTabUrl());

        private void TabStrip_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
        {
            if (args.Item is BrowserTab tab)
                CloseTab(tab);
        }

        /// <summary>
        /// Pushes the ViewModel's ActiveTab into the visible TabView after a
        /// guarded collection mutation (the guard suppressed auto-selection).
        /// </summary>
        private void SyncTabStripSelection()
        {
            if (ViewModel.ActiveTab is not { } activeTab)
                return;
            if (ViewModel.TabLayout == TabLayout.standard)
                HorizontalTabStrip.SelectedItem = activeTab;
            else if (ViewModel.TabLayout == TabLayout.compact)
                CompactTabStrip.SelectedItem = activeTab;
        }

        private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTabStripSelection)
                return;
            if (sender is TabView tabView && tabView.SelectedItem is BrowserTab tab)
            {
                if (ViewModel.ActiveTab != tab)
                    SwitchToTab(tab);
            }
        }


        private void TabOverviewButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleTabOverview();
        }

        /// <summary>
        /// Opens a settings tab, or switches to an existing one.
        /// </summary>
        internal void OpenSettingsTab(string? category = null)
        {
            // Look for an existing settings tab
            BrowserTab? settingsTab = ViewModel.ActiveGroup?.Model.FlattenedTabs
                .FirstOrDefault(t => t.Url == "orion://settings");

            if (settingsTab != null)
                SwitchToTab(settingsTab);
            else
                _ = ViewModel.CreateNewTab("orion://settings");

            if (category != null)
                SettingsPageContent.SelectCategory(category);
        }

        /// <summary>
        /// Opens a downloads tab, or switches to an existing one.
        /// </summary>
        private void OpenDownloadsTab()
        {
            BrowserTab? downloadsTab = ViewModel.ActiveGroup?.Model.FlattenedTabs
                .FirstOrDefault(t => t.Url == "orion://downloads");

            if (downloadsTab != null)
            {
                SwitchToTab(downloadsTab);
            }
            else
            {
                if (ViewModel.CreateNewTab("orion://downloads") != null)
                    NavigateToUrl("orion://downloads");
            }
        }
    }
}
