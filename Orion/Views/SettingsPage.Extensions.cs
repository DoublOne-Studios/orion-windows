using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Orion
{
    public sealed partial class SettingsPage
    {
        private readonly ObservableCollection<ExtensionEntry> _installedExtensions = [];

        private void LoadExtensionsSettings()
        {
            _isLoadingSettings = true;

            // Under Blink the WebKit extension runtime has no engine side, so
            // its catalog and installed list would only offer installs that
            // silently do nothing. Blink gets Chromium's own system instead.
            bool blink = OrionBackend.IsBlinkEngine;
            ChromeExtensionsCard.Visibility = blink ? Visibility.Visible : Visibility.Collapsed;
            Visibility webKitOnly = blink ? Visibility.Collapsed : Visibility.Visible;
            ExtensionCatalogCard.Visibility = webKitOnly;
            WebKitInstalledHeader.Visibility = webKitOnly;
            WebKitInstalledCard.Visibility = webKitOnly;
            if (blink)
            {
                ChromeExtensionsCheckBox.IsChecked = ChromeExtensions.IsEnabledInSettings(ProfileId);
                // Both need this launch to run in Chrome style; until the
                // restart the store can't install and the page doesn't exist.
                bool canManage = ChromeExtensions.CanManageIn(MainViewModel!);
                ChromeExtensionsStoreRow.IsEnabled = canManage;
                ChromeExtensionsManageRow.IsEnabled = canManage;
                ChromeExtensionsPrivateNote.Visibility = MainViewModel!.IsPrivate ? Visibility.Visible : Visibility.Collapsed;
                _isLoadingSettings = false;
                return;
            }

            _installedExtensions.Clear();
            List<ExtensionEntry> extensions = OrionBackend.GetInstalledExtensions(MainViewModel!.ActiveProfileId);
            foreach (ExtensionEntry ext in extensions)
                _installedExtensions.Add(ext);

            InstalledExtensionsList.ItemsSource = _installedExtensions;
            NoExtensionsText.Visibility = _installedExtensions.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            _isLoadingSettings = false;
        }

        private void ExtensionToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings)
                return;

            if (sender is ToggleSwitch toggle && toggle.DataContext is ExtensionEntry ext)
                OrionBackend.SetExtensionEnabled(ext.Id, toggle.IsOn);
        }

        private void UninstallExtension_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string extensionId)
            {
                OrionBackend.UninstallExtension(extensionId);
                LoadExtensionsSettings();
            }
        }

        private void ChromeExtensions_Changed(object _sender, RoutedEventArgs _e)
        {
            SaveBool(ChromeExtensions.SettingKey, ChromeExtensions.SettingRealm, ChromeExtensions.SettingKeyName,
                ChromeExtensionsCheckBox.IsChecked == true, false);
        }

        private void OpenChromeWebStore_Click(object sender, RoutedEventArgs e) =>
            _ = MainViewModel?.CreateNewTab(ChromeExtensions.WebStoreUrl);

        private void ManageChromeExtensions_Click(object sender, RoutedEventArgs e) =>
            _ = MainViewModel?.CreateNewTab(ChromeExtensions.ManageUrl);

        private void OpenPopularExtensions_Click(object sender, RoutedEventArgs e)
        {
            PopularExtensionsWindow.Show(profileId: MainViewModel!.ActiveProfileId);
        }
    }
}
