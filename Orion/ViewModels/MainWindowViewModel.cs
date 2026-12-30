using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;

namespace Orion
{
    public static class SidebarPageExtensions
    {
        public static string DisplayName(this SidebarPage page) => page switch
        {
            SidebarPage.not_set => page.ToString(),
            SidebarPage.windows => "Tab Groups",
            SidebarPage.tabs => "Tabs",
            SidebarPage.bookmarks => "Bookmarks",
            SidebarPage.reading_list => "Reading List",
            _ => page.ToString(),
        };

        public static string Glyph(this SidebarPage page) => page switch
        {
            SidebarPage.not_set => PhosphorIcons.File,
            SidebarPage.windows => PhosphorIcons.Browsers,
            SidebarPage.tabs => PhosphorIcons.Tabs,
            SidebarPage.bookmarks => PhosphorIcons.Star,
            SidebarPage.reading_list => PhosphorIcons.BookOpen,
            _ => PhosphorIcons.File,
        };
    }

    /// <summary>
    /// ViewModel for MainWindow managing tab groups and tabs.
    /// </summary>
    public partial class MainWindowViewModel : ObservableObject
    {
        /// <summary>
        /// Shared saved TabGroup models across all windows, keyed by profile ID.
        /// When a group is added/removed, all windows with the same profile react
        /// by creating/removing their own TabGroupViewModel wrappers with independent
        /// ActiveTab state.
        /// </summary>
        private static readonly Dictionary<long, ObservableCollection<TabGroup>> _sharedSavedGroupsByProfile = [];

        /// <summary>Notifies open windows when a shared pinned tab is explicitly deleted.</summary>
        private static event Action<long, long>? SharedPinnedTabDeleted;

        /// <summary>
        /// Notifies open windows (profile ID, restored pin) when undo brings
        /// back a pinned tab that Close Pinned Tab deleted.
        /// </summary>
        private static event Action<long, RestoredPin>? SharedPinnedTabRestored;

        /// <summary>A pin deleted by Close Pinned Tab, kept so undo can restore it.</summary>
        private sealed record ClosedPin(string Title, string Url, int Index, long Order)
        {
            /// <summary>
            /// A row an earlier restore saved but could neither pin nor
            /// remove: the next attempt reuses it instead of saving another.
            /// </summary>
            public long PendingRowId { get; set; }
        }

        /// <summary>A pin brought back by undo: its new saved ID and its place among the pins.</summary>
        private sealed record RestoredPin(long Id, string Title, string Url, int Index);

        /// <summary>
        /// Pins deleted by Close Pinned Tab, newest last, per profile. Pins are
        /// shared by every window of a profile, so any of them can undo one.
        /// Kept for this run only: after a relaunch Recently Closed still
        /// reopens the page, as a regular tab.
        /// </summary>
        private static readonly Dictionary<long, List<ClosedPin>> _closedPinsByProfile = [];

        /// <summary>
        /// Close order of the undo steps this run recorded, per tab group
        /// (undo and redo side), so undo can tell whether a closed pin or the
        /// group's last regular close came last. Steps saved by an earlier run
        /// have no entry and count as older than any closed pin.
        /// </summary>
        private static readonly Dictionary<long, List<long>> _undoStepOrder = [];
        private static readonly Dictionary<long, List<long>> _redoStepOrder = [];

        /// <summary>
        /// Tabs that were nested under a closed one, by its place in the close
        /// order, so undo can put them back under it.
        /// </summary>
        private static readonly Dictionary<long, long[]> _closedTabChildren = [];
        private static long _closeOrder;

        private static List<long> StepOrder(Dictionary<long, List<long>> map, long groupId)
        {
            if (!map.TryGetValue(groupId, out List<long>? list))
            {
                list = [];
                map[groupId] = list;
            }
            return list;
        }

        /// <summary>
        /// Notifies open windows (sender, profile ID, tab) that a tab was reset
        /// to the Start Page by a preserve-tree close.
        /// </summary>
        private static event Action<MainWindowViewModel, long, BrowserTab>? SharedTabResetToStartPage;

        /// <summary>
        /// Raised for each of this window's tabs reset to the Start Page (here
        /// or in another window). The View parks the tab's native view and
        /// shows the Start Page if the tab is the active one.
        /// </summary>
        public event Action<BrowserTab>? TabResetToStartPage;

        /// <summary>
        /// Suppresses OnSharedSavedGroupsChanged during bulk loading.
        /// </summary>
        private bool _suppressSharedSync;

        /// <summary>
        /// Returns the shared saved groups collection for a given profile,
        /// creating it on first access.
        /// </summary>
        private static ObservableCollection<TabGroup> SharedSavedGroups(long profileId)
        {
            if (!_sharedSavedGroupsByProfile.TryGetValue(profileId, out ObservableCollection<TabGroup>? groups))
            {
                groups = [];
                _sharedSavedGroupsByProfile[profileId] = groups;
            }
            return groups;
        }

        /// <summary>
        /// Per-instance accessor for the current profile's shared saved groups.
        /// </summary>
        private ObservableCollection<TabGroup> SharedSavedGroupsForProfile => SharedSavedGroups(_profileId);

        /// <summary>
        /// Resets shared state between unit tests.
        /// </summary>
        internal static void ResetSharedState()
        {
            _sharedSavedGroupsByProfile.Clear();
            SharedPinnedTabDeleted = null;
            SharedPinnedTabRestored = null;
            _closedPinsByProfile.Clear();
            _undoStepOrder.Clear();
            _redoStepOrder.Clear();
            _closedTabChildren.Clear();
            _doneTabIdsByProfile.Clear();
            SharedTabResetToStartPage = null;
            SharedTabMarkedDone = null;
            BrowserTab.ResetUnpinnedSubscribers();
        }

        /// <summary>
        /// Per-window BrowserTabViewModel wrappers, keyed by model.
        /// Each window has its own NativeWebView (WebKit HWND) per tab.
        /// </summary>
        private readonly Dictionary<BrowserTab, BrowserTabViewModel> _tabViewModels = [];

        private readonly long _profileId;

        /// <summary>
        /// Factory for creating NativeWebView instances. Set by the View,
        /// which captures window-specific context (parent HWND, event wiring).
        /// </summary>
        public Func<BrowserTab, NativeWebView>? WebViewFactory { get; set; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TopTabsVisibility))]
        public partial TabLayout TabLayout { get; set; } = TabLayout.vertical;

        partial void OnTabLayoutChanged(TabLayout value) =>
            OrionBackend.SetIntSetting(ActiveProfileId, "settings::tabs::tab_layout", "settings::tabs",
                "tab_layout", (int)value, (int)TabLayout.vertical);

        /// <summary>
        /// The layout for a saved tab_layout value. There are two: the sidebar
        /// (vertical) and Top tabs (standard). Profiles saved with the former
        /// compact layout, tabs squeezed into the title bar, get Top tabs.
        /// </summary>
        public static TabLayout TabLayoutFromSetting(int value) =>
            value == (int)TabLayout.vertical ? TabLayout.vertical : TabLayout.standard;

        /// <summary>
        /// Whether Top tabs shows the favourites (the bookmarks bar's sites)
        /// next to the tabs. The sidebar always shows them.
        /// </summary>
        [ObservableProperty]
        public partial bool ShowTopFavorites { get; set; }

        partial void OnShowTopFavoritesChanged(bool value) =>
            OrionBackend.SetBoolSetting(ActiveProfileId, "settings::appearance::show_top_tabs_favorites", "settings::appearance",
                "show_top_tabs_favorites", value, true);

        /// <summary>
        /// Whether Top tabs has a bookmarks bar under its toolbar. Off by
        /// default: the favourites next to the tabs already show the bar's
        /// sites. Not the core's show_bookmarks_bar, which earlier versions
        /// saved as on for everyone at startup.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(BookmarksBarVisibility))]
        public partial bool ShowBookmarksBar { get; set; }

        partial void OnShowBookmarksBarChanged(bool value) =>
            OrionBackend.SetBoolSetting(ActiveProfileId, "settings::appearance::show_top_tabs_bookmarks_bar", "settings::appearance",
                "show_top_tabs_bookmarks_bar", value, false);

        /// <summary>The bar sits in the Top tabs toolbar, which hides in the sidebar layout and in full screen.</summary>
        public Visibility BookmarksBarVisibility => ShowBookmarksBar ? Visibility.Visible : Visibility.Collapsed;

        public Profile ActiveProfile
        {
            get;
            internal set
            {
                if (SetProperty(ref field, value))
                {
                    OnPropertyChanged(nameof(ActiveProfileName));
                }
            }
        }

        public string ActiveProfileName => ActiveProfile.Name;

        public long ActiveProfileId => ActiveProfile.Id;

        /// <summary>
        /// Reloads the active profile from the backend (e.g. after name/icon change in settings).
        /// </summary>
        public void RefreshActiveProfile()
        {
            long id = ActiveProfile.Id;
            List<Profile> profiles = OrionBackend.GetProfiles();
            // One profile per process: fall back to the process's own profile,
            // then the registry default.
            ActiveProfile = profiles.FirstOrDefault(p => p.Id == id)
                ?? profiles.FirstOrDefault(p => p.Id == OrionBackend.GetCurrentProfileId())
                ?? profiles.First(p => p.IsDefault);
        }

        [ObservableProperty]
        public partial bool ShowSidebar { get; set; }

        private bool _suppressSidebarPersist;

        partial void OnShowSidebarChanged(bool value)
        {
            if (_suppressSidebarPersist)
                return;
            OrionBackend.SetBoolSetting(ActiveProfileId, "settings::appearance::show_sidebar", "settings::appearance",
                "show_sidebar", value, false);
        }

        /// <summary>
        /// Sets ShowSidebar without persisting the setting (fullscreen auto-hide/restore).
        /// The TwoWay pane bindings write the same value back, which the generated
        /// setter's equality check drops, so no persist can slip through.
        /// </summary>
        public void SetShowSidebarTransient(bool value)
        {
            _suppressSidebarPersist = true;
            try { ShowSidebar = value; }
            finally { _suppressSidebarPersist = false; }
        }

        /// <summary>
        /// True while window fullscreen hides the top chrome (title bar, toolbar).
        /// Set by the View's fullscreen controller; never persisted.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TitleBarVisibility))]
        [NotifyPropertyChangedFor(nameof(TopTabsVisibility))]
        public partial bool IsChromeHiddenForFullscreen { get; set; }

        public Visibility TitleBarVisibility =>
            IsChromeHiddenForFullscreen ? Visibility.Collapsed : Visibility.Visible;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SidebarTabsModeVisibility))]
        [NotifyPropertyChangedFor(nameof(SidebarTabGroupsVisibility))]
        [NotifyPropertyChangedFor(nameof(SidebarBookmarksVisibility))]
        [NotifyPropertyChangedFor(nameof(SidebarReadingListVisibility))]
        [NotifyPropertyChangedFor(nameof(SidebarHeaderText))]
        public partial SidebarPage SelectedSidebarPage { get; set; } = SidebarPage.windows;

        partial void OnSelectedSidebarPageChanged(SidebarPage value) =>
            OrionBackend.SetIntSetting(ActiveProfileId, "settings::appearance::sidebar_page", "settings::appearance",
                "sidebar_page", (int)value, (int)SidebarPage.windows);

        public bool IsPrivate { get; }

        public MainWindowViewModel(Profile profile,
            List<OrionBackend.PersistedTabGroup>? persistedGroups = null,
            bool isPrivate = false)
        {
            ActiveProfile = profile;
            _profileId = profile.Id;
            IsPrivate = isPrivate;
            TabGroups = [];
            TabGroups.CollectionChanged += OnTabGroupViewModelsCollectionChanged;

            if (isPrivate)
            {
                // Private windows are strictly in-memory: never persist the
                // window, its tabs, or its history, and never load saved groups
                // or pinned tabs into it.
                _ = CreateTabGroupFromDb(tabGroupId: 0, name: "Private");
                _ = CreateNewTab(ResolveNewWindowUrl());
            }
            else if (persistedGroups != null && persistedGroups.Count > 0)
            {
                RestoreTabGroups(persistedGroups);
            }
            else
            {
                // First run or no persisted state — create an unsaved window group + tab
                long id = OrionBackend.CreateTabGroupEntry(_profileId,
                    isTabGroup: true, hasUiWindow: true);
                _ = CreateTabGroupFromDb(id);
                RestorePinnedTabs();
                _ = CreateNewTab(ResolveNewWindowUrl());
            }

            if (!isPrivate)
            {
                // Saved tab groups are shared across all windows for a profile.
                // Load any that weren't already included in the persisted set.
                LoadSavedTabGroups();

                // React when other windows add/remove shared saved groups or delete shared pins.
                SharedSavedGroupsForProfile.CollectionChanged += OnSharedSavedGroupsChanged;
                SharedPinnedTabDeleted += OnSharedPinnedTabDeleted;
                SharedPinnedTabRestored += OnSharedPinnedTabRestored;
                SharedTabResetToStartPage += OnSharedTabResetToStartPage;
                SharedTabMarkedDone += OnSharedTabMarkedDone;
                BrowserTab.Unpinned += OnTabUnpinned;
            }
        }

        /// <summary>
        /// Resets a tab to the Start Page (preserve-tree close) and saves the
        /// reset. Every window showing the tab follows: a saved group's tab is
        /// one model shared by all windows, and a pinned tab has a copy with
        /// the same ID in each of them. Each window owns its own native view,
        /// which must leave the old page, or that page's title and URL
        /// callbacks would overwrite the reset.
        /// </summary>
        /// <returns>False if the reset could not be saved; the tab is then left as it was.</returns>
        public bool ResetTabToStartPage(BrowserTab target)
        {
            string url = BrowserTab.StartPageUrl;
            string title = InternalPageTitle(url) ?? "New tab";
            // The model URL is not saved on change; persist it (active or
            // not) so the tab reopens on the Start Page after a restart. Save
            // first: a reset that storage doesn't hold would come back as the
            // old page on the next launch.
            if (target.Id != 0 && !OrionBackend.UpdateTabUriAndName(target.Id, url, title))
            {
                LogError($"Saving the Start Page reset of tab {target.Id} failed; tab left as it was");
                return false;
            }

            target.Url = url;
            target.Title = title;
            ApplyStartPageReset(target);
            if (!IsPrivate)
                SharedTabResetToStartPage?.Invoke(this, _profileId, target);
            return true;
        }

        private void OnSharedTabResetToStartPage(MainWindowViewModel sender, long profileId, BrowserTab target)
        {
            if (sender != this && profileId == _profileId)
                ApplyStartPageReset(target);
        }

        private void ApplyStartPageReset(BrowserTab target)
        {
            bool sharedPin = target.IsPinned && target.Id != 0;
            BrowserTab[] matches = [.. TabGroups
                .SelectMany(g => g.Model.FlattenedTabs)
                .Where(t => t == target || (sharedPin && t.IsPinned && t.Id == target.Id))
                .Distinct()];
            foreach (BrowserTab tab in matches)
            {
                tab.Url = target.Url;
                tab.Title = target.Title;
                TabResetToStartPage?.Invoke(tab);
            }
        }

        /// <summary>
        /// A copy of a shared pinned tab was unpinned (in this or another
        /// window): its saved row now belongs to that copy's group, so the
        /// remaining pinned copies are stale. Removing them keeps a stale copy
        /// from later deleting the row ("Close Pinned Tab") behind the back of
        /// the window that unpinned it. The unpinned copy itself is unaffected:
        /// reconciliation only touches copies that are still pinned. Unsaved
        /// tabs (Id 0, e.g. in private windows) have no shared row.
        /// </summary>
        private void OnTabUnpinned(BrowserTab tab)
        {
            if (tab.Id != 0)
                OnSharedPinnedTabDeleted(_profileId, tab.Id);
        }

        private void OnSharedPinnedTabDeleted(long profileId, long deletedTabId)
        {
            if (profileId != _profileId)
                return;

            bool returnToLastActive = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::return_to_last_active_tab_when_closing_current_tab", "settings::tabs",
                "return_to_last_active_tab_when_closing_current_tab", true);

            foreach (TabGroupViewModel groupVm in TabGroups.ToList())
            {
                BrowserTab[] matches = groupVm.Model.FlattenedTabs
                    .Where(t => t.IsPinned && t.Id == deletedTabId)
                    .ToArray();
                foreach (BrowserTab copy in matches)
                {
                    if (copy.Children.Count > 0)
                    {
                        BrowserTab firstChild = copy.Children[0];
                        groupVm.Model.RemoveTabConvertFirstChild(copy);
                        if (groupVm.ActiveTab == copy)
                            groupVm.ActiveTab = firstChild;
                    }
                    else
                    {
                        groupVm.RemoveTab(copy, returnToLastActive);
                    }
                    DisposeTabViewModel(copy);
                }

                // A saved group's model is shared by every window, so the
                // initiating window may already have removed the tab from it:
                // this window then finds no copy, but its own selection can
                // still point at the removed tab.
                bool staleSelection = groupVm.ActiveTab is { } selected
                    && selected.IsPinned && selected.Id == deletedTabId
                    && !groupVm.Model.TabExists(selected);
                if (matches.Length == 0 && !staleSelection)
                    continue;

                // RemoveTab picks a replacement only when one exists, so the
                // selection can still point at the removed copy.
                if (groupVm.ActiveTab is not { } active || !groupVm.Model.TabExists(active))
                    groupVm.ActiveTab = groupVm.Model.FirstOpenTab;

                // Never leave the shown space without tabs: the initiating
                // window's last-tab policy (close the window) does not apply
                // to a peer that lost a tab it did not close. The replacement
                // is a new tab in an existing window, so it follows the
                // new-tab page setting.
                if (groupVm.ActiveTab == null && groupVm == ActiveGroup)
                    _ = CreateNewTab(ResolveNewTabUrl());
            }

            // Likewise, this window's native views for a tab already gone from
            // a shared model: dispose every one no group of this window holds.
            BrowserTab[] orphaned = [.. _tabViewModels.Keys
                .Where(t => t.IsPinned && t.Id == deletedTabId
                    && !TabGroups.Any(g => g.Model.TabExists(t)))];
            foreach (BrowserTab tab in orphaned)
                DisposeTabViewModel(tab);
        }

        private void RestoreTabGroups(List<OrionBackend.PersistedTabGroup> groups)
        {
            foreach (OrionBackend.PersistedTabGroup g in groups)
                _ = RestoreSingleGroup(g);

            RestorePinnedTabs();

            // Ensure at least one group with one tab
            if (TabGroups.Count == 0)
            {
                long id = OrionBackend.CreateTabGroupEntry(_profileId,
                    isTabGroup: true, hasUiWindow: true);
                _ = CreateTabGroupFromDb(id);
                _ = CreateNewTab(ResolveNewWindowUrl());
            }
            else if (ActiveGroup != null && !ActiveGroup.Model.FlattenedTabs.Any())
            {
                _ = CreateNewTab(ResolveNewWindowUrl());
            }
        }

        private void RestorePinnedTabs()
        {
            long pinnedWindowId = OrionBackend.GetSharedPinnedTabsWindowId(_profileId);
            if (pinnedWindowId == 0) return;

            List<OrionBackend.PersistedTab> pinnedTabs = OrionBackend.GetTabs(pinnedWindowId);
            if (pinnedTabs.Count == 0) return;

            bool autoActivate = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::auto_activate_pinned_tabs_on_loading", "settings::tabs", "auto_activate_pinned_tabs_on_loading", false);

            foreach (TabGroupViewModel groupVm in TabGroups)
            {
                TabGroup group = groupVm.Model;
                int insertIndex = 0;
                foreach (OrionBackend.PersistedTab t in pinnedTabs)
                {
                    var tab = new BrowserTab
                    {
                        Id = t.Id,
                        Title = t.Name,
                        Url = t.Uri.Length > 0 ? t.Uri : "about:blank",
                        IsPinned = true,
                        GroupId = group.Id,
                        IsHibernated = !autoActivate,
                    };
                    group.Tabs.Insert(insertIndex++, tab);
                    _ = LoadCachedFaviconAsync(tab);
                }
                group.NotifyTreeChanged();
            }
        }

        private TabGroupViewModel RestoreSingleGroup(OrionBackend.PersistedTabGroup g)
        {
            bool isSaved = !g.IsTabGroup;

            // Saved groups share the same model across windows
            if (isSaved)
            {
                TabGroup? shared = SharedSavedGroupsForProfile.FirstOrDefault(g2 => g2.Id == g.Id);
                if (shared != null)
                {
                    var vm = new TabGroupViewModel(shared);
                    TabGroups.Add(vm);

                    // Restore per-window active tab
                    if (g.SelectedTabId != 0)
                    {
                        BrowserTab? selected = shared.FlattenedTabs
                            .FirstOrDefault(t => t.Id == g.SelectedTabId && !t.IsDone);
                        vm.ActiveTab = selected ?? shared.FirstOpenTab;
                    }
                    else
                    {
                        vm.ActiveTab = shared.FirstOpenTab;
                    }

                    return vm;
                }
            }

            // New model — build from DB
            TabGroupViewModel newVm = CreateTabGroupFromDb(g.Id, g.Name, isSaved, g.KeyboardShortcut);
            TabGroup group = newVm.Model;

            List<OrionBackend.PersistedTab> tabs = OrionBackend.GetTabs(g.Id);
            // Build flat tab list first, then reconstruct tree
            var tabMap = new Dictionary<long, BrowserTab>();
            foreach (OrionBackend.PersistedTab t in tabs)
            {
                var tab = new BrowserTab
                {
                    Id = t.Id,
                    Title = t.Name,
                    Url = t.Uri.Length > 0 ? t.Uri : "about:blank",
                    IsPinned = t.IsPinned,
                    GroupId = g.Id,
                    IsCollapsed = t.IsCollapsed,
                    IsDone = !t.IsPinned && DoneTabIds.Contains(t.Id),
                    IsHibernated = true, // Don't load WebKit until activated
                };
                tabMap[t.Id] = tab;
            }

            // Reconstruct parent-child tree (core returns tabs pre-sorted)
            foreach (OrionBackend.PersistedTab t in tabs)
            {
                BrowserTab tab = tabMap[t.Id];
                if (t.ParentTabId != 0 && tabMap.TryGetValue(t.ParentTabId, out BrowserTab? parent))
                    parent.Children.Add(tab);
                else
                    group.Tabs.Add(tab);
            }
            group.NotifyTreeChanged();

            // Restore selected tab
            newVm.ActiveTab = tabMap.GetValueOrDefault(g.SelectedTabId) is { IsDone: false } selectedTab
                ? selectedTab
                : group.FirstOpenTab;

            foreach (BrowserTab tab in tabMap.Values)
                _ = LoadCachedFaviconAsync(tab);

            return newVm;
        }

        /// <summary>
        /// Loads saved tab groups into this window. On first call, populates the
        /// shared collection from the DB. Subsequent windows reuse the shared models.
        /// </summary>
        private void LoadSavedTabGroups()
        {
            _suppressSharedSync = true;
            try
            {
                // Populate shared collection from DB for any saved groups not yet loaded
                var sharedIds = new HashSet<long>(SharedSavedGroupsForProfile.Select(g => g.Id));
                var dbSaved = OrionBackend.GetTabGroups(_profileId)
                    .Where(g => !g.IsTabGroup && !sharedIds.Contains(g.Id))
                    .ToList();
                foreach (OrionBackend.PersistedTabGroup g in dbSaved)
                    _ = RestoreSingleGroup(g);

                // Wrap any shared groups not yet in this window
                var loadedIds = new HashSet<long>(TabGroups.Select(vm => vm.Model.Id));
                TabGroupViewModel? previousActive = ActiveGroup;

                foreach (TabGroup shared in SharedSavedGroupsForProfile)
                {
                    if (!loadedIds.Contains(shared.Id))
                        _ = WrapSharedGroup(shared);
                }

                if (previousActive != null)
                    ActiveGroup = previousActive;
            }
            finally
            {
                _suppressSharedSync = false;
            }
        }

        /// <summary>
        /// Creates a per-window VM wrapper for a shared saved group model.
        /// </summary>
        private TabGroupViewModel WrapSharedGroup(TabGroup shared)
        {
            var vm = new TabGroupViewModel(shared);
            TabGroups.Add(vm);
            vm.ActiveTab = shared.FirstOpenTab;
            return vm;
        }

        private void OnSharedSavedGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_suppressSharedSync)
                return;

            if (e.NewItems != null)
            {
                foreach (TabGroup group in e.NewItems)
                {
                    // Skip if this window already has a VM for this group
                    // (the window that created the group already added it)
                    if (FindViewModel(group) != null)
                        continue;

                    TabGroupViewModel? previousActive = ActiveGroup;
                    _ = WrapSharedGroup(group);
                    if (previousActive != null)
                        ActiveGroup = previousActive;
                }
            }
            if (e.OldItems != null)
            {
                foreach (TabGroup group in e.OldItems)
                {
                    TabGroupViewModel? vm = FindViewModel(group);
                    if (vm == null)
                        continue;

                    _ = TabGroups.Remove(vm);
                    if (TabGroups.Count == 0)
                    {
                        // Another window deleted the only space this one had
                        // left: a window always keeps one, so start a new one.
                        long id = OrionBackend.CreateTabGroupEntry(_profileId,
                            isTabGroup: true, hasUiWindow: true);
                        _ = CreateTabGroupFromDb(id);
                        RestorePinnedTabs();
                        _ = CreateNewTab(ResolveNewTabUrl());
                    }
                    else if (ActiveGroup == vm)
                    {
                        ActiveGroup = TabGroups.FirstOrDefault();
                    }
                }
            }
        }

        /// <summary>
        /// Creates a TabGroup backed by an existing DB ID, wraps it in a ViewModel.
        /// </summary>
        private TabGroupViewModel CreateTabGroupFromDb(long tabGroupId, string name = "",
            bool isSaved = false, string keyboardShortcut = "")
        {
            TabGroup group = new()
            {
                Id = tabGroupId,
                Name = name,
                IsSaved = isSaved,
                Order = TabGroups.Count,
                KeyboardShortcut = keyboardShortcut,
            };
            var vm = new TabGroupViewModel(group);
            TabGroups.Add(vm);
            SelectTabGroup(group);
            return vm;
        }

        /// <summary>
        /// All tab groups.
        /// </summary>
        public ObservableCollection<TabGroupViewModel> TabGroups { get; }

        /// <summary>
        /// The single unsaved (unnamed) tab group model, if any. Per-window.
        /// </summary>
        [ObservableProperty]
        public partial TabGroup? UnsavedTabGroup { get; private set; }

        /// <summary>
        /// Saved tab groups shared across all windows. A private window gets
        /// its own empty list: switching to, or duplicating, a profile-wide
        /// group from it would mix private tabs into regular windows.
        /// </summary>
        public ObservableCollection<TabGroup> SavedTabGroups => IsPrivate ? _privateSavedGroups : SharedSavedGroupsForProfile;

        private readonly ObservableCollection<TabGroup> _privateSavedGroups = [];

        /// <summary>
        /// Finds the ViewModel wrapper for a given TabGroup model.
        /// </summary>
        private TabGroupViewModel? FindViewModel(TabGroup group) => TabGroups.FirstOrDefault(vm => vm.Model == group);

        /// <summary>
        /// Gets or creates a per-window BrowserTabViewModel for the given tab.
        /// </summary>
        public BrowserTabViewModel GetOrCreateTabViewModel(BrowserTab tab)
        {
            if (!_tabViewModels.TryGetValue(tab, out BrowserTabViewModel? vm))
            {
                vm = new BrowserTabViewModel(tab);
                _tabViewModels[tab] = vm;
            }
            return vm;
        }

        /// <summary>
        /// Finds the per-window BrowserTabViewModel for a tab, if it exists.
        /// </summary>
        public BrowserTabViewModel? FindTabViewModel(BrowserTab tab) => _tabViewModels.GetValueOrDefault(tab);

        /// <summary>
        /// Disposes the tab's per-window native view but keeps its view model,
        /// so the next load creates a fresh view.
        /// </summary>
        public void RetireTabView(BrowserTab tab)
        {
            if (_tabViewModels.TryGetValue(tab, out BrowserTabViewModel? vm) && vm.NativeWebView != null)
            {
                vm.NativeWebView.Dispose();
                vm.NativeWebView = null;
            }
        }

        private void DisposeTabViewModel(BrowserTab tab)
        {
            if (_tabViewModels.TryGetValue(tab, out BrowserTabViewModel? vm))
            {
                vm.NativeWebView?.Dispose();
                vm.NativeWebView = null;
                _ = _tabViewModels.Remove(tab);
            }
        }

        /// <summary>
        /// Currently active/selected tab group.
        /// </summary>
        public TabGroupViewModel? ActiveGroup
        {
            get;
            private set
            {
                TabGroupViewModel? oldGroup = field;
                if (SetProperty(ref field, value))
                {
                    if (oldGroup != null)
                    {
                        oldGroup.IsSelected = false;
                        oldGroup.PropertyChanged -= OnActiveGroupPropertyChanged;
                    }
                    if (value != null)
                    {
                        value.IsSelected = true;
                        value.PropertyChanged += OnActiveGroupPropertyChanged;
                        ReviveActiveTab();
                    }
                    OnPropertyChanged(nameof(SidebarHeaderText));
                    OnPropertyChanged(nameof(ActiveTab));
                    OnPropertyChanged(nameof(ActiveTabViewModel));
                }
            }
        }

        /// <summary>
        /// The active tab in the active group.
        /// Changes are forwarded from TabGroupViewModel.ActiveTab via PropertyChanged.
        /// </summary>
        public BrowserTab? ActiveTab => ActiveGroup?.ActiveTab;

        /// <summary>
        /// Per-window ViewModel for the active tab, holding NativeWebView and commands.
        /// </summary>
        public BrowserTabViewModel? ActiveTabViewModel =>
            ActiveGroup?.ActiveTab is { } tab ? GetOrCreateTabViewModel(tab) : null;

        [ObservableProperty]
        public partial bool ShowNestedVerticalTabs { get; set; } = true;

        [ObservableProperty]
        public partial bool ShowFaviconsInTabs { get; set; } = true;

        partial void OnShowFaviconsInTabsChanged(bool value)
        {
            BrowserTab.GlobalShowFavicons = value;
            foreach (BrowserTab tab in ActiveGroup?.Model.FlattenedTabs ?? [])
                tab.NotifyFaviconVisibilityChanged();
        }

        [ObservableProperty]
        public partial bool ShowWebsiteTitlesInTabs { get; set; } = true;

        partial void OnShowWebsiteTitlesInTabsChanged(bool value)
        {
            BrowserTab.GlobalShowTitles = value;
            foreach (BrowserTab tab in ActiveGroup?.Model.FlattenedTabs ?? [])
                tab.NotifyTitleVisibilityChanged();
        }

        /// <summary>Visibility for the tab strip and toolbar of the Top tabs layout.</summary>
        public Visibility TopTabsVisibility =>
            TabLayout != TabLayout.vertical && !IsChromeHiddenForFullscreen ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Visibility for the tabs panel in the sidebar.
        /// </summary>
        public Visibility SidebarTabsModeVisibility =>
            SelectedSidebarPage == SidebarPage.tabs ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Visibility for the tab groups panel in the sidebar.
        /// </summary>
        public Visibility SidebarTabGroupsVisibility =>
            SelectedSidebarPage == SidebarPage.windows ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Visibility for the bookmarks panel in the sidebar.
        /// </summary>
        public Visibility SidebarBookmarksVisibility =>
            SelectedSidebarPage == SidebarPage.bookmarks ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Visibility for the reading list panel in the sidebar.
        /// </summary>
        public Visibility SidebarReadingListVisibility =>
            SelectedSidebarPage == SidebarPage.reading_list ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Header text for the sidebar, changes based on mode.
        /// </summary>
        public string SidebarHeaderText => SelectedSidebarPage == SidebarPage.tabs
            ? ActiveGroup?.Model.DisplayName ?? string.Empty
            : SelectedSidebarPage.DisplayName();


        /// <summary>Raised when persisting a group's custom color or emoji fails.</summary>
        public event Action<string>? SpaceStylePersistenceFailed;

        /// <summary>Raised when the database could not create a saved space.</summary>
        public event Action<string>? GroupSaveFailed;

        /// <summary>
        /// Saves the unsaved tab group: creates a new saved group, moves all tabs
        /// into it, and leaves the unsaved group with a fresh new tab.
        /// </summary>
        /// <param name="name">Name for the new saved group.</param>
        /// <returns>
        /// The ViewModel for the newly saved group, or null when the database
        /// could not create it (the tabs stay in the unsaved group).
        /// </returns>
        public TabGroupViewModel? SaveUnsavedGroup(string name)
        {
            // A private window's group stays in memory: saving would publish
            // its live private tabs to every regular window of the profile.
            if (IsPrivate)
            {
                TabGroupViewModel? privateVm = UnsavedTabGroup != null ? FindViewModel(UnsavedTabGroup) : ActiveGroup;
                if (privateVm != null)
                {
                    privateVm.Model.Name = name;
                    return privateVm;
                }
                return CreateTabGroup();
            }

            if (UnsavedTabGroup == null)
                return CreateTabGroup();

            TabGroup unsaved = UnsavedTabGroup;
            TabGroupViewModel? unsavedVm = FindViewModel(unsaved);
            BrowserTab? previousActive = unsavedVm?.ActiveTab;

            // Create a new saved group in DB
            long newId = OrionBackend.CreateTabGroupEntry(_profileId,
                isTabGroup: false, hasUiWindow: true);
            if (newId == 0)
            {
                // Nothing was saved: leave the tabs where they are.
                OrionBackend.LogWarning("SaveUnsavedGroup: creating the saved group failed");
                GroupSaveFailed?.Invoke("Your space could not be saved. Its tabs are still open.");
                return null;
            }
            OrionBackend.UpdateTabGroupName(newId, name);

            var savedGroup = new TabGroup
            {
                Id = newId,
                Name = name,
                IsSaved = true,
                Order = TabGroups.Count,
            };
            var savedVm = new TabGroupViewModel(savedGroup);

            // Move all root tabs (children follow their parents) from unsaved to saved
            BrowserTab[] rootTabs = [.. unsaved.Tabs];
            unsaved.Tabs.Clear();
            foreach (BrowserTab tab in rootTabs)
                savedGroup.Tabs.Add(tab);

            // Update DB group ID for all tabs (including nested children)
            foreach (BrowserTab tab in savedGroup.FlattenedTabs)
            {
                tab.GroupId = newId;
                if (tab.Id != 0)
                    OrionBackend.UpdateTabGroupId(tab.Id, newId);
            }

            unsaved.NotifyTreeChanged();
            savedGroup.NotifyTreeChanged();

            // Restore active tab on the saved group
            savedVm.ActiveTab = previousActive ?? savedGroup.FlattenedTabs.FirstOrDefault();

            // Preserve any custom space color/emoji assigned while unsaved
            bool stylesPersisted = SpaceColors.CopyOverrides(unsaved.Id, newId);

            // Add to TabGroups (triggers shared group sync)
            TabGroups.Add(savedVm);

            // Create a fresh tab in the unsaved group
            ActiveGroup = unsavedVm;
            _ = CreateNewTab();

            // Switch to the saved group
            ActiveGroup = savedVm;

            // Report a failed style write only once the conversion is complete,
            // so a subscriber that throws cannot leave the tabs half-moved.
            if (!stylesPersisted)
            {
                OrionBackend.LogWarning($"SaveUnsavedGroup: could not persist custom style overrides for group {newId}");
                SpaceStylePersistenceFailed?.Invoke(
                    "Your space was saved, but its custom color or icon could not be written to disk.");
            }

            return savedVm;
        }

        /// <summary>
        /// Duplicates a saved tab group: creates a new saved group with copies of all tabs.
        /// </summary>
        /// <param name="source">The group to duplicate.</param>
        /// <returns>The ViewModel for the new duplicated group.</returns>
        public TabGroupViewModel? DuplicateTabGroup(TabGroup source)
        {
            // The copy is a persisted group shared with regular windows.
            if (IsPrivate)
            {
                OrionBackend.LogDebug("DuplicateTabGroup: not available in a private window");
                return null;
            }

            string name = $"{source.Name} Copy";
            long newId = OrionBackend.CreateTabGroupEntry(_profileId,
                isTabGroup: false, hasUiWindow: true);
            OrionBackend.UpdateTabGroupName(newId, name);

            var dupGroup = new TabGroup
            {
                Id = newId,
                Name = name,
                IsSaved = true,
                Order = TabGroups.Count,
            };
            var dupVm = new TabGroupViewModel(dupGroup);

            // Deep-copy the tab tree
            foreach (BrowserTab rootTab in source.Tabs)
                dupGroup.Tabs.Add(CopyTabTree(rootTab, newId));

            dupGroup.NotifyTreeChanged();
            dupVm.ActiveTab = dupGroup.FlattenedTabs.FirstOrDefault();

            TabGroups.Add(dupVm);
            ActiveGroup = dupVm;

            return dupVm;
        }

        /// <summary>
        /// Recursively copies a tab and its children, creating new DB entries.
        /// </summary>
        private BrowserTab CopyTabTree(BrowserTab source, long groupId, long parentId = 0)
        {
            long dbId = OrionBackend.CreateTab(groupId, source.Url, source.Title, source.IsPinned);
            ForgetDoneTabs(dbId);
            // Copies are created in display order, so the new row is already in
            // the right place, at the end.
            if (dbId != 0 && parentId != 0)
                OrionBackend.MoveTab(dbId, groupId, parentId, afterTabId: 0, isNested: true);
            if (dbId != 0 && source.IsCollapsed)
                OrionBackend.SetTabCollapsed(dbId, true);
            var copy = new BrowserTab
            {
                Id = dbId,
                Title = source.Title,
                Url = source.Url,
                IsPinned = source.IsPinned,
                IsCollapsed = source.IsCollapsed,
                GroupId = groupId,
                IsHibernated = true,
                FaviconImage = source.FaviconImage,
            };
            foreach (BrowserTab child in source.Children)
                copy.Children.Add(CopyTabTree(child, groupId, dbId));
            return copy;
        }

        /// <summary>
        /// Creates a new tab group.
        /// </summary>
        /// <returns>The newly created tab group.</returns>
        public TabGroupViewModel CreateTabGroup(bool forceEmpty = false)
        {
            // New groups are saved groups shared with the profile's regular
            // windows, so a private window never creates one: it keeps its
            // single in-memory group.
            if (IsPrivate)
            {
                OrionBackend.LogDebug("CreateTabGroup: not available in a private window");
                return ActiveGroup ?? CreateTabGroupFromDb(tabGroupId: 0, name: "Private");
            }

            string name = GenerateTabGroupName();
            long id = OrionBackend.CreateTabGroupEntry(_profileId,
                isTabGroup: false, hasUiWindow: true);
            OrionBackend.UpdateTabGroupName(id, name);
            TabGroupViewModel vm = CreateTabGroupFromDb(id, name, isSaved: true);
            if (!forceEmpty)
                _ = CreateNewTab();
            return vm;
        }

        private string GenerateTabGroupName()
        {
            var existingNames = new HashSet<string>(
                TabGroups.Where(g => g.Model.IsSaved).Select(g => g.Model.Name));
            for (int i = 1; ; i++)
            {
                string name = $"Tab Group {i}";
                if (!existingNames.Contains(name))
                    return name;
            }
        }

        internal string ResolveNewTabUrl()
        {
            int setting = OrionBackend.GetIntSetting(_profileId,
                "settings::general::new_tabs_open_with", "settings::general", "new_tabs_open_with", 1);
            return ResolveOpenWithUrl(setting);
        }

        internal string ResolveNewWindowUrl()
        {
            int setting = OrionBackend.GetIntSetting(_profileId,
                "settings::general::new_windows_open_with", "settings::general", "new_windows_open_with", 1);
            return ResolveOpenWithUrl(setting);
        }

        private string ResolveOpenWithUrl(int setting) => setting switch
        {
            1 => BrowserTab.StartPageUrl,
            2 => "about:blank",
            3 => ActiveGroup?.ActiveTab?.Url ?? BrowserTab.StartPageUrl,
            4 => OrionBackend.GetStringSetting(_profileId,
                "settings::general::homepage", "settings::general", "homepage", "https://kagi.com/"),
            // 5 = notes — not yet implemented
            _ => BrowserTab.StartPageUrl,
        };

        internal static string? InternalPageTitle(string url)
        {
            if (url.StartsWith("orion://newtab")) return "New tab";
            if (url.StartsWith("orion://settings")) return "Settings";
            if (url.StartsWith("orion://downloads")) return "Downloads";
            return null;
        }

        /// <summary>
        /// Creates a new tab in the active group.
        /// </summary>
        /// <param name="url">Initial URL for the tab.</param>
        /// <param name="opener">
        /// The tab whose page opened this one. The new tab nests under it when
        /// "Show flows" is on.
        /// </param>
        /// <returns>The newly created tab, or null if no active group.</returns>
        public BrowserTab? CreateNewTab(string url = "about:blank", string? title = null,
            bool insertAfterActive = false, bool activate = true, BrowserTab? opener = null)
        {
            if (ActiveGroup == null)
                return null;

            title ??= InternalPageTitle(url);

            TabGroup group = ActiveGroup.Model;
            long dbId = IsPrivate || group.Id == 0
                ? 0
                : OrionBackend.CreateTab(group.Id, url, title ?? "", isPinned: false);
            ForgetDoneTabs(dbId);
            BrowserTab tab = new()
            {
                Id = dbId,
                Url = url,
                GroupId = group.Id
            };

            if (title != null)
                tab.Title = title;

            BrowserTab? parent = opener != null && CanNestUnder(group, opener) ? opener : null;
            BrowserTab? activeTab = insertAfterActive ? ActiveGroup.ActiveTab : null;
            if (parent != null)
            {
                // The page is about to be shown, so don't leave it folded away.
                if (activate)
                    Unfold(group, parent);
                group.AddChildTab(parent, tab);
                SaveTabPlace(group, tab);
            }
            else if (activeTab != null)
            {
                // Not opened from the active tab, so not part of its flow.
                group.InsertTabAfter(tab, ShowNestedVerticalTabs ? group.TopLevelTab(activeTab) : activeTab);
                SaveTabPlace(group, tab);
            }
            else
            {
                group.AddTab(tab);
            }
            if (activate)
                ActiveGroup.ActiveTab = tab;

            return tab;
        }

        private bool CanNestUnder(TabGroup group, BrowserTab opener) =>
            ShowNestedVerticalTabs && !opener.IsPinned && group.TabExists(opener);

        /// <summary>
        /// Saves where a tab sits in the tree (parent and order), together with
        /// everything nested under it.
        /// </summary>
        private static void SaveTabPlace(TabGroup group, BrowserTab tab)
        {
            if (tab.Id == 0 || !group.TryFindParentTab(tab, out BrowserTab? parent))
                return;
            OrionBackend.MoveTab(tab.Id, group.Id, parent?.Id ?? 0, group.NextSavedTabId(tab), isNested: true);
        }

        /// <summary>
        /// Moves a tab of the active group (dragged in the strip) to just
        /// before another one, or to the end, and saves its place.
        /// </summary>
        public void MoveTab(BrowserTab tab, BrowserTab? before)
        {
            if (ActiveGroup?.Model is not { } group || !group.MoveTabBefore(tab, before))
                return;
            if (!tab.IsPinned)
            {
                SaveTabPlace(group, tab);
            }
            else if (tab.Id != 0)
            {
                long nextPinned = group.Tabs.SkipWhile(t => t != tab).Skip(1)
                    .FirstOrDefault(t => t.IsPinned && t.Id != 0)?.Id ?? 0;
                OrionBackend.MoveTab(tab.Id, group.Id, 0, nextPinned, isNested: false);
            }
        }

        /// <summary>
        /// Folds the tabs nested under <paramref name="tab"/> away in the
        /// sidebar, or shows them again, and saves the choice.
        /// </summary>
        public void SetTabCollapsed(BrowserTab tab, bool collapsed)
        {
            if (ActiveGroup is not { } activeGroup || tab.IsCollapsed == collapsed)
                return;
            SaveCollapsed(tab, collapsed);
            activeGroup.Model.NotifyTreeChanged();
        }

        private static void SaveCollapsed(BrowserTab tab, bool collapsed)
        {
            tab.IsCollapsed = collapsed;
            if (tab.Id != 0)
                OrionBackend.SetTabCollapsed(tab.Id, collapsed);
        }

        /// <summary>Unfolds a tab and every tab it is nested under.</summary>
        private static void Unfold(TabGroup group, BrowserTab tab)
        {
            for (BrowserTab? t = tab; t != null; t = group.FindParentTab(t))
            {
                if (t.IsCollapsed)
                    SaveCollapsed(t, false);
            }
        }

        /// <summary>
        /// Switches to a specific tab.
        /// </summary>
        /// <param name="tab">The tab to switch to.</param>
        public void SwitchToTab(BrowserTab tab)
        {
            if (ActiveGroup == null)
                return;

            TabGroup group = ActiveGroup.Model;
            if (!group.TabExists(tab))
                return;

            ActiveGroup.ActiveTab = tab;
        }

        /// <summary>
        /// Switches to a tab by index.
        /// </summary>
        /// <param name="index">Index of the tab to switch to.</param>
        public void SwitchToTabByIndex(int index)
        {
            if (ActiveGroup == null || index < 0 || index >= ActiveGroup.Model.Tabs.Count)
                return;

            SwitchToTab(ActiveGroup.Model.Tabs[index]);
        }

        /// <summary>
        /// Closes a specific tab.
        /// </summary>
        /// <returns>True if the last tab was closed and the window should close.</returns>
        public bool CloseTab(BrowserTab tab) => CloseTab(tab, out _);

        /// <summary>
        /// Closes a specific tab.
        /// </summary>
        /// <param name="tab">The tab to close.</param>
        /// <param name="navigateToStartPage">Set to the tab when it should be navigated to
        /// the start page instead of closed (preserve-tab-tree behavior).</param>
        /// <returns>True if the last tab was closed and the window should close.</returns>
        public bool CloseTab(BrowserTab tab, out BrowserTab? navigateToStartPage) =>
            CloseTab(tab, out navigateToStartPage, force: false);

        public bool CloseTab(BrowserTab tab, out BrowserTab? navigateToStartPage, bool force)
        {
            navigateToStartPage = null;

            bool preventPinnedClose = tab.IsPinned && !force && OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::prevent_closing_pinned_tabs", "settings::tabs", "prevent_closing_pinned_tabs", true);
            if (ActiveGroup == null || preventPinnedClose)
            {
                return false;
            }

            TabGroup group = ActiveGroup.Model;

            // A forced close deletes the shared pinned row by ID. A command
            // captured before an unpin reconciled this copy away must not
            // delete the row the remaining tab now owns.
            if (force && tab.IsPinned && !group.FlattenedTabs.Contains(tab))
                return false;

            bool returnToLastActive = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::return_to_last_active_tab_when_closing_current_tab", "settings::tabs",
                "return_to_last_active_tab_when_closing_current_tab", true);

            int closingBehavior = tab.Children.Count > 0
                ? OrionBackend.GetIntSetting(_profileId,
                    "settings::tabs::closing_expanded_tab_behavior", "settings::tabs", "closing_expanded_tab_behavior", 0)
                : 0;

            // Preserve tab tree: navigate parent to start page instead of closing
            if (closingBehavior == 2 && !BrowserTab.IsStartPageUrl(tab.Url))
            {
                navigateToStartPage = tab;
                return false;
            }

            // A forced close of a pinned tab deletes the row every window's
            // copy shares. Delete it before touching the model and tell other
            // windows only once the core confirms: if the delete fails the
            // pin is still saved, so every copy, this one included, stays.
            bool deleteSharedPin = tab.IsPinned && force && tab.Id != 0;
            int pinIndex = deleteSharedPin ? group.Tabs.Where(t => t.IsPinned).ToList().IndexOf(tab) : -1;
            if (deleteSharedPin && !OrionBackend.DeleteTabsAndWait([tab.Id]))
            {
                LogError($"Close Pinned Tab: deleting pinned tab {tab.Id} failed; the tab stays pinned");
                return false;
            }

            // Undo puts these back under the tab. Not after "convert first
            // child", where they have a new parent by then.
            long[] childIds = closingBehavior == 1
                ? []
                : [.. tab.Children.Where(c => c.Id != 0).Select(c => c.Id)];
            BrowserTab[] adopted = [];

            // Convert first child: first child takes parent's place, siblings nest under it
            if (closingBehavior == 1)
            {
                adopted = [.. tab.Children.Skip(1)];
                BrowserTab firstChild = tab.Children[0];
                group.RemoveTabConvertFirstChild(tab);
                if (ActiveGroup.ActiveTab == tab)
                    ActiveGroup.ActiveTab = firstChild;
            }
            else
            {
                ActiveGroup.RemoveTab(tab, returnToLastActive);
            }

            if (deleteSharedPin)
            {
                // The core's undo steps can't recreate a pin, so the pin is
                // kept here and undo restores it (RestoreClosedPin).
                if (!IsPrivate)
                {
                    if (!_closedPinsByProfile.TryGetValue(_profileId, out List<ClosedPin>? pins))
                    {
                        pins = [];
                        _closedPinsByProfile[_profileId] = pins;
                    }
                    pins.Add(new ClosedPin(tab.Title, tab.Url,
                        pinIndex < 0 ? int.MaxValue : pinIndex, ++_closeOrder));
                }
                SharedPinnedTabDeleted?.Invoke(_profileId, tab.Id);
            }
            else if (tab.Id != 0 && !tab.IsPinned)
            {
                // Only a step the core saved takes a place in the close order,
                // or undo would compare a closed pin against a step that
                // doesn't exist.
                bool stepSaved = OrionBackend.CreateUndoRedoTabStep(group.Id, [tab.Id]);
                OrionBackend.DeleteTabs([tab.Id]);
                // The core moved all children up a level; nest the first one's
                // siblings under it there too.
                foreach (BrowserTab sibling in adopted)
                    SaveTabPlace(group, sibling);
                if (stepSaved)
                {
                    StepOrder(_undoStepOrder, group.Id).Add(++_closeOrder);
                    StepOrder(_redoStepOrder, group.Id).Clear();
                    if (childIds.Length > 0)
                        _closedTabChildren[_closeOrder] = childIds;
                }
            }

            // An explicit Close Pinned Tab deletes the saved pin, so it is
            // recorded too: Recently Closed can then reopen its page, even
            // after a relaunch, when undo no longer can.
            if (!IsPrivate && (!tab.IsPinned || deleteSharedPin)
                && !string.IsNullOrEmpty(tab.Url) && tab.Url != "about:blank")
                OrionBackend.CreateRecentlyClosedTab(_profileId, tab.Title, tab.Url);

            DisposeTabViewModel(tab);
            ForgetDoneTabs(tab.Id);

            bool onlyPinnedRemain = group.Tabs.Count > 0 && group.Tabs.All(t => t.IsPinned);
            bool noTabsRemain = group.Tabs.Count == 0;

            // "Close Pinned Tab" removes the pin only: it must not delete the
            // space or close the window as a last-tab close would. Keep the
            // space usable with a fresh tab if the pin was all it had.
            if (tab.IsPinned && force)
            {
                if (noTabsRemain)
                    _ = CreateNewTab();
                return false;
            }

            if (noTabsRemain || onlyPinnedRemain)
            {
                bool closeWindow = OrionBackend.GetBoolSetting(_profileId,
                    "settings::tabs::close_window_with_last_tab", "settings::tabs", "close_window_with_last_tab", true);

                bool closeWhenPinned = closeWindow && onlyPinnedRemain && OrionBackend.GetBoolSetting(_profileId,
                    "settings::tabs::close_window_with_last_tab_when_pinned_tabs_present", "settings::tabs",
                    "close_window_with_last_tab_when_pinned_tabs_present", false);

                bool shouldClose = closeWindow && (noTabsRemain || closeWhenPinned);

                if (!shouldClose)
                    return false;

                bool hasOtherUnsavedGroups = TabGroups.Any(
                    vm => vm.Model != group && !vm.Model.IsSaved);
                if (!hasOtherUnsavedGroups)
                {
                    ActiveGroup = null;
                    _ = RemoveTabGroup(group);
                    return true;
                }

                _ = RemoveTabGroup(group);
            }

            return false;
        }

        /// <summary>
        /// Duplicates a tab by creating a new tab with the same URL and title.
        /// </summary>
        public BrowserTab? DuplicateTab(BrowserTab tab) => CreateNewTab(tab.Url, tab.Title);

        /// <summary>
        /// Maps a modifier-clicked bookmark activation to its open disposition,
        /// following Windows link-gesture conventions: Ctrl+Shift = foreground tab,
        /// Ctrl = background tab, Shift = window. Null for an unmodified activation.
        /// </summary>
        public static OrionBackend.OpenDisposition? BookmarkGestureDisposition(VirtualKeyModifiers modifiers)
        {
            bool ctrl = modifiers.HasFlag(VirtualKeyModifiers.Control);
            bool shift = modifiers.HasFlag(VirtualKeyModifiers.Shift);

            if (ctrl && shift)
                return OrionBackend.OpenDisposition.NewForegroundTab;
            if (ctrl)
                return OrionBackend.OpenDisposition.NewBackgroundTab;
            if (shift)
                return OrionBackend.OpenDisposition.NewWindow;
            return null;
        }

        /// <summary>
        /// True when activating a bookmark should open a new tab instead of
        /// navigating the current one: the active tab is pinned (a bookmark never
        /// navigates a pinned tab away), or
        /// settings::browsing::open_bookmarks_in_new_tabs is on and the active tab
        /// isn't an empty new tab (which is reused instead).
        /// </summary>
        public bool ShouldOpenBookmarkInNewTab()
        {
            if (ActiveTab is not { } tab)
                return false;

            if (tab.IsPinned)
                return true;

            return OrionBackend.GetBoolSetting(_profileId,
                    "settings::browsing::open_bookmarks_in_new_tabs", "settings::browsing",
                    "open_bookmarks_in_new_tabs", false)
                && !BrowserTab.IsNewTabUrl(tab.Url);
        }

        /// <summary>
        /// Closes all tabs in the active group except the specified tab.
        /// </summary>
        public void CloseOtherTabs(BrowserTab tab)
        {
            if (ActiveGroup == null)
                return;

            bool protectPinned = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::prevent_closing_pinned_tabs", "settings::tabs", "prevent_closing_pinned_tabs", true);

            TabGroup group = ActiveGroup.Model;
            BrowserTab[] toClose = [.. group.FlattenedTabs.Where(t => t != tab && !(protectPinned && t.IsPinned))];
            long[] dbIds = [.. toClose.Where(t => t.Id != 0).Select(t => t.Id)];
            foreach (BrowserTab t in toClose)
            {
                group.RemoveTab(t);
                // Dispose, not just forget: an undisposed private view keeps
                // the private session (cookies, storage) alive for the next
                // private window.
                DisposeTabViewModel(t);
            }
            if (dbIds.Length > 0)
                OrionBackend.DeleteTabs(dbIds);
            ForgetDoneTabs(dbIds);

            ActiveGroup.ActiveTab = tab;
        }

        /// <summary>
        /// Closes all tabs listed after the specified one.
        /// </summary>
        /// <param name="tab">The tab to start from; it stays open.</param>
        /// <param name="listed">The tabs in the order the window lists them. By default pinned ones first.</param>
        public void CloseTabsToTheRight(BrowserTab tab, BrowserTab[]? listed = null)
        {
            if (ActiveGroup == null)
                return;

            bool protectPinned = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::prevent_closing_pinned_tabs", "settings::tabs", "prevent_closing_pinned_tabs", true);

            listed ??= [.. ActiveGroup.Model.FlattenedTabs.OrderBy(t => !t.IsPinned)];
            int index = Array.IndexOf(listed, tab);
            if (index < 0)
                return;

            BrowserTab[] toClose = [.. listed.Skip(index + 1).Where(t => !(protectPinned && t.IsPinned))];
            long[] dbIds = [.. toClose.Where(t => t.Id != 0).Select(t => t.Id)];
            BrowserTab? active = ActiveGroup.ActiveTab;
            foreach (BrowserTab t in toClose)
            {
                ActiveGroup.Model.RemoveTab(t);
                DisposeTabViewModel(t);
            }
            if (dbIds.Length > 0)
                OrionBackend.DeleteTabs(dbIds);
            ForgetDoneTabs(dbIds);

            // The selected tab's view was just disposed: select the tab the
            // command was run on, which survives.
            if (active != null && toClose.Contains(active))
                ActiveGroup.ActiveTab = tab;
        }

        /// <summary>
        /// Reopens the most recently closed tab.
        /// </summary>
        public BrowserTab? ReopenClosedTab()
        {
            // Recently closed tabs are the profile's regular tabs.
            if (IsPrivate)
                return null;

            List<OrionBackend.RecentlyClosedTab> closed = OrionBackend.GetRecentlyClosedTabs(_profileId);
            if (closed.Count == 0)
                return null;

            OrionBackend.RecentlyClosedTab entry = closed[0];
            OrionBackend.DeleteRecentlyClosedTabs([entry.Id]);
            return CreateNewTab(entry.Uri, entry.Name);
        }

        /// <summary>
        /// Undoes the last tab close, restoring the tab at its original position.
        /// </summary>
        public BrowserTab? UndoCloseTab()
        {
            // A private group keeps no undo history, and falling back to the
            // profile's recently closed tabs would open a regular tab here.
            if (ActiveGroup == null || IsPrivate)
                return null;

            TabGroup group = ActiveGroup.Model;
            (bool undoAvailable, _) = OrionBackend.IsUndoRedoTabStepAvailable(group.Id);

            // A closed pin comes back first if it was closed after the
            // group's last regular close.
            List<long> undoOrder = StepOrder(_undoStepOrder, group.Id);
            long lastRegularClose = undoAvailable && undoOrder.Count > 0 ? undoOrder[^1] : 0;
            if (_closedPinsByProfile.TryGetValue(_profileId, out List<ClosedPin>? pins)
                && pins.Count > 0 && pins[^1].Order > lastRegularClose)
            {
                // A pin that can't be saved right now stays pending, but must
                // not hold up the group's own undo.
                BrowserTab? restoredPin = RestoreClosedPin(pins);
                if (restoredPin != null || !undoAvailable)
                    return restoredPin;
            }

            if (!undoAvailable)
                return ReopenClosedTab();

            HashSet<long> existingIds = [.. group.FlattenedTabs
                .Select(t => t.Id).Where(id => id != 0)];
            // A row a failed pin restore left behind belongs to that pending
            // pin: it must not come back here as a regular tab.
            if (pins != null)
                existingIds.UnionWith(pins.Where(p => p.PendingRowId != 0).Select(p => p.PendingRowId));

            // A failed undo leaves the step pending, so its place in the close
            // order stays too: the next undo still restores it before any
            // older closed pin.
            if (!OrionBackend.ChangeUndoRedoTabStep(group.Id, isUndo: true))
                return null;
            long[] childIds = [];
            if (undoOrder.Count > 0)
            {
                childIds = _closedTabChildren.GetValueOrDefault(undoOrder[^1], []);
                StepOrder(_redoStepOrder, group.Id).Add(undoOrder[^1]);
                undoOrder.RemoveAt(undoOrder.Count - 1);
            }

            List<OrionBackend.PersistedTab> dbTabs = OrionBackend.GetTabs(group.Id);
            BrowserTab? restored = null;
            foreach (OrionBackend.PersistedTab t in dbTabs)
            {
                if (existingIds.Contains(t.Id))
                    continue;

                var tab = new BrowserTab
                {
                    Id = t.Id,
                    Title = t.Name,
                    Url = t.Uri.Length > 0 ? t.Uri : "about:blank",
                    IsPinned = t.IsPinned,
                    IsCollapsed = t.IsCollapsed,
                    GroupId = group.Id,
                    IsHibernated = true,
                };

                // Back under the tab it was nested under, if that's still
                // open, after the siblings that come before it in the DB.
                BrowserTab? parent = t.ParentTabId == 0
                    ? null
                    : group.FlattenedTabs.FirstOrDefault(bt => bt.Id == t.ParentTabId && !bt.IsPinned);
                ObservableCollection<BrowserTab> siblings = parent?.Children ?? group.Tabs;
                int insertIndex = 0;
                foreach (OrionBackend.PersistedTab before in dbTabs.TakeWhile(dt => dt.Id != t.Id))
                {
                    BrowserTab? existing = siblings.FirstOrDefault(bt => bt.Id == before.Id);
                    if (existing != null)
                        insertIndex = siblings.IndexOf(existing) + 1;
                }
                siblings.Insert(insertIndex, tab);

                // And its own nested tabs back under it, unless they have
                // moved elsewhere since.
                foreach (long childId in childIds)
                {
                    BrowserTab? child = siblings.FirstOrDefault(bt => bt.Id == childId && !bt.IsPinned);
                    if (child == null)
                        continue;
                    _ = siblings.Remove(child);
                    tab.Children.Add(child);
                    SaveTabPlace(group, child);
                }

                _ = LoadCachedFaviconAsync(tab);
                restored = tab;
            }

            group.NotifyTreeChanged();
            if (restored != null)
                ActiveGroup.ActiveTab = restored;
            return restored;
        }

        /// <summary>
        /// Restores the newest pin Close Pinned Tab deleted: saves it as a pin
        /// again (the same way Pin Tab does), puts it back at its old place in
        /// every window and selects it here.
        /// </summary>
        private BrowserTab? RestoreClosedPin(List<ClosedPin> pins)
        {
            if (ActiveGroup == null)
                return null;

            // The entry stays until the pin is saved again, so a failed
            // restore can be retried with the next undo.
            ClosedPin pin = pins[^1];

            TabGroup group = ActiveGroup.Model;
            long id = pin.PendingRowId != 0
                ? pin.PendingRowId
                : OrionBackend.CreateTab(group.Id, pin.Url, pin.Title, isPinned: false);
            if (id == 0)
            {
                LogError("Undo Close Pinned Tab: saving the tab failed; it was not restored");
                return null;
            }
            if (!OrionBackend.UpdateTabPinned(id, group.Id, true))
            {
                LogError($"Undo Close Pinned Tab: pinning tab {id} failed; it was not restored");
                // Take back the unpinned row, or it would reopen as a stray
                // regular tab on the next launch.
                if (OrionBackend.DeleteTabsAndWait([id]))
                {
                    pin.PendingRowId = 0;
                }
                else
                {
                    pin.PendingRowId = id;
                    LogError($"Undo Close Pinned Tab: removing unpinned tab {id} failed; the next undo retries it");
                }
                return null;
            }
            pins.RemoveAt(pins.Count - 1);

            // Undo already reopened the page, so Recently Closed must not
            // offer it a second time.
            OrionBackend.RecentlyClosedTab? entry = OrionBackend.GetRecentlyClosedTabs(_profileId)
                .FirstOrDefault(e => e.Uri == pin.Url && e.Name == pin.Title);
            if (entry != null)
                OrionBackend.DeleteRecentlyClosedTabs([entry.Id]);

            SharedPinnedTabRestored?.Invoke(_profileId, new RestoredPin(id, pin.Title, pin.Url, pin.Index));

            BrowserTab? restored = group.Tabs.FirstOrDefault(t => t.IsPinned && t.Id == id);
            if (restored == null)
                return null;

            // Keep the saved order in step with the restored place, so the
            // pin also comes back there on the next launch.
            long pinnedWindowId = OrionBackend.GetSharedPinnedTabsWindowId(_profileId);
            List<BrowserTab> pinned = [.. group.Tabs.Where(t => t.IsPinned)];
            int at = pinned.IndexOf(restored);
            long nextPinId = at >= 0 && at + 1 < pinned.Count ? pinned[at + 1].Id : 0;
            if (pinnedWindowId != 0 && nextPinId != 0)
                OrionBackend.MoveTab(id, pinnedWindowId, 0, nextPinId, false);

            ActiveGroup.ActiveTab = restored;
            return restored;
        }

        /// <summary>
        /// Undo restored a pin (in this or another window): add a copy of it
        /// to each of this window's groups, at the place it was closed from.
        /// A saved group's model is shared by every window, so it may already
        /// hold the copy another window added.
        /// </summary>
        private void OnSharedPinnedTabRestored(long profileId, RestoredPin pin)
        {
            if (profileId != _profileId)
                return;

            foreach (TabGroupViewModel groupVm in TabGroups)
            {
                TabGroup group = groupVm.Model;
                if (group.Tabs.Any(t => t.IsPinned && t.Id == pin.Id))
                    continue;

                // IsPinned is set before GroupId so the copy doesn't save the
                // pin a second time.
                var tab = new BrowserTab
                {
                    Id = pin.Id,
                    Title = pin.Title,
                    Url = pin.Url,
                    IsPinned = true,
                    GroupId = group.Id,
                    IsHibernated = true,
                };
                // Pinning doesn't move a tab, so pins can sit between regular
                // tabs: place the copy by its rank among the pins, not by a
                // leading run of them.
                List<BrowserTab> pinned = [.. group.Tabs.Where(t => t.IsPinned)];
                int insertAt = pin.Index < pinned.Count
                    ? group.Tabs.IndexOf(pinned[pin.Index])
                    : pinned.Count > 0 ? group.Tabs.IndexOf(pinned[^1]) + 1 : 0;
                group.Tabs.Insert(insertAt, tab);
                _ = LoadCachedFaviconAsync(tab);
                group.NotifyTreeChanged();
            }
        }

        /// <summary>
        /// Redoes the last undone tab close, removing the tab again.
        /// </summary>
        public void RedoCloseTab()
        {
            if (ActiveGroup == null || IsPrivate)
                return;

            TabGroup group = ActiveGroup.Model;
            (_, bool redoAvailable) = OrionBackend.IsUndoRedoTabStepAvailable(group.Id);
            if (!redoAvailable)
                return;

            HashSet<long> existingIds = [.. group.FlattenedTabs
                .Select(t => t.Id).Where(id => id != 0)];

            if (!OrionBackend.ChangeUndoRedoTabStep(group.Id, isUndo: false))
                return;
            List<long> redoOrder = StepOrder(_redoStepOrder, group.Id);
            if (redoOrder.Count > 0)
            {
                StepOrder(_undoStepOrder, group.Id).Add(redoOrder[^1]);
                redoOrder.RemoveAt(redoOrder.Count - 1);
            }

            HashSet<long> dbIds = [.. OrionBackend.GetTabs(group.Id).Select(t => t.Id)];
            BrowserTab[] toRemove = [.. group.FlattenedTabs
                .Where(t => t.Id != 0 && !dbIds.Contains(t.Id))];

            foreach (BrowserTab tab in toRemove)
            {
                group.RemoveTab(tab);
                if (_tabViewModels.TryGetValue(tab, out BrowserTabViewModel? vm))
                {
                    vm.NativeWebView?.Dispose();
                    vm.NativeWebView = null;
                    _ = _tabViewModels.Remove(tab);
                }
            }
            ForgetDoneTabs(toRemove.Select(t => t.Id));
            group.NotifyTreeChanged();
        }

        /// <summary>
        /// Selects a tab group.
        /// </summary>
        /// <param name="group">The group to select.</param>
        public void SelectTabGroup(TabGroup group)
        {
            TabGroupViewModel? vm = FindViewModel(group);
            if (vm != null)
                ActiveGroup = vm;
        }

        /// <summary>
        /// Selects a tab group by ID.
        /// </summary>
        /// <param name="groupId">ID of the group to select.</param>
        public void SelectTabGroupById(long groupId)
        {
            TabGroupViewModel? vm = TabGroups.FirstOrDefault(vm => vm.Model.Id == groupId);
            if (vm != null)
                ActiveGroup = vm;
        }

        /// <summary>
        /// Moves a tab to a different group.
        /// </summary>
        /// <param name="tab">The tab to move.</param>
        /// <param name="targetGroup">The target group.</param>
        public void MoveTabToGroup(BrowserTab tab, TabGroup targetGroup)
        {
            if (ActiveGroup == null || tab.GroupId == targetGroup.Id)
                return;

            TabGroup group = ActiveGroup.Model;

            // RemoveTab handles setting a new ActiveTab. Nested tabs stay
            // behind in this group, in the core as well.
            group.RemoveTab(tab);
            tab.Children.Clear();

            if (group.Tabs.Count == 0)
                _ = CreateNewTab();

            tab.GroupId = targetGroup.Id;
            targetGroup.AddTab(tab);

            // Persist the move
            if (tab.Id != 0)
                OrionBackend.MoveTab(tab.Id, targetGroup.Id);
        }

        /// <summary>
        /// Detaches a tab group from this window without deleting it from the DB.
        /// If this was the only group, creates a new empty group first.
        /// </summary>
        /// <returns>The persisted tab group record for the detached group, or null if not found.</returns>
        public OrionBackend.PersistedTabGroup? DetachTabGroup(TabGroup group)
        {
            // A private group has no database row to hand to a new window.
            if (IsPrivate)
                return null;

            TabGroupViewModel? vm = FindViewModel(group);
            if (vm == null)
                return null;

            var persisted = new OrionBackend.PersistedTabGroup(
                group.Id, _profileId, group.Name,
                IsTabGroup: !group.IsSaved, SelectedTabId: vm.ActiveTab?.Id ?? 0, HasUiWindow: true,
                IsPrivate: false, KeyboardShortcut: group.KeyboardShortcut);

            // Saved groups are shared across all windows — don't remove from source.
            // Unsaved groups are moved: remove from this window.
            if (!group.IsSaved)
            {
                // If this is the last group, create a replacement before removing
                if (TabGroups.Count <= 1)
                {
                    long id = OrionBackend.CreateTabGroupEntry(_profileId,
                        isTabGroup: true, hasUiWindow: true);
                    _ = CreateTabGroupFromDb(id);
                    _ = CreateNewTab();
                }

                _ = TabGroups.Remove(vm);
                if (ActiveGroup == vm)
                    ActiveGroup = TabGroups.FirstOrDefault();
            }

            return persisted;
        }

        /// <summary>
        /// False while this window has a single tab group: the window can't
        /// work without one, so the last one can't be deleted.
        /// </summary>
        public bool CanDeleteTabGroup => TabGroups.Count > 1;

        /// <summary>
        /// Deletes a tab group, unless it is the window's last one.
        /// </summary>
        /// <param name="group">The group to delete.</param>
        /// <returns>True if the group was deleted.</returns>
        public bool DeleteTabGroup(TabGroup group) => CanDeleteTabGroup && RemoveTabGroup(group);

        /// <summary>
        /// Deletes a tab group even when it is the last one, which only a
        /// window that is about to close may do (see CloseTab).
        /// </summary>
        private bool RemoveTabGroup(TabGroup group)
        {
            TabGroupViewModel? vm = FindViewModel(group);
            if (vm == null || !TabGroups.Remove(vm))
                return false;

            // Switch to another group if this was active
            if (ActiveGroup == vm)
                ActiveGroup = TabGroups.FirstOrDefault();

            TabGroup? shared = SharedSavedGroupsForProfile.FirstOrDefault(g => g.Id == group.Id);
            if (shared != null)
                _ = SharedSavedGroupsForProfile.Remove(shared);
            // Flip to is_tab_group=true so close_window() deletes rather than preserves
            if (group.IsSaved)
                OrionBackend.UpdateTabGroupIsTabGroup(group.Id, true);
            OrionBackend.DeleteTabGroup(group.Id);
            ForgetDoneTabs(group.FlattenedTabs.Select(t => t.Id));
            // A private space has no saved style to forget, and must not write.
            if (!IsPrivate && !SpaceColors.RemoveOverrides(group.Id))
                OrionBackend.LogWarning($"DeleteTabGroup: could not remove style overrides for group {group.Id}");
            return true;
        }

        private void OnTabGroupViewModelsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (TabGroupViewModel vm in e.OldItems)
                {
                    vm.Model.PropertyChanged -= OnAnyGroupIsSavedChanged;
                    if (UnsavedTabGroup == vm.Model)
                        UnsavedTabGroup = null;
                }
            }
            if (e.NewItems != null)
            {
                foreach (TabGroupViewModel vm in e.NewItems)
                {
                    vm.Model.PropertyChanged += OnAnyGroupIsSavedChanged;
                    if (vm.Model.IsSaved)
                    {
                        if (!SharedSavedGroupsForProfile.Contains(vm.Model))
                            SharedSavedGroupsForProfile.Add(vm.Model);
                    }
                    else
                    {
                        UnsavedTabGroup = vm.Model;
                    }
                }
            }
        }

        private void OnAnyGroupIsSavedChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TabGroup.IsSaved) && sender is TabGroup group)
            {
                if (group.IsSaved)
                {
                    if (UnsavedTabGroup == group)
                        UnsavedTabGroup = null;
                    if (!SharedSavedGroupsForProfile.Contains(group))
                        SharedSavedGroupsForProfile.Add(group);
                }
                else
                {
                    UnsavedTabGroup = group;
                    // Don't remove from SharedSavedGroupsForProfile here —
                    // that would trigger other windows to drop the group.
                    // Removal happens only via DeleteTabGroup.
                }
            }
        }

        private void OnActiveGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TabGroupViewModel.ActiveTab))
            {
                ReviveActiveTab();
                OnPropertyChanged(nameof(ActiveTab));
                OnPropertyChanged(nameof(ActiveTabViewModel));

                // Persist selected tab to core
                if (sender is TabGroupViewModel vm && vm.ActiveTab is { Id: not 0 } tab)
                    OrionBackend.UpdateTabGroupSelectedTab(vm.Model.Id, tab.Id);
            }

            if (e.PropertyName == nameof(TabGroupViewModel.DisplayName))
            {
                OnPropertyChanged(nameof(SidebarHeaderText));
            }
        }

        internal string GetSearchUrlTemplate() => GetSearchEngine().UrlTemplate;

        /// <summary>The profile's default search engine (or private search engine in a private window).</summary>
        internal SearchEngineInfo GetSearchEngine()
        {
            if (IsPrivate)
            {
                bool alsoUseDefault = OrionBackend.GetBoolSetting(ActiveProfileId,
                    "settings::search::also_use_search_engine_in_private_browsing", "settings::search",
                    "also_use_search_engine_in_private_browsing", false);
                if (!alsoUseDefault)
                {
                    var privateEngine = (SearchEngine)OrionBackend.GetIntSetting(ActiveProfileId,
                        "settings::search::private_browsing_search_engine", "settings::search",
                        "private_browsing_search_engine", (int)SearchEngine.none);
                    if (privateEngine != SearchEngine.none)
                        return SearchEngines.Get(privateEngine);
                }
            }
            var engine = (SearchEngine)OrionBackend.GetIntSetting(ActiveProfileId,
                "settings::search::search_engine", "settings::search", "search_engine", (int)SearchEngine.kagi);
            return SearchEngines.Get(engine);
        }

        public static string NormalizeUrl(string input, string searchUrlTemplate = SearchEngines.DefaultUrlTemplate) =>
            TryResolveAddress(input) ?? searchUrlTemplate.Replace("%s", Uri.EscapeDataString(input));

        /// <summary>Schemes typed text may name directly; any other "word:" prefix is not an address.</summary>
        private static readonly HashSet<string> AddressSchemes = new(StringComparer.OrdinalIgnoreCase)
        {
            "http", "https", "file", "about", "orion", "mailto", "view-source", "data", "ftp",
            "chrome-extension", "moz-extension",
        };

        /// <summary>
        /// The URL typed text should open, or null when it is a search. Absolute
        /// URIs count only with a known scheme or a "scheme://host" form, so
        /// "todo: buy milk" and "re:invent" search. localhost, host:port and
        /// IPv6 literals open over http (local servers); other text with a dot
        /// and no spaces opens over https.
        /// </summary>
        public static string? TryResolveAddress(string input)
        {
            string text = input.Trim();
            if (text.Length == 0)
                return null;

            if (Uri.TryCreate(text, UriKind.Absolute, out Uri? absolute)
                && (AddressSchemes.Contains(absolute.Scheme)
                    || (text.Contains("://", StringComparison.Ordinal) && absolute.Host.Length > 0)))
            {
                return text;
            }

            if (text.Any(char.IsWhiteSpace))
                return null;

            int end = text.IndexOfAny(['/', '?', '#']);
            string authority = end < 0 ? text : text[..end];
            if (authority.Length == 0 || !Uri.TryCreate("http://" + text, UriKind.Absolute, out Uri? withHttp))
                return null;

            // localhost, an explicit port, or an IPv6 literal: a local server, over http.
            if (authority.Contains(':') || withHttp.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return "http://" + text;
            }

            // A fully qualified name may end in a dot ("example.com."); a lone
            // dot or a dot-only label is not a host.
            string host = withHttp.Host.TrimEnd('.');
            return host.Contains('.') && !host.StartsWith('.') && !host.Contains("..", StringComparison.Ordinal)
                ? "https://" + text
                : null;
        }

        private static async Task LoadCachedFaviconAsync(BrowserTab tab)
        {
            if (string.IsNullOrEmpty(tab.Url) || tab.Url == "about:blank")
                return;
            OrionBackend.FaviconResult? result = OrionBackend.GetFavicon(tab.Url);
            if (result != null)
                tab.FaviconImage = await BrowserTab.CreateFaviconImageAsync(result.Data, result.IconUrl);
        }

        internal const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/60.5 Safari/605.1.15";

        internal const string ChromeUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36";

        /// <summary>
        /// Set at startup when Chrome extensions run on Blink: the default
        /// user agent setting then leaves the engine's own (Chromium) UA in
        /// place, because the Chrome Web Store won't install into a browser
        /// that calls itself Safari. A UA the user picked still applies.
        /// </summary>
        public static bool UseEngineDefaultUserAgent { get; set; }

        public static string? GetUserAgentString(long profileId)
        {
            int value = OrionBackend.GetIntSetting(profileId,
                "settings::websites::user_agent_setting_for_all_websites",
                "settings::websites", "user_agent_setting_for_all_websites", 1);
            return value switch
            {
                1 when UseEngineDefaultUserAgent => null,
                2 => OrionBackend.GetStringSetting(profileId,
                    "settings::privacy::custom_user_agent",
                    "settings::privacy", "custom_user_agent", ""),
                3 => ChromeUserAgent,
                4 => "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:150.0) Gecko/20100101 Firefox/150.0",
                5 => "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15",
                6 => "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1",
                7 => "Mozilla/5.0 (iPad; CPU OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1",
                8 => "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36 Edg/148.0.0.0",
                _ => DefaultUserAgent,
            };
        }

        public void ApplyUserAgentToAllViews()
        {
            string? ua = GetUserAgentString(ActiveProfileId);
            int count = 0;
            foreach (BrowserTabViewModel vm in _tabViewModels.Values)
            {
                if (vm.NativeWebView != null) count++;
                vm.NativeWebView?.SetUserAgent(ua);
            }
            OrionBackend.LogDebug($"ApplyUserAgentToAllViews: ua={(ua != null ? $"'{(ua.Length > 30 ? $"{ua[..30]}..." : ua)}'" : "null")}, views={count}/{_tabViewModels.Count}");
        }

        internal void RestoreFromSnapshot()
        {
            // Restored tabs are persisted tabs; in a private window their
            // navigation would be written back to the profile.
            if (IsPrivate)
                return;

            DestroyAllWebViews();

            // Clear UI state without touching the DB (restore already replaced it)
            TabGroups.Clear();
            ActiveGroup = null;
            UnsavedTabGroup = null;
            // Not ResetSharedState(): that also drops every other window's
            // pin subscriptions, which must survive this window's restore.
            _sharedSavedGroupsByProfile.Clear();
            // The snapshot decides which pins exist now: a pin closed before
            // the restore must not come back on top of it.
            _ = _closedPinsByProfile.Remove(_profileId);
            // A snapshot doesn't say which tabs were done.
            ForgetDoneTabs([.. DoneTabIds]);

            var groups = OrionBackend.GetTabGroups(_profileId)
                .Where(g => g.HasUiWindow).ToList();
            RestoreTabGroups(groups);

            LoadSavedTabGroups();
            SharedSavedGroupsForProfile.CollectionChanged += OnSharedSavedGroupsChanged;
            SharedPinnedTabDeleted += OnSharedPinnedTabDeleted;
            SharedPinnedTabRestored += OnSharedPinnedTabRestored;
            SharedTabResetToStartPage += OnSharedTabResetToStartPage;
            SharedTabMarkedDone += OnSharedTabMarkedDone;
            BrowserTab.Unpinned += OnTabUnpinned;
        }

        internal void DestroyAllWebViews()
        {
            // The collection is static: a closed window left subscribed would
            // go on reacting to spaces deleted elsewhere.
            SharedSavedGroupsForProfile.CollectionChanged -= OnSharedSavedGroupsChanged;
            SharedPinnedTabDeleted -= OnSharedPinnedTabDeleted;
            SharedPinnedTabRestored -= OnSharedPinnedTabRestored;
            SharedTabResetToStartPage -= OnSharedTabResetToStartPage;
            SharedTabMarkedDone -= OnSharedTabMarkedDone;
            BrowserTab.Unpinned -= OnTabUnpinned;
            foreach (BrowserTabViewModel vm in _tabViewModels.Values)
            {
                vm.NativeWebView?.Dispose();
                vm.NativeWebView = null;
            }
            _tabViewModels.Clear();
        }
    }
}
