using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Orion
{
    // Not in parallel with the other view-model tests: they reset the same static state.
    [Collection("MainWindowViewModel shared state")]
    public class DoneTabsTests : IDisposable
    {
        private const string DoneTabsKey = "settings::tabs::done_tab_ids";
        private static Profile TestProfile => new() { Id = 1, Name = "Test", IsDefault = true };

        private readonly Dictionary<string, string> _settings = [];

        public DoneTabsTests()
        {
            MainWindowViewModel.ResetSharedState();
            OrionBackend.ResetStubState();
        }

        public void Dispose()
        {
            MainWindowViewModel.ResetSharedState();
            OrionBackend.ResetStubState();
        }

        /// <summary>
        /// A window whose settings go to <see cref="_settings"/>. The store is
        /// installed here, in the test's own execution context: a value set in
        /// the constructor might not reach it.
        /// </summary>
        private MainWindowViewModel OpenWindow(List<OrionBackend.PersistedTabGroup>? groups = null, bool isPrivate = false)
        {
            OrionBackend.StringSettings.Value = _settings;
            return new MainWindowViewModel(TestProfile, groups, isPrivate);
        }

        [Fact]
        public void MarkTabDone_KeepsTheTabAndShowsAnother()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab first = vm.ActiveTab!;
            BrowserTab tab = vm.CreateNewTab("https://a.example")!;

            vm.MarkTabDone(tab);

            Assert.True(tab.IsDone);
            Assert.True(tab.IsHibernated);
            Assert.Contains(tab, vm.ActiveGroup!.Model.Tabs);
            Assert.Equal(first, vm.ActiveTab);
        }

        [Fact]
        public void MarkTabDone_OnlyOpenTab_OpensANewTab()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab only = vm.ActiveTab!;

            vm.MarkTabDone(only);

            Assert.True(only.IsDone);
            Assert.Equal(2, vm.ActiveGroup!.Model.Tabs.Count);
            Assert.NotEqual(only, vm.ActiveTab);
            Assert.False(vm.ActiveTab!.IsDone);
        }

        [Fact]
        public void MarkTabDone_BackgroundTab_KeepsTheActiveOne()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab background = vm.ActiveTab!;
            BrowserTab active = vm.CreateNewTab("https://a.example")!;

            vm.MarkTabDone(background);

            Assert.True(background.IsDone);
            Assert.Equal(active, vm.ActiveTab);
        }

        [Fact]
        public void MarkTabDone_PinnedTab_DoesNothing()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab tab = vm.CreateNewTab("https://a.example")!;
            tab.IsPinned = true;

            vm.MarkTabDone(tab);

            Assert.False(tab.IsDone);
        }

        [Fact]
        public void SwitchToTab_DoneTab_BringsItBack()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab tab = vm.CreateNewTab("https://a.example")!;
            vm.MarkTabDone(tab);
            Assert.Equal($"{tab.Id}", _settings[DoneTabsKey]);

            vm.SwitchToTab(tab);

            Assert.False(tab.IsDone);
            Assert.Equal(tab, vm.ActiveTab);
            Assert.Equal("", _settings[DoneTabsKey]);
        }

        [Fact]
        public void UnmarkTabDone_DoesNotOpenTheTab()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab first = vm.ActiveTab!;
            BrowserTab tab = vm.CreateNewTab("https://a.example")!;
            vm.MarkTabDone(tab);

            vm.UnmarkTabDone(tab);

            Assert.False(tab.IsDone);
            Assert.Equal(first, vm.ActiveTab);
        }

        [Fact]
        public void CloseTab_SkipsDoneTabsWhenPickingTheNextOne()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab first = vm.ActiveTab!;
            BrowserTab closing = vm.CreateNewTab("https://a.example")!;
            BrowserTab done = vm.CreateNewTab("https://b.example")!;
            vm.SwitchToTab(closing);
            vm.MarkTabDone(done);

            _ = vm.CloseTab(closing);

            Assert.Equal(first, vm.ActiveTab);
            Assert.True(done.IsDone);
        }

        [Fact]
        public void CloseTab_OnlyDoneTabsLeft_BringsOneBack()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab done = vm.ActiveTab!;
            BrowserTab last = vm.CreateNewTab("https://a.example")!;
            vm.MarkTabDone(done);

            Assert.False(vm.CloseTab(last));

            Assert.Equal(done, vm.ActiveTab);
            Assert.False(done.IsDone);
        }

        [Fact]
        public void CloseDoneTabs_ClosesOnlyThose()
        {
            MainWindowViewModel vm = OpenWindow();
            BrowserTab open = vm.ActiveTab!;
            BrowserTab a = vm.CreateNewTab("https://a.example")!;
            BrowserTab b = vm.CreateNewTab("https://b.example")!;
            vm.MarkTabDone(a);
            vm.MarkTabDone(b);

            vm.CloseDoneTabs();

            Assert.Equal(open, Assert.Single(vm.ActiveGroup!.Model.Tabs));
            Assert.Equal(open, vm.ActiveTab);
            Assert.Equal("", _settings[DoneTabsKey]);
            Assert.Equal(open.Id, Assert.Single(OrionBackend.GetTabs(vm.ActiveGroup.Model.Id)).Id);
        }

        [Fact]
        public void DoneTabs_SurviveARestart()
        {
            MainWindowViewModel vm = OpenWindow();
            TabGroup group = vm.ActiveGroup!.Model;
            BrowserTab done = vm.ActiveTab!;
            BrowserTab open = vm.CreateNewTab("https://a.example")!;
            vm.MarkTabDone(done);

            MainWindowViewModel.ResetSharedState();
            // No selected tab was saved: the first one in the list is done.
            MainWindowViewModel restarted = OpenWindow(
                [new OrionBackend.PersistedTabGroup(group.Id, 1, "", true, 0, true, false)]);

            Assert.True(restarted.ActiveGroup!.Model.Tabs.Single(t => t.Id == done.Id).IsDone);
            Assert.Equal(open.Id, restarted.ActiveTab!.Id);
            Assert.False(restarted.ActiveTab.IsDone);
        }

        [Fact]
        public void MarkTabDone_SharedSpace_OtherWindowLeavesTheTabToo()
        {
            MainWindowViewModel vm = OpenWindow();
            TabGroup shared = vm.CreateTabGroup().Model;
            BrowserTab only = vm.ActiveTab!;
            MainWindowViewModel other = OpenWindow();
            other.SelectTabGroup(shared);
            Assert.Equal(only, other.ActiveTab);

            vm.MarkTabDone(only);

            Assert.True(only.IsDone);
            Assert.NotEqual(only, vm.ActiveTab);
            Assert.Equal(vm.ActiveTab, other.ActiveTab);
            Assert.Equal(2, shared.Tabs.Count);
        }

        [Fact]
        public void RedoCloseTab_ForgetsTheMark()
        {
            MainWindowViewModel vm = OpenWindow();
            _ = vm.CloseTab(vm.CreateNewTab("https://a.example")!);
            BrowserTab restored = vm.UndoCloseTab()!;
            vm.MarkTabDone(restored);
            Assert.Equal($"{restored.Id}", _settings[DoneTabsKey]);

            vm.RedoCloseTab();

            Assert.DoesNotContain(restored, vm.ActiveGroup!.Model.Tabs);
            Assert.Equal("", _settings[DoneTabsKey]);
        }

        [Fact]
        public void PrivateWindow_SavesNothing()
        {
            MainWindowViewModel vm = OpenWindow(isPrivate: true);
            BrowserTab tab = vm.CreateNewTab("https://a.example")!;

            vm.MarkTabDone(tab);
            vm.CloseDoneTabs();

            Assert.DoesNotContain(DoneTabsKey, _settings.Keys);
        }
    }
}
