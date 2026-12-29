using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;

namespace Orion
{
    public sealed partial class SettingsPage
    {
        private record WebsiteSettingDef(string Key, string KeyName, int DefaultValue, (string Label, int Value)[] Options);

        private static readonly Dictionary<string, WebsiteSettingDef> _websiteSettings = new()
        {
            ["Pop-up Windows"] = new("settings::websites::popup_windows_default_setting_for_all_websites",
                "popup_windows_default_setting_for_all_websites", 2,
                [("Block and Notify", 3), ("Block", 2), ("Allow", 1)]),
            ["Camera"] = new("settings::websites::camera_default_setting_for_all_websites",
                "camera_default_setting_for_all_websites", 1,
                [("Ask", 1), ("Allow", 3), ("Deny", 2)]),
            ["Microphone"] = new("settings::websites::microphone_default_setting_for_all_websites",
                "microphone_default_setting_for_all_websites", 1,
                [("Ask", 1), ("Allow", 3), ("Deny", 2)]),
            ["Screen Sharing"] = new("settings::websites::screen_sharing_default_setting_for_all_websites",
                "screen_sharing_default_setting_for_all_websites", 1,
                [("Ask", 1), ("Allow", 3), ("Deny", 2)]),
            ["JavaScript"] = new("settings::websites::javascript_setting_for_all_websites",
                "javascript_setting_for_all_websites", 1,
                [("On", 1), ("Off", 2)]),
            ["User Agent"] = new("settings::websites::user_agent_setting_for_all_websites",
                "user_agent_setting_for_all_websites", 1,
                [("Automatic", 1), ("Custom", 2), ("Chrome", 3), ("Firefox", 4), ("Safari", 5), ("Safari (iPhone)", 6), ("Safari (iPad)", 7), ("Edge", 8)]),
        };

        private void WebsiteSettingsListView_SelectionChanged(object _sender, SelectionChangedEventArgs _e)
        {
            if (WebsiteSettingsListView.SelectedItem is not ListViewItem item)
                return;

            // Hide all panels
            WebsiteSettingPlaceholder.Visibility = Visibility.Collapsed;
            WebsiteSettingDetailContent.Visibility = Visibility.Collapsed;
            WebsiteCustomUserAgentPanel.Visibility = Visibility.Collapsed;

            if (item.Content is not string content || !_websiteSettings.TryGetValue(content, out WebsiteSettingDef? def))
            {
                _activeWebsiteSetting = null;
                return;
            }

            _isLoadingSettings = true;
            _activeWebsiteSetting = content;
            WebsiteSettingTitle.Text = content;
            WebsiteDefaultComboBox.Items.Clear();

            foreach ((string label, int _) in def.Options)
            {
                WebsiteDefaultComboBox.Items.Add(new ComboBoxItem { Content = label });
            }

            // Load current value and select matching option
            int currentValue = OrionBackend.GetIntSetting(ProfileId, def.Key, "settings::websites", def.KeyName, def.DefaultValue);
            int selectedIndex = Array.FindIndex(def.Options, o => o.Value == currentValue);
            WebsiteDefaultComboBox.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;

            _isLoadingSettings = false;
            UpdateCustomUserAgentVisibility(currentValue);
            WebsiteSettingDetailContent.Visibility = Visibility.Visible;
        }

        private void WebsiteDefaultComboBox_SelectionChanged(object _sender, SelectionChangedEventArgs _e)
        {
            if (_isLoadingSettings || _activeWebsiteSetting == null)
                return;

            if (!_websiteSettings.TryGetValue(_activeWebsiteSetting, out WebsiteSettingDef? def))
                return;

            int idx = WebsiteDefaultComboBox.SelectedIndex;
            if (idx < 0 || idx >= def.Options.Length)
                return;

            int value = def.Options[idx].Value;
            OrionBackend.SetIntSetting(ProfileId, def.Key, "settings::websites", def.KeyName, value, def.DefaultValue);

            if (_activeWebsiteSetting == "User Agent")
            {
                UpdateCustomUserAgentVisibility(value);
                MainViewModel?.ApplyUserAgentToAllViews();
            }
        }

        private void UpdateCustomUserAgentVisibility(int settingValue)
        {
            bool isCustom = _activeWebsiteSetting == "User Agent" && settingValue == 2;
            WebsiteCustomUserAgentPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            if (isCustom)
            {
                WebsiteCustomUserAgentTextBox.Text = OrionBackend.GetStringSetting(ProfileId,
                    "settings::privacy::custom_user_agent",
                    "settings::privacy", "custom_user_agent", "");
            }
        }

        private void WebsiteCustomUserAgent_TextChanged(object _sender, TextChangedEventArgs _e)
        {
            if (_isLoadingSettings) return;
            SaveString("settings::privacy::custom_user_agent", "settings::privacy", "custom_user_agent",
                WebsiteCustomUserAgentTextBox.Text, "");
            MainViewModel?.ApplyUserAgentToAllViews();
        }
    }
}
