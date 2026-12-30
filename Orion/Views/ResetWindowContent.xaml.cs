using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;

namespace Orion
{
    public sealed partial class ResetWindowContent : UserControl
    {
        internal UIElement TitleBarElement => AppTitleBar;
        internal Window? ParentWindow { get; set; }

        public ResetWindowContent()
        {
            InitializeComponent();
            ThemeService.Register(this);
            // These files belong to the Blink engine (SiteDataCleanup).
            if (!OrionBackend.IsBlinkEngine)
                SiteDataPanel.Visibility = Visibility.Collapsed;
        }

        private ResetItems SelectedItems =>
            Selected(ClearHistoryCheck, ResetItems.History)
            | Selected(RemoveBookmarksCheck, ResetItems.Bookmarks)
            | Selected(RemoveReadingListCheck, ResetItems.ReadingList)
            | Selected(RemoveSnapshotsCheck, ResetItems.Snapshots)
            | Selected(RemoveDownloadsCheck, ResetItems.Downloads)
            | Selected(RemovePasswordsCheck, ResetItems.Passwords)
            | Selected(ResetSettingsCheck, ResetItems.Settings);

        private SiteData SelectedSiteData =>
            Selected(RemoveCookiesCheck, SiteData.Cookies)
            | Selected(EmptyCacheCheck, SiteData.Cache)
            | Selected(EmptyStorageCheck, SiteData.Storage);

        private static ResetItems Selected(CheckBox box, ResetItems item) =>
            box.IsChecked == true ? item : ResetItems.None;

        private static SiteData Selected(CheckBox box, SiteData kind) =>
            box.IsChecked == true ? kind : SiteData.None;

        private bool NeedsRestart =>
            SelectedSiteData != SiteData.None || (SelectedItems & ResetItems.Settings) != 0;

        /// <summary>Null deletes items of any age.</summary>
        private DateTimeOffset? Before => AgeCombo.SelectedIndex switch
        {
            1 => DateTimeOffset.UtcNow.AddDays(-1),
            2 => DateTimeOffset.UtcNow.AddDays(-7),
            3 => DateTimeOffset.UtcNow.AddMonths(-1),
            4 => DateTimeOffset.UtcNow.AddYears(-1),
            _ => null,
        };

        private void Item_Changed(object sender, RoutedEventArgs e)
        {
            ResetButton.IsEnabled = SelectedItems != ResetItems.None || SelectedSiteData != SiteData.None;
            RestartNote.Visibility = NeedsRestart ? Visibility.Visible : Visibility.Collapsed;
            ChromiumHistoryNote.Visibility = ClearHistoryCheck.IsChecked == true && OrionBackend.IsBlinkEngine
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => ParentWindow?.Close();

        private async void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            // Read the choices before anything can change them.
            long profileId = OrionBackend.GetCurrentProfileId();
            ResetItems items = SelectedItems;
            SiteData siteData = SelectedSiteData;
            ResetButton.IsEnabled = false;
            CancelButton.IsEnabled = false;

            ResetItems failed = OrionBackend.ResetProfileData(profileId, items, Before);

            // Chromium keeps its own list of visited pages next to Orion's.
            if ((items & ResetItems.History) != 0 && OrionBackend.IsBlinkEngine)
                siteData |= SiteData.History;
            bool scheduled = SiteDataCleanup.Schedule(profileId, siteData);
            bool restart = (items & ResetItems.Settings) != 0 || (scheduled && (siteData & ~SiteData.History) != 0);

            HistoryChanged.Notify();
            BookmarksChanged.Notify();
            ReadingListChanged.Notify();
            if ((items & ResetItems.Passwords) != 0)
                LibraryWindow.ReloadPasswordsIfOpen();

            List<string> left = Describe(failed);
            if (!scheduled)
                left.Add(siteData == SiteData.History ? "Chromium's copy of the history" : "site data");
            if (left.Count > 0)
            {
                _ = await PopupDialog.ShowMessageAsync(this, "Some items couldn't be deleted",
                    $"Orion couldn't delete: {string.Join(", ", left)}. Try again after a restart.");
            }

            if (restart)
            {
                // The search engine is a setting, and its default isn't one
                // the user picked, so ask again like a new profile does.
                bool settingsWereReset = (items & ~failed & ResetItems.Settings) != 0;
                if (settingsWereReset)
                    MainWindowContent.MarkSearchChoicePending(profileId);
                // Once this click is over: quitting closes this window, and WinUI
                // can crash when a window goes away under its own click.
                _ = DispatcherQueue.TryEnqueue(() => MainWindow.Restart(settingsWereReset));
            }
            else
            {
                ParentWindow?.Close();
            }
        }

        private static List<string> Describe(ResetItems items)
        {
            var names = new List<string>();
            foreach ((ResetItems item, string name) in new[]
            {
                (ResetItems.History, "history"),
                (ResetItems.Bookmarks, "bookmarks"),
                (ResetItems.ReadingList, "reading list"),
                (ResetItems.Snapshots, "session snapshot"),
                (ResetItems.Downloads, "downloads list"),
                (ResetItems.Passwords, "saved passwords"),
                (ResetItems.Settings, "settings"),
            })
            {
                if ((items & item) != 0)
                    names.Add(name);
            }
            return names;
        }
    }
}
