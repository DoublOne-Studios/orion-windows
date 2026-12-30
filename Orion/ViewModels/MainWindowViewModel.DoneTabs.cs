using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// Mark as Done: a done tab stays in the list, crossed out and with its
    /// page unloaded, until it is opened again or closed.
    /// </summary>
    public partial class MainWindowViewModel
    {
        private const string DoneTabsRealm = "settings::tabs";
        private const string DoneTabsKeyName = "done_tab_ids";
        private const string DoneTabsKey = DoneTabsRealm + "::" + DoneTabsKeyName;

        /// <summary>
        /// Saved IDs of the done tabs, per profile. The core's tab rows have no
        /// field for it, so the IDs are kept in a setting.
        /// </summary>
        private static readonly Dictionary<long, HashSet<long>> _doneTabIdsByProfile = [];

        /// <summary>
        /// Tells the other windows (sender, tab) that a tab was marked as done:
        /// windows showing the same saved space share its tabs.
        /// </summary>
        private static event Action<MainWindowViewModel, BrowserTab>? SharedTabMarkedDone;

        private HashSet<long> DoneTabIds
        {
            get
            {
                if (!_doneTabIdsByProfile.TryGetValue(_profileId, out HashSet<long>? ids))
                {
                    ids = [];
                    string saved = OrionBackend.GetStringSetting(_profileId, DoneTabsKey, DoneTabsRealm, DoneTabsKeyName, "");
                    foreach (string part in saved.Split(','))
                    {
                        if (long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
                            _ = ids.Add(id);
                    }
                    _doneTabIdsByProfile[_profileId] = ids;
                }
                return ids;
            }
        }

        private void SaveDoneTabIds() =>
            OrionBackend.SetStringSetting(_profileId, DoneTabsKey, DoneTabsRealm, DoneTabsKeyName,
                string.Join(',', DoneTabIds.Select(id => id.ToString(CultureInfo.InvariantCulture))), "");

        /// <summary>
        /// Drops closed tabs' IDs. The database hands a deleted row's ID out
        /// again, so one left behind could cross out a new tab.
        /// </summary>
        private void ForgetDoneTabs(params IEnumerable<long> ids)
        {
            // Private tabs have no saved row, and must not write.
            if (IsPrivate)
                return;
            bool changed = false;
            foreach (long id in ids)
                changed |= DoneTabIds.Remove(id);
            if (changed)
                SaveDoneTabIds();
        }

        /// <summary>
        /// Crosses a tab out and unloads its page. If it was the active tab,
        /// another open one takes over, or a new tab when none is left.
        /// </summary>
        public void MarkTabDone(BrowserTab tab)
        {
            if (ActiveGroup is not { } group || tab.IsPinned || tab.IsDone || !group.Model.TabExists(tab))
                return;

            // First, so that the tab isn't its own successor.
            tab.IsDone = true;
            if (tab.Id != 0 && !IsPrivate && DoneTabIds.Add(tab.Id))
                SaveDoneTabIds();

            LeaveDoneTab(tab);
            SharedTabMarkedDone?.Invoke(this, tab);
            tab.IsHibernated = true;
        }

        private void OnSharedTabMarkedDone(MainWindowViewModel sender, BrowserTab tab)
        {
            if (sender != this)
                LeaveDoneTab(tab);
        }

        /// <summary>Moves this window off a tab that was just marked as done, and unloads its page here.</summary>
        private void LeaveDoneTab(BrowserTab tab)
        {
            bool returnToLastActive = OrionBackend.GetBoolSetting(_profileId,
                "settings::tabs::return_to_last_active_tab_when_closing_current_tab", "settings::tabs",
                "return_to_last_active_tab_when_closing_current_tab", true);
            foreach (TabGroupViewModel group in TabGroups)
            {
                if (group.ActiveTab != tab)
                    continue;
                if (group.NextOpenTab(tab, returnToLastActive) is { } next)
                    group.ActiveTab = next;
                else if (group == ActiveGroup)
                    _ = CreateNewTab(ResolveNewTabUrl());
            }
            RetireTabView(tab);
        }

        /// <summary>Takes the mark off again, without opening the tab.</summary>
        public void UnmarkTabDone(BrowserTab tab)
        {
            if (!tab.IsDone)
                return;
            tab.IsDone = false;
            ForgetDoneTabs(tab.Id);
        }

        /// <summary>
        /// Closes the active space's done tabs. They go to Recently Closed;
        /// tabs nested under them move up a level.
        /// </summary>
        public void CloseDoneTabs()
        {
            if (ActiveGroup is not { } group)
                return;

            BrowserTab[] done = [.. group.Model.FlattenedTabs.Where(t => t.IsDone && t != group.ActiveTab)];
            foreach (BrowserTab tab in done)
            {
                group.Model.RemoveTab(tab);
                DisposeTabViewModel(tab);
                if (!IsPrivate)
                    OrionBackend.CreateRecentlyClosedTab(_profileId, tab.Title, tab.Url);
            }

            long[] ids = [.. done.Where(t => t.Id != 0).Select(t => t.Id)];
            if (ids.Length > 0)
                OrionBackend.DeleteTabs(ids);
            ForgetDoneTabs(ids);
        }

        /// <summary>The tab on screen is never a done one: showing it brings it back.</summary>
        private void ReviveActiveTab()
        {
            if (ActiveTab is { } tab)
                UnmarkTabDone(tab);
        }
    }
}
