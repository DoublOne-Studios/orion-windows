using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.System;
using Xunit;

namespace Orion
{
    [Collection("MainWindowViewModel shared state")]
    public class MainWindowViewModelTests : IDisposable
    {
        private static Profile TestProfile => new() { Id = 1, Name = "Test", IsDefault = true };

        public MainWindowViewModelTests()
        {
            MainWindowViewModel.ResetSharedState();
            OrionBackend.ResetStubState();
        }

        public void Dispose()
        {
            MainWindowViewModel.ResetSharedState();
            OrionBackend.ResetStubState();
        }

        [Fact]
        public void Construction_CreatesOneTabGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = Assert.Single(vm.TabGroups);
        }

        [Fact]
        public void Construction_ActiveGroupIsNotNull()
        {
            var vm = new MainWindowViewModel(TestProfile);
            Assert.NotNull(vm.ActiveGroup);
        }

        [Fact]
        public void Construction_ActiveGroupHasOneTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = Assert.Single(vm.ActiveGroup!.Model.Tabs);
        }

        [Fact]
        public void Construction_OneUnsavedTabGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            Assert.NotNull(vm.UnsavedTabGroup);
            Assert.Empty(vm.SavedTabGroups);
        }

        [Fact]
        public void Construction_UnsavedTabGroupIsModel()
        {
            var vm = new MainWindowViewModel(TestProfile);
            Assert.Equal(vm.ActiveGroup!.Model, vm.UnsavedTabGroup);
        }

        [Fact]
        public void CreateTabGroup_ForceEmpty_NewGroupHasZeroTabs()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel groupVm = vm.CreateTabGroup(forceEmpty: true);
            Assert.Empty(groupVm.Model.Tabs);
        }

        [Fact]
        public void CreateTabGroup_ForceEmpty_TabGroupsCountIncreases()
        {
            var vm = new MainWindowViewModel(TestProfile);
            int before = vm.TabGroups.Count;
            _ = vm.CreateTabGroup(forceEmpty: true);
            Assert.Equal(before + 1, vm.TabGroups.Count);
        }

        [Fact]
        public void CreateTabGroup_ForceEmpty_ActiveGroupSwitches()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel? original = vm.ActiveGroup;
            TabGroupViewModel newGroupVm = vm.CreateTabGroup(forceEmpty: true);
            Assert.Equal(newGroupVm, vm.ActiveGroup);
            Assert.NotEqual(original, vm.ActiveGroup);
        }

        [Fact]
        public void CreateTabGroup_NotForceEmpty_NewGroupHasOneTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel groupVm = vm.CreateTabGroup(forceEmpty: false);
            _ = Assert.Single(groupVm.Model.Tabs);
        }

        [Fact]
        public void CreateTabGroup_StartsInSavedGroups()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel groupVm = vm.CreateTabGroup(forceEmpty: true);
            Assert.Contains(groupVm.Model, vm.SavedTabGroups);
            Assert.NotEqual(groupVm.Model, vm.UnsavedTabGroup);
        }

        [Fact]
        public void CreateNewTab_ReturnsTabAddedToActiveGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            int before = vm.ActiveGroup!.Model.Tabs.Count;
            BrowserTab? tab = vm.CreateNewTab();
            Assert.NotNull(tab);
            Assert.Equal(before + 1, vm.ActiveGroup.Model.Tabs.Count);
            Assert.Contains(tab, vm.ActiveGroup.Model.Tabs);
        }

        [Fact]
        public void CreateNewTab_SetsActiveTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab = vm.CreateNewTab();
            Assert.Equal(tab, vm.ActiveGroup!.ActiveTab);
        }

        [Fact]
        public void CloseTab_ReturnsFalseAndDecreasesCount_WhenOtherTabsRemain()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://example.com");
            BrowserTab tab = vm.ActiveGroup!.Model.Tabs[0];
            int before = vm.ActiveGroup.Model.Tabs.Count;

            bool shouldClose = vm.CloseTab(tab);

            Assert.False(shouldClose);
            Assert.Equal(before - 1, vm.ActiveGroup.Model.Tabs.Count);
        }

        [Fact]
        public void CloseTab_ReturnsTrue_WhenLastTabInLastGroupClosed()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab lastTab = vm.ActiveGroup!.Model.Tabs[0];

            bool shouldClose = vm.CloseTab(lastTab);

            Assert.True(shouldClose);
        }

        [Fact]
        public void CloseTab_ReturnsTrue_WhenOnlySavedGroupsRemain()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateTabGroup(forceEmpty: true); // adds a saved group
            vm.SelectTabGroup(vm.TabGroups[0].Model); // select the unsaved group
            BrowserTab lastTab = vm.ActiveGroup!.Model.Tabs[0];

            bool shouldClose = vm.CloseTab(lastTab);

            Assert.True(shouldClose);
        }

        [Fact]
        public void SwitchToTab_ChangesActiveTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab target = vm.ActiveGroup!.Model.Tabs[0];
            vm.SwitchToTab(target);
            Assert.Equal(target, vm.ActiveGroup.ActiveTab);
        }

        [Fact]
        public void SwitchToTab_DoesNothing_WhenTabNotInActiveGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? before = vm.ActiveGroup!.ActiveTab;
            var foreignTab = new BrowserTab { Id = 9999 };

            vm.SwitchToTab(foreignTab);

            Assert.Equal(before, vm.ActiveGroup.ActiveTab);
        }

        [Fact]
        public void SelectTabGroup_ChangesActiveGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateTabGroup(forceEmpty: true);
            TabGroupViewModel vm1 = vm.TabGroups[0];

            vm.SelectTabGroup(vm1.Model);

            Assert.Equal(vm1, vm.ActiveGroup);
        }

        [Fact]
        public void SelectTabGroup_OldGroupIsSelectedFalse_NewGroupIsSelectedTrue()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel vm1 = vm.TabGroups[0];
            TabGroupViewModel vm2 = vm.CreateTabGroup(forceEmpty: true);

            vm.SelectTabGroup(vm1.Model);

            Assert.True(vm1.IsSelected);
            Assert.False(vm2.IsSelected);
        }

        [Fact]
        public void SelectTabGroup_FiresActiveTabPropertyChanged()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel vm1 = vm.TabGroups[0];
            TabGroupViewModel vm2 = vm.CreateTabGroup(forceEmpty: true);
            vm2.Model.AddTab(new BrowserTab { Id = 50 });
            vm2.ActiveTab = vm2.Model.Tabs[0];

            // CreateTabGroup already made vm2 active; switch away first so we can switch back
            vm.SelectTabGroup(vm1.Model);

            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

            vm.SelectTabGroup(vm2.Model);

            Assert.Contains(nameof(MainWindowViewModel.ActiveTab), raised);
        }

        [Fact]
        public void SelectTabGroupById_ChangesActiveGroupById()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel vm2 = vm.CreateTabGroup(forceEmpty: true);

            vm.SelectTabGroupById(vm2.Model.Id);

            Assert.Equal(vm2, vm.ActiveGroup);
        }

        [Fact]
        public void DeleteTabGroup_RemovesGroupFromTabGroups()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel vm2 = vm.CreateTabGroup(forceEmpty: true);

            bool result = vm.DeleteTabGroup(vm2.Model);

            Assert.True(result);
            Assert.DoesNotContain(vm2, vm.TabGroups);
        }

        [Fact]
        public void DeleteTabGroup_ReturnsFalse_WhenGroupNotFound()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateTabGroup();
            var foreign = new TabGroup { Id = 9999 };

            bool result = vm.DeleteTabGroup(foreign);

            Assert.False(result);
        }

        [Fact]
        public void DeleteTabGroup_ActiveGroup_SwitchesToFirstRemaining()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel vm1 = vm.TabGroups[0];
            TabGroupViewModel vm2 = vm.CreateTabGroup(forceEmpty: true);

            vm.SelectTabGroup(vm2.Model);
            _ = vm.DeleteTabGroup(vm2.Model);

            Assert.Equal(vm1, vm.ActiveGroup);
        }

        [Fact]
        public void DeleteTabGroup_LastGroup_IsRefused()
        {
            var vm = new MainWindowViewModel(TestProfile);
            TabGroupViewModel only = vm.TabGroups[0];
            Assert.False(vm.CanDeleteTabGroup);

            bool result = vm.DeleteTabGroup(only.Model);

            Assert.False(result);
            Assert.Equal(only, Assert.Single(vm.TabGroups));
            Assert.Equal(only, vm.ActiveGroup);
            Assert.NotNull(vm.ActiveTab);
        }

        [Fact]
        public void DeleteTabGroup_EveryGroupInTurn_KeepsTheLastOne()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateTabGroup();
            _ = vm.CreateTabGroup();

            foreach (TabGroupViewModel group in vm.TabGroups.ToArray())
                _ = vm.DeleteTabGroup(group.Model);

            TabGroupViewModel last = Assert.Single(vm.TabGroups);
            Assert.Equal(last, vm.ActiveGroup);
            Assert.NotNull(vm.ActiveTab);
        }

        [Fact]
        public void DeleteTabGroup_LastGroupOfAnotherWindow_StartsANewOneThere()
        {
            var vm = new MainWindowViewModel(TestProfile);
            var other = new MainWindowViewModel(TestProfile);
            TabGroup shared = vm.CreateTabGroup().Model;
            Assert.True(other.DeleteTabGroup(other.UnsavedTabGroup!));
            Assert.Equal(shared, Assert.Single(other.TabGroups).Model);

            Assert.True(vm.DeleteTabGroup(shared));

            TabGroupViewModel fresh = Assert.Single(other.TabGroups);
            Assert.NotEqual(shared, fresh.Model);
            Assert.Equal(fresh, other.ActiveGroup);
            Assert.Contains(other.ActiveTab, fresh.Model.Tabs);
        }

        [Fact]
        public void DeleteTabGroup_ClosedWindow_DoesNotStartANewGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            var closed = new MainWindowViewModel(TestProfile);
            TabGroup shared = vm.CreateTabGroup().Model;
            Assert.True(closed.DeleteTabGroup(closed.UnsavedTabGroup!));
            closed.DestroyAllWebViews();

            Assert.True(vm.DeleteTabGroup(shared));

            Assert.Equal(shared, Assert.Single(closed.TabGroups).Model);
        }

        [Fact]
        public void SaveUnsavedGroup_CreatesNewSavedGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            int before = vm.TabGroups.Count;

            TabGroupViewModel saved = vm.SaveUnsavedGroup("My Group")!;

            Assert.Equal(before + 1, vm.TabGroups.Count);
            Assert.True(saved.Model.IsSaved);
            Assert.Equal("My Group", saved.Model.Name);
            Assert.Contains(saved.Model, vm.SavedTabGroups);
        }

        [Fact]
        public void SaveUnsavedGroup_MovesTabsToSavedGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://a.com");
            _ = vm.CreateNewTab("https://b.com");
            BrowserTab[] originalTabs = [.. vm.UnsavedTabGroup!.FlattenedTabs];

            TabGroupViewModel saved = vm.SaveUnsavedGroup("My Group")!;

            // All original tabs should be in the saved group
            foreach (BrowserTab tab in originalTabs)
                Assert.True(saved.Model.TabExists(tab));
        }

        [Fact]
        public void SaveUnsavedGroup_UnsavedGroupPersistsWithFreshTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://a.com");

            _ = vm.SaveUnsavedGroup("My Group");

            Assert.NotNull(vm.UnsavedTabGroup);
            Assert.False(vm.UnsavedTabGroup.IsSaved);
            _ = Assert.Single(vm.UnsavedTabGroup.Tabs);
        }

        [Fact]
        public void SaveUnsavedGroup_SwitchesToSavedGroup()
        {
            var vm = new MainWindowViewModel(TestProfile);

            TabGroupViewModel saved = vm.SaveUnsavedGroup("My Group")!;

            Assert.Equal(saved, vm.ActiveGroup);
        }

        [Fact]
        public void SaveUnsavedGroup_PreservesActiveTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://a.com");
            BrowserTab? activeTab = vm.ActiveGroup!.ActiveTab;

            TabGroupViewModel saved = vm.SaveUnsavedGroup("My Group")!;

            Assert.Equal(activeTab, saved.ActiveTab);
        }

        [Theory]
        [InlineData(TabLayout.vertical, Visibility.Collapsed)]
        [InlineData(TabLayout.standard, Visibility.Visible)]
        public void TopTabsVisibility_FollowsTheLayout(TabLayout layout, Visibility expected)
        {
            var vm = new MainWindowViewModel(TestProfile) { TabLayout = layout };
            Assert.Equal(expected, vm.TopTabsVisibility);
        }

        [Theory]
        [InlineData((int)TabLayout.vertical, TabLayout.vertical)]
        [InlineData((int)TabLayout.standard, TabLayout.standard)]
        [InlineData((int)TabLayout.compact, TabLayout.standard)]
        [InlineData(0, TabLayout.standard)]
        public void TabLayoutFromSetting_ShowsTheFormerCompactLayoutAsTopTabs(int saved, TabLayout expected) =>
            Assert.Equal(expected, MainWindowViewModel.TabLayoutFromSetting(saved));

        [Fact]
        public void SidebarTabsVisibility_IndependentOfTabLayout()
        {
            var vm = new MainWindowViewModel(TestProfile)
            {
                TabLayout = TabLayout.standard,
                SelectedSidebarPage = SidebarPage.tabs
            };
            Assert.Equal(Visibility.Visible, vm.SidebarTabsModeVisibility);
        }

        [Fact]
        public void SidebarBookmarksVisibility_VisibleWhenBookmarksMode()
        {
            var vm = new MainWindowViewModel(TestProfile) { SelectedSidebarPage = SidebarPage.bookmarks };
            Assert.Equal(Visibility.Visible, vm.SidebarBookmarksVisibility);
            Assert.Equal(Visibility.Collapsed, vm.SidebarTabsModeVisibility);
            Assert.Equal(Visibility.Collapsed, vm.SidebarTabGroupsVisibility);
            Assert.Equal(Visibility.Collapsed, vm.SidebarReadingListVisibility);
        }

        [Fact]
        public void DuplicateTab_CreatesNewTabWithSameUrlAndTitle()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab original = vm.ActiveGroup!.Model.Tabs[0];
            original.Url = "https://example.com";
            original.Title = "Example";

            BrowserTab? dup = vm.DuplicateTab(original);

            Assert.NotNull(dup);
            Assert.NotEqual(original, dup);
            Assert.Equal("https://example.com", dup.Url);
            Assert.Equal("Example", dup.Title);
        }

        [Fact]
        public void CloseOtherTabs_KeepsOnlySpecifiedTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://a.com");
            _ = vm.CreateNewTab("https://b.com");
            BrowserTab keeper = vm.ActiveGroup!.Model.Tabs[1];

            vm.CloseOtherTabs(keeper);

            _ = Assert.Single(vm.ActiveGroup.Model.Tabs);
            Assert.Equal(keeper, vm.ActiveGroup.Model.Tabs[0]);
            Assert.Equal(keeper, vm.ActiveGroup.ActiveTab);
        }

        [Fact]
        public void CloseTabsToTheRight_ClosesOnlyTabsAfterSpecified()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://a.com");
            _ = vm.CreateNewTab("https://b.com");
            BrowserTab tab0 = vm.ActiveGroup!.Model.Tabs[0];

            vm.CloseTabsToTheRight(tab0);

            _ = Assert.Single(vm.ActiveGroup.Model.Tabs);
            Assert.Equal(tab0, vm.ActiveGroup.Model.Tabs[0]);
        }

        [Fact]
        public void CloseTabsToTheRight_CountsPinnedTabsAsFirst()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab first = vm.ActiveGroup!.Model.Tabs[0];
            BrowserTab second = vm.CreateNewTab("https://a.com")!;
            BrowserTab pinned = vm.CreateNewTab("https://b.com")!;
            pinned.IsPinned = true;

            vm.CloseTabsToTheRight(pinned);

            Assert.DoesNotContain(first, vm.ActiveGroup.Model.FlattenedTabs);
            Assert.DoesNotContain(second, vm.ActiveGroup.Model.FlattenedTabs);
            Assert.Contains(pinned, vm.ActiveGroup.Model.FlattenedTabs);
        }

        [Fact]
        public void NewTabWithoutOpener_StaysOutOfTheActiveTabsFlow()
        {
            var vm = new MainWindowViewModel(TestProfile) { ShowNestedVerticalTabs = true };
            BrowserTab root = vm.CreateNewTab("https://a.com")!;
            BrowserTab child = vm.CreateNewTab("https://a.com/1", opener: root)!;
            Assert.Same(child, vm.ActiveGroup!.ActiveTab);

            BrowserTab bookmark = vm.CreateNewTab("https://b.com", insertAfterActive: true)!;

            Assert.Equal(vm.ActiveGroup.Model.Tabs.IndexOf(root) + 1, vm.ActiveGroup.Model.Tabs.IndexOf(bookmark));
        }

        [Fact]
        public void CloseTabsToTheRight_LastTab_DoesNothing()
        {
            var vm = new MainWindowViewModel(TestProfile);
            int count = vm.ActiveGroup!.Model.Tabs.Count;
            BrowserTab lastTab = vm.ActiveGroup.Model.Tabs[^1];

            vm.CloseTabsToTheRight(lastTab);

            Assert.Equal(count, vm.ActiveGroup.Model.Tabs.Count);
        }

        [Fact]
        public void UndoCloseTab_RestoresClosedTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? added = vm.CreateNewTab("https://example.com", "Example");
            Assert.NotNull(added);
            int countBefore = vm.ActiveGroup!.Model.Tabs.Count;

            _ = vm.CloseTab(added);
            Assert.Equal(countBefore - 1, vm.ActiveGroup.Model.Tabs.Count);

            BrowserTab? restored = vm.UndoCloseTab();
            Assert.NotNull(restored);
            Assert.Equal(countBefore, vm.ActiveGroup.Model.Tabs.Count);
            Assert.Equal("https://example.com", restored.Url);
        }

        [Fact]
        public void UndoCloseTab_SetsRestoredTabAsActive()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? added = vm.CreateNewTab("https://example.com", "Example");
            Assert.NotNull(added);

            _ = vm.CloseTab(added);
            BrowserTab? restored = vm.UndoCloseTab();

            Assert.NotNull(restored);
            Assert.Equal(restored, vm.ActiveGroup!.ActiveTab);
        }

        [Fact]
        public void UndoCloseTab_FallsBackToReopenClosedTab_WhenNoUndoSteps()
        {
            var vm = new MainWindowViewModel(TestProfile);

            // No undo steps exist, and no recently closed tabs either
            BrowserTab? result = vm.UndoCloseTab();

            Assert.Null(result);
        }

        [Fact]
        public void RedoCloseTab_RemovesRestoredTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? added = vm.CreateNewTab("https://example.com", "Example");
            Assert.NotNull(added);
            int countBefore = vm.ActiveGroup!.Model.Tabs.Count;

            _ = vm.CloseTab(added);
            _ = vm.UndoCloseTab();
            Assert.Equal(countBefore, vm.ActiveGroup.Model.Tabs.Count);

            vm.RedoCloseTab();
            Assert.Equal(countBefore - 1, vm.ActiveGroup.Model.Tabs.Count);
        }

        [Fact]
        public void RedoCloseTab_DoesNothing_WhenNoRedoSteps()
        {
            var vm = new MainWindowViewModel(TestProfile);
            int count = vm.ActiveGroup!.Model.Tabs.Count;

            vm.RedoCloseTab();

            Assert.Equal(count, vm.ActiveGroup.Model.Tabs.Count);
        }

        [Fact]
        public void UndoCloseTab_MultipleUndos_RestoresInOrder()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab1 = vm.CreateNewTab("https://a.com", "A");
            BrowserTab? tab2 = vm.CreateNewTab("https://b.com", "B");
            Assert.NotNull(tab1);
            Assert.NotNull(tab2);

            _ = vm.CloseTab(tab2);
            _ = vm.CloseTab(tab1);

            BrowserTab? restored1 = vm.UndoCloseTab();
            Assert.NotNull(restored1);
            Assert.Equal("https://a.com", restored1.Url);

            BrowserTab? restored2 = vm.UndoCloseTab();
            Assert.NotNull(restored2);
            Assert.Equal("https://b.com", restored2.Url);
        }

        [Fact]
        public void UndoRedo_ClearsRedoOnNewClose()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab1 = vm.CreateNewTab("https://a.com", "A");
            Assert.NotNull(tab1);

            _ = vm.CloseTab(tab1);
            _ = vm.UndoCloseTab();

            // New close should clear the redo stack
            BrowserTab? tab2 = vm.CreateNewTab("https://b.com", "B");
            Assert.NotNull(tab2);
            _ = vm.CloseTab(tab2);

            // Redo should do nothing (the old redo was cleared)
            int count = vm.ActiveGroup!.Model.Tabs.Count;
            vm.RedoCloseTab();
            Assert.Equal(count, vm.ActiveGroup.Model.Tabs.Count);
        }

        private static BrowserTab MakeChildTab(TabGroup group, BrowserTab parent, string url, string title)
        {
            long id = OrionBackend.CreateTab(group.Id, url, title, isPinned: false);
            BrowserTab child = new() { Id = id, Url = url, Title = title, GroupId = group.Id };
            parent.Children.Add(child);
            group.NotifyTreeChanged();
            return child;
        }

        [Fact]
        public void CloseTab_DefaultBehavior_PromotesChildren()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? parent = vm.CreateNewTab("https://parent.com", "Parent");
            Assert.NotNull(parent);
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab child1 = MakeChildTab(group, parent, "https://child1.com", "Child1");
            BrowserTab child2 = MakeChildTab(group, parent, "https://child2.com", "Child2");

            _ = vm.CloseTab(parent);

            Assert.Contains(child1, group.FlattenedTabs);
            Assert.Contains(child2, group.FlattenedTabs);
            Assert.DoesNotContain(parent, group.FlattenedTabs);
        }

        [Fact]
        public void CloseTab_PromoteBehavior_PromotesChildren()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? parent = vm.CreateNewTab("https://parent.com", "Parent");
            Assert.NotNull(parent);
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab child1 = MakeChildTab(group, parent, "https://child1.com", "Child1");
            BrowserTab child2 = MakeChildTab(group, parent, "https://child2.com", "Child2");

            _ = vm.CloseTab(parent);

            Assert.Contains(child1, group.FlattenedTabs);
            Assert.Contains(child2, group.FlattenedTabs);
            Assert.DoesNotContain(parent, group.FlattenedTabs);
        }

        [Fact]
        public void CloseTab_PreserveTree_NavigatesToStartPage()
        {
            OrionBackend.IntSettingOverrides.Value = new()
            {
                ["settings::tabs::closing_expanded_tab_behavior"] = 2,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? parent = vm.CreateNewTab("https://parent.com", "Parent");
            Assert.NotNull(parent);
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab child1 = MakeChildTab(group, parent, "https://child1.com", "Child1");

            _ = vm.CloseTab(parent, out BrowserTab? navigateTab);

            Assert.Same(parent, navigateTab);
            Assert.Contains(parent, group.FlattenedTabs);
            Assert.Contains(child1, group.FlattenedTabs);
        }

        [Fact]
        public void CloseTab_PreserveTree_SkipsWhenAlreadyStartPage()
        {
            OrionBackend.IntSettingOverrides.Value = new()
            {
                ["settings::tabs::closing_expanded_tab_behavior"] = 2,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? parent = vm.CreateNewTab(BrowserTab.StartPageUrl, "Start Page");
            Assert.NotNull(parent);
            TabGroup group = vm.ActiveGroup!.Model;
            _ = MakeChildTab(group, parent, "https://child.com", "Child");

            _ = vm.CloseTab(parent, out BrowserTab? navigateTab);

            Assert.Null(navigateTab);
            Assert.DoesNotContain(parent, group.FlattenedTabs);
        }

        [Fact]
        public void CloseTab_ConvertFirstChild_PromotesFirstChildAsParent()
        {
            OrionBackend.IntSettingOverrides.Value = new()
            {
                ["settings::tabs::closing_expanded_tab_behavior"] = 1,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? parent = vm.CreateNewTab("https://parent.com", "Parent");
            Assert.NotNull(parent);
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab child1 = MakeChildTab(group, parent, "https://child1.com", "Child1");
            BrowserTab child2 = MakeChildTab(group, parent, "https://child2.com", "Child2");
            BrowserTab child3 = MakeChildTab(group, parent, "https://child3.com", "Child3");

            _ = vm.CloseTab(parent);

            Assert.DoesNotContain(parent, group.FlattenedTabs);
            Assert.Contains(child1, group.Tabs);
            Assert.Contains(child2, child1.Children);
            Assert.Contains(child3, child1.Children);
        }

        private static MainWindowViewModel MakeSidebarViewModel() =>
            new(TestProfile) { TabLayout = TabLayout.vertical, ShowNestedVerticalTabs = true };

        private static OrionBackend.PersistedTab SavedTab(TabGroup group, BrowserTab tab) =>
            OrionBackend.GetTabs(group.Id).Single(t => t.Id == tab.Id);

        [Fact]
        public void CreateNewTab_WithOpener_NestsInOrderAndSavesTheParent()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab after = vm.CreateNewTab("https://b.com", "B")!;

            BrowserTab first = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener)!;
            BrowserTab second = vm.CreateNewTab("https://a.com/2", "2", activate: false, opener: opener)!;

            Assert.Equal([first, second], opener.Children);
            Assert.Equal(opener.Id, SavedTab(group, first).ParentTabId);
            Assert.Equal((second.Id, opener.Id, after.Id), OrionBackend.TabMoves[^1]);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, true)]
        public void CreateNewTab_WithOpener_StaysAtTopLevel_WhenNestingDoesNotApply(
            bool showNested, bool openerPinned)
        {
            var vm = new MainWindowViewModel(TestProfile) { ShowNestedVerticalTabs = showNested };
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            opener.IsPinned = openerPinned;

            BrowserTab tab = vm.CreateNewTab("https://a.com/1", "1", opener: opener)!;

            Assert.Empty(opener.Children);
            Assert.Contains(tab, vm.ActiveGroup!.Model.Tabs);
        }

        [Fact]
        public void CreateNewTab_WithOpener_NestsInTopTabsToo()
        {
            var vm = new MainWindowViewModel(TestProfile) { TabLayout = TabLayout.standard };
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;

            BrowserTab tab = vm.CreateNewTab("https://a.com/1", "1", opener: opener)!;

            Assert.Equal([tab], opener.Children);
        }

        [Fact]
        public void MoveTab_SavesTheNewParentAndNeighbour()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab nested = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener)!;
            BrowserTab other = vm.CreateNewTab("https://b.com", "B")!;

            vm.MoveTab(other, nested);
            Assert.Equal([other, nested], opener.Children);
            Assert.Equal((other.Id, opener.Id, nested.Id), OrionBackend.TabMoves[^1]);

            vm.MoveTab(other, null);
            Assert.Equal(other, group.Tabs[^1]);
            Assert.Equal((other.Id, 0L, 0L), OrionBackend.TabMoves[^1]);
        }

        [Fact]
        public void MoveTab_PinnedTab_SavesTheNextPinnedTab()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            BrowserTab first = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab second = vm.CreateNewTab("https://b.com", "B")!;
            first.IsPinned = second.IsPinned = true;

            vm.MoveTab(second, first);
            Assert.Equal((second.Id, 0L, first.Id), OrionBackend.TabMoves[^1]);

            vm.MoveTab(second, null);
            Assert.Equal((second.Id, 0L, 0L), OrionBackend.TabMoves[^1]);
        }

        [Fact]
        public void CreateNewTab_WithFoldedOpener_UnfoldsOnlyWhenActivated()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            _ = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener);
            vm.SetTabCollapsed(opener, true);
            Assert.True(SavedTab(group, opener).IsCollapsed);

            _ = vm.CreateNewTab("https://a.com/2", "2", activate: false, opener: opener);
            Assert.True(opener.IsCollapsed);

            _ = vm.CreateNewTab("https://a.com/3", "3", activate: true, opener: opener);
            Assert.False(opener.IsCollapsed);
            Assert.False(SavedTab(group, opener).IsCollapsed);
        }

        [Fact]
        public void CloseTab_LeavesChildrenInPlace_AndUndoNestsThemAgain()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab after = vm.CreateNewTab("https://b.com", "B")!;
            BrowserTab first = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener)!;
            BrowserTab second = vm.CreateNewTab("https://a.com/2", "2", activate: false, opener: opener)!;

            _ = vm.CloseTab(opener);
            Assert.Equal([first, second, after], group.Tabs.TakeLast(3));

            BrowserTab? restored = vm.UndoCloseTab();
            Assert.NotNull(restored);
            Assert.Equal([first, second], restored.Children);
            Assert.Equal(restored.Id, SavedTab(group, first).ParentTabId);
            Assert.Equal(restored.Id, SavedTab(group, second).ParentTabId);
        }

        [Fact]
        public void UndoCloseTab_NestedTab_GoesBackUnderItsParent()
        {
            MainWindowViewModel vm = MakeSidebarViewModel();
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab first = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener)!;
            BrowserTab second = vm.CreateNewTab("https://a.com/2", "2", activate: false, opener: opener)!;

            _ = vm.CloseTab(second);
            BrowserTab? restored = vm.UndoCloseTab();

            Assert.NotNull(restored);
            Assert.Equal([first, restored], opener.Children);
        }

        [Fact]
        public void CloseTab_ConvertFirstChild_SavesTheNewParent()
        {
            OrionBackend.IntSettingOverrides.Value = new()
            {
                ["settings::tabs::closing_expanded_tab_behavior"] = 1,
            };
            MainWindowViewModel vm = MakeSidebarViewModel();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab opener = vm.CreateNewTab("https://a.com", "A")!;
            BrowserTab first = vm.CreateNewTab("https://a.com/1", "1", activate: false, opener: opener)!;
            BrowserTab second = vm.CreateNewTab("https://a.com/2", "2", activate: false, opener: opener)!;

            _ = vm.CloseTab(opener);

            Assert.Equal(0, SavedTab(group, first).ParentTabId);
            Assert.Equal(first.Id, SavedTab(group, second).ParentTabId);
        }

        [Fact]
        public void CloseTab_ReturnsToLastActiveTab_ByDefault()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab first = vm.ActiveGroup!.Model.Tabs[0];
            BrowserTab? second = vm.CreateNewTab("https://second.com");
            BrowserTab? third = vm.CreateNewTab("https://third.com");
            Assert.NotNull(second);
            Assert.NotNull(third);
            vm.SwitchToTab(first);

            _ = vm.CloseTab(first);

            Assert.Equal(third, vm.ActiveTab);
        }

        [Fact]
        public void CloseTab_ActivatesNextTab_WhenReturnToLastActiveDisabled()
        {
            OrionBackend.BoolSettingOverrides.Value = new()
            {
                ["settings::tabs::return_to_last_active_tab_when_closing_current_tab"] = false,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab first = vm.ActiveGroup!.Model.Tabs[0];
            BrowserTab? second = vm.CreateNewTab("https://second.com");
            BrowserTab? third = vm.CreateNewTab("https://third.com");
            Assert.NotNull(second);
            Assert.NotNull(third);
            vm.SwitchToTab(first);

            _ = vm.CloseTab(first);

            Assert.Equal(second, vm.ActiveTab);
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_False_ByDefault()
        {
            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://example.com");

            Assert.False(vm.ShouldOpenBookmarkInNewTab());
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_True_WhenEnabledOnWebsiteTab()
        {
            OrionBackend.BoolSettingOverrides.Value = new()
            {
                ["settings::browsing::open_bookmarks_in_new_tabs"] = true,
            };

            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("https://example.com");

            Assert.True(vm.ShouldOpenBookmarkInNewTab());
        }

        [Theory]
        [InlineData(VirtualKeyModifiers.None, null)]
        [InlineData(VirtualKeyModifiers.Control, OrionBackend.OpenDisposition.NewBackgroundTab)]
        [InlineData(VirtualKeyModifiers.Shift, OrionBackend.OpenDisposition.NewWindow)]
        [InlineData(VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            OrionBackend.OpenDisposition.NewForegroundTab)]
        public void BookmarkGestureDisposition_MapsModifiers(
            VirtualKeyModifiers modifiers, OrionBackend.OpenDisposition? expected)
        {
            Assert.Equal(expected, MainWindowViewModel.BookmarkGestureDisposition(modifiers));
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_True_WhenActiveTabPinned()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab = vm.CreateNewTab("https://example.com");
            Assert.NotNull(tab);
            tab.IsPinned = true;

            Assert.True(vm.ShouldOpenBookmarkInNewTab());
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_True_WhenPinnedTabOnStartPage()
        {
            OrionBackend.BoolSettingOverrides.Value = new()
            {
                ["settings::browsing::open_bookmarks_in_new_tabs"] = true,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab = vm.CreateNewTab(BrowserTab.StartPageUrl);
            Assert.NotNull(tab);
            tab.IsPinned = true;

            Assert.True(vm.ShouldOpenBookmarkInNewTab());
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_False_WhenEnabledOnBlankTab()
        {
            OrionBackend.BoolSettingOverrides.Value = new()
            {
                ["settings::browsing::open_bookmarks_in_new_tabs"] = true,
            };

            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab("about:blank");

            Assert.False(vm.ShouldOpenBookmarkInNewTab());
        }

        [Fact]
        public void ShouldOpenBookmarkInNewTab_False_WhenEnabledOnStartPage()
        {
            OrionBackend.BoolSettingOverrides.Value = new()
            {
                ["settings::browsing::open_bookmarks_in_new_tabs"] = true,
            };

            var vm = new MainWindowViewModel(TestProfile);
            _ = vm.CreateNewTab(BrowserTab.StartPageUrl);

            Assert.False(vm.ShouldOpenBookmarkInNewTab());
        }

        [Fact]
        public void CloseTab_NoChildren_IgnoresClosingBehaviorSetting()
        {
            OrionBackend.IntSettingOverrides.Value = new()
            {
                ["settings::tabs::closing_expanded_tab_behavior"] = 1,
            };

            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? tab = vm.CreateNewTab("https://solo.com", "Solo");
            Assert.NotNull(tab);
            int countBefore = vm.ActiveGroup!.Model.Tabs.Count;

            _ = vm.CloseTab(tab);

            Assert.Equal(countBefore - 1, vm.ActiveGroup.Model.Tabs.Count);
        }

        /// <summary>
        /// Opens a pinned tab in <paramref name="vm"/>; with <paramref name="sharedId"/>
        /// it is another window's copy of that saved pin.
        /// </summary>
        private static BrowserTab OpenPinnedTab(MainWindowViewModel vm, long sharedId = 0)
        {
            BrowserTab? tab = vm.CreateNewTab("https://pinned.com", "Pinned");
            Assert.NotNull(tab);
            if (sharedId != 0)
                tab.Id = sharedId;
            tab.IsPinned = true;
            return tab;
        }

        [Fact]
        public void ResetTabToStartPage_ResetsPinnedCopiesInOtherWindows()
        {
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            BrowserTab pinnedA = OpenPinnedTab(windowA);
            BrowserTab pinnedB = OpenPinnedTab(windowB, pinnedA.Id);
            BrowserTab? otherB = windowB.CreateNewTab("https://other.com", "Other");
            Assert.NotNull(otherB);
            List<BrowserTab> resetInB = [];
            windowB.TabResetToStartPage += resetInB.Add;

            Assert.True(windowA.ResetTabToStartPage(pinnedA));

            Assert.Equal(BrowserTab.StartPageUrl, pinnedA.Url);
            Assert.Equal(BrowserTab.StartPageUrl, pinnedB.Url);
            Assert.Equal(pinnedA.Title, pinnedB.Title);
            Assert.Equal([pinnedB], resetInB);
            Assert.Equal("https://other.com", otherB.Url);
            Assert.Contains(OrionBackend.GetTabs(windowA.ActiveGroup!.Model.Id),
                t => t.Id == pinnedA.Id && t.Uri == BrowserTab.StartPageUrl && t.Name == pinnedA.Title);
        }

        [Fact]
        public void ResetTabToStartPage_SaveFailure_LeavesTabsUnchanged()
        {
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            BrowserTab pinnedA = OpenPinnedTab(windowA);
            BrowserTab pinnedB = OpenPinnedTab(windowB, pinnedA.Id);
            int resetInB = 0;
            windowB.TabResetToStartPage += _ => resetInB++;

            OrionBackend.FailUpdateTabUriAndName.Value = true;
            bool reset;
            try
            {
                reset = windowA.ResetTabToStartPage(pinnedA);
            }
            finally
            {
                OrionBackend.FailUpdateTabUriAndName.Value = false;
            }

            Assert.False(reset);
            Assert.Equal("https://pinned.com", pinnedA.Url);
            Assert.Equal("https://pinned.com", pinnedB.Url);
            Assert.Equal(0, resetInB);
        }

        [Fact]
        public void ResetTabToStartPage_PrivateWindowNotNotified()
        {
            var regular = new MainWindowViewModel(TestProfile);
            var privateWindow = new MainWindowViewModel(TestProfile, isPrivate: true);
            BrowserTab pinned = OpenPinnedTab(regular);
            int resetInPrivate = 0;
            privateWindow.TabResetToStartPage += _ => resetInPrivate++;

            Assert.True(regular.ResetTabToStartPage(pinned));

            Assert.Equal(0, resetInPrivate);
        }

        [Fact]
        public void ForceClosePinnedTab_RemovesPeerCopiesAfterDelete()
        {
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            BrowserTab pinnedA = OpenPinnedTab(windowA);
            BrowserTab pinnedB = OpenPinnedTab(windowB, pinnedA.Id);

            _ = windowA.CloseTab(pinnedA, out _, force: true);

            Assert.DoesNotContain(pinnedA, windowA.ActiveGroup!.Model.FlattenedTabs);
            Assert.DoesNotContain(pinnedB, windowB.ActiveGroup!.Model.FlattenedTabs);
        }

        [Fact]
        public void ForceClosePinnedTab_InSharedSavedGroup_CleansUpPeerWindow()
        {
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            TabGroupViewModel savedA = windowA.CreateTabGroup();
            BrowserTab pinned = OpenPinnedTab(windowA);
            Assert.Contains(pinned, savedA.Model.FlattenedTabs);

            // Window B shows the same saved group (one shared model) with the
            // pinned tab selected and its own native-view wrapper.
            windowB.SelectTabGroup(savedA.Model);
            TabGroupViewModel savedB = windowB.ActiveGroup!;
            Assert.Same(savedA.Model, savedB.Model);
            savedB.ActiveTab = pinned;
            _ = windowB.GetOrCreateTabViewModel(pinned);

            _ = windowA.CloseTab(pinned, out _, force: true);

            Assert.DoesNotContain(pinned, savedB.Model.FlattenedTabs);
            Assert.NotSame(pinned, savedB.ActiveTab);
            Assert.Null(windowB.FindTabViewModel(pinned));
        }

        [Fact]
        public void UndoCloseTab_AfterForceClosePinnedTab_RestoresPinInEveryWindow()
        {
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            BrowserTab pinnedA = OpenPinnedTab(windowA);
            _ = OpenPinnedTab(windowB, pinnedA.Id);

            _ = windowA.CloseTab(pinnedA, out _, force: true);
            BrowserTab? restored = windowA.UndoCloseTab();

            Assert.NotNull(restored);
            Assert.True(restored.IsPinned);
            Assert.Equal("https://pinned.com", restored.Url);
            Assert.Equal(restored, windowA.ActiveGroup!.ActiveTab);
            Assert.Same(restored, windowA.ActiveGroup.Model.Tabs[0]);
            BrowserTab copyB = windowB.ActiveGroup!.Model.Tabs[0];
            Assert.True(copyB.IsPinned);
            Assert.Equal(restored.Id, copyB.Id);
            Assert.Equal("https://pinned.com", copyB.Url);
        }

        [Fact]
        public void UndoCloseTab_RestoresPinAndRegularTabNewestFirst()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(regular);

            _ = vm.CloseTab(pinned, out _, force: true);
            _ = vm.CloseTab(regular);

            BrowserTab? first = vm.UndoCloseTab();
            BrowserTab? second = vm.UndoCloseTab();

            Assert.NotNull(first);
            Assert.Equal("https://regular.com", first.Url);
            Assert.False(first.IsPinned);
            Assert.NotNull(second);
            Assert.Equal("https://pinned.com", second.Url);
            Assert.True(second.IsPinned);
        }

        [Fact]
        public void UndoCloseTab_PinClosedLast_ComesBackFirst()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(regular);

            _ = vm.CloseTab(regular);
            _ = vm.CloseTab(pinned, out _, force: true);

            BrowserTab? first = vm.UndoCloseTab();
            BrowserTab? second = vm.UndoCloseTab();

            Assert.NotNull(first);
            Assert.True(first.IsPinned);
            Assert.NotNull(second);
            Assert.Equal("https://regular.com", second.Url);
        }

        [Fact]
        public void UndoCloseTab_RestoresPinAmongPinsBetweenRegularTabs()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab? pinA = vm.CreateNewTab("https://a.com", "A");
            BrowserTab? pinB = vm.CreateNewTab("https://b.com", "B");
            Assert.NotNull(pinA);
            Assert.NotNull(pinB);
            pinA.IsPinned = true;
            pinB.IsPinned = true;

            _ = vm.CloseTab(pinB, out _, force: true);
            BrowserTab? restored = vm.UndoCloseTab();

            Assert.NotNull(restored);
            List<BrowserTab> pinned = [.. vm.ActiveGroup!.Model.Tabs.Where(t => t.IsPinned)];
            Assert.Equal(["https://a.com", "https://b.com"], pinned.Select(t => t.Url));
        }

        [Fact]
        public void UndoCloseTab_FailedPinRestore_FallsBackToRegularUndoAndKeepsPin()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(regular);

            _ = vm.CloseTab(regular);
            _ = vm.CloseTab(pinned, out _, force: true);

            BrowserTab? first;
            OrionBackend.FailUpdateTabPinned.Value = true;
            try
            {
                first = vm.UndoCloseTab();
            }
            finally
            {
                OrionBackend.FailUpdateTabPinned.Value = false;
            }
            BrowserTab? second = vm.UndoCloseTab();

            Assert.NotNull(first);
            Assert.Equal("https://regular.com", first.Url);
            Assert.NotNull(second);
            Assert.True(second.IsPinned);
            Assert.Equal("https://pinned.com", second.Url);
        }

        [Fact]
        public void UndoCloseTab_PendingPinRow_IsNotRestoredAsRegularTab()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(regular);

            _ = vm.CloseTab(regular);
            _ = vm.CloseTab(pinned, out _, force: true);

            BrowserTab? first;
            OrionBackend.FailUpdateTabPinned.Value = true;
            OrionBackend.FailDeleteTabs.Value = true;
            try
            {
                first = vm.UndoCloseTab();
            }
            finally
            {
                OrionBackend.FailUpdateTabPinned.Value = false;
                OrionBackend.FailDeleteTabs.Value = false;
            }

            Assert.NotNull(first);
            Assert.Equal("https://regular.com", first.Url);
            Assert.DoesNotContain(vm.ActiveGroup!.Model.FlattenedTabs, t => t.Url == "https://pinned.com");

            BrowserTab? second = vm.UndoCloseTab();
            Assert.NotNull(second);
            Assert.True(second.IsPinned);
            Assert.Single(vm.ActiveGroup.Model.FlattenedTabs, t => t.Url == "https://pinned.com");
        }

        [Fact]
        public void UndoCloseTab_FailedRegularUndo_StillRestoresItBeforeOlderPin()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(regular);

            _ = vm.CloseTab(pinned, out _, force: true);
            _ = vm.CloseTab(regular);

            BrowserTab? failed;
            OrionBackend.FailUndoRedoTabSteps.Value = true;
            try
            {
                failed = vm.UndoCloseTab();
            }
            finally
            {
                OrionBackend.FailUndoRedoTabSteps.Value = false;
            }
            BrowserTab? first = vm.UndoCloseTab();
            BrowserTab? second = vm.UndoCloseTab();

            Assert.Null(failed);
            Assert.NotNull(first);
            Assert.Equal("https://regular.com", first.Url);
            Assert.NotNull(second);
            Assert.True(second.IsPinned);
        }

        [Fact]
        public void CloseTab_UnsavedUndoStep_DoesNotHideOlderPin()
        {
            var vm = new MainWindowViewModel(TestProfile);
            BrowserTab pinned = OpenPinnedTab(vm);
            BrowserTab? older = vm.CreateNewTab("https://older.com", "Older");
            BrowserTab? regular = vm.CreateNewTab("https://regular.com", "Regular");
            Assert.NotNull(older);
            Assert.NotNull(regular);

            _ = vm.CloseTab(older);
            _ = vm.CloseTab(pinned, out _, force: true);
            OrionBackend.FailUndoRedoTabSteps.Value = true;
            try
            {
                _ = vm.CloseTab(regular);
            }
            finally
            {
                OrionBackend.FailUndoRedoTabSteps.Value = false;
            }

            BrowserTab? restored = vm.UndoCloseTab();

            Assert.NotNull(restored);
            Assert.True(restored.IsPinned);
            Assert.Equal("https://pinned.com", restored.Url);
        }

        [Fact]
        public void ForceClosePinnedTab_FailedDelete_KeepsEveryCopy()
        {
            OrionBackend.FailDeleteTabs.Value = true;
            var windowA = new MainWindowViewModel(TestProfile);
            var windowB = new MainWindowViewModel(TestProfile);
            BrowserTab pinnedA = OpenPinnedTab(windowA);
            BrowserTab pinnedB = OpenPinnedTab(windowB, pinnedA.Id);

            _ = windowA.CloseTab(pinnedA, out _, force: true);

            Assert.Contains(pinnedA, windowA.ActiveGroup!.Model.FlattenedTabs);
            Assert.Contains(pinnedB, windowB.ActiveGroup!.Model.FlattenedTabs);
        }
    }
}
