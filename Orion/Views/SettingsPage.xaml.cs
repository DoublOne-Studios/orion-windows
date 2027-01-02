using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.ObjectModel;

namespace Orion
{
    public sealed partial class SettingsPage : UserControl
    {
        private readonly ObservableCollection<Profile> _profiles = [];
        private Profile? _selectedProfile;
        private bool _isUpdatingUI;
        private bool _isLoadingSettings = true;
        private string? _activeWebsiteSetting;
        private bool _openEmojiPicker;

        public event EventHandler? CategoryChanged;
        public string CurrentCategoryDisplayName { get; private set; } = "General";
        public string CurrentCategorySlug { get; private set; } = "general";

        public MainWindowViewModel? MainViewModel
        {
            get;
            set
            {
                field?.PropertyChanged -= MainViewModel_PropertyChanged;
                field = value;
                if (value != null)
                {
                    value.PropertyChanged += MainViewModel_PropertyChanged;
                    SelectCategory("General");
                }
            }
        }

        private void MainViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.TabLayout))
            {
                _isLoadingSettings = true;
                StandardTabLayoutRadio.IsChecked = MainViewModel!.TabLayout == TabLayout.standard;
                VerticalTabLayoutRadio.IsChecked = MainViewModel!.TabLayout == TabLayout.vertical;
                _isLoadingSettings = false;
            }
            // The View menu switches these two as well.
            else if (e.PropertyName is nameof(MainWindowViewModel.ShowTopFavorites) or nameof(MainWindowViewModel.ShowBookmarksBar))
            {
                _isLoadingSettings = true;
                ShowTopFavoritesCheckBox.IsChecked = MainViewModel!.ShowTopFavorites;
                ShowBookmarksBarCheckBox.IsChecked = MainViewModel!.ShowBookmarksBar;
                _isLoadingSettings = false;
            }
        }

        public SettingsPage()
        {
            InitializeComponent();
            ApplyReducedMotion();
            InitializeProfilesData();
            // Another profile's process can mutate the registry (create,
            // rename, delete, ...); keep this page's profile UI truthful.
            Loaded += (_, _) => App.ProfilesChangedRemotely += RefreshProfiles;
            Unloaded += (_, _) => App.ProfilesChangedRemotely -= RefreshProfiles;
            Loaded += (_, _) => AdBlocker.StateChanged += ShowAdBlockerState;
            Unloaded += (_, _) => AdBlocker.StateChanged -= ShowAdBlockerState;
            SizeChanged += (_, e) => UpdatePaneForWidth(e.NewSize.Width);
        }

        /// <summary>Below this page width, the category list shrinks to icons.</summary>
        private const double NarrowPageWidth = 760;

        /// <summary>
        /// Shrinks the category list to icons in a narrow window, so the
        /// settings themselves keep enough room to show in full. The search
        /// box moves above the page then.
        /// </summary>
        private void UpdatePaneForWidth(double width)
        {
            bool narrow = width < NarrowPageWidth;
            NavigationViewPaneDisplayMode mode = narrow
                ? NavigationViewPaneDisplayMode.LeftCompact
                : NavigationViewPaneDisplayMode.Left;
            if (SettingsNavigationView.PaneDisplayMode == mode)
                return;
            SettingsNavigationView.PaneDisplayMode = mode;
            SettingsNavigationView.IsPaneToggleButtonVisible = narrow;
            SettingsNavigationView.IsPaneOpen = !narrow;
            SettingsNavigationView.AutoSuggestBox = narrow ? null : SettingsFindBox;
            NarrowFindBox.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;

            // A search in progress carries over to the box that shows now.
            (AutoSuggestBox from, AutoSuggestBox to) = narrow
                ? (SettingsFindBox, NarrowFindBox)
                : (NarrowFindBox, SettingsFindBox);
            to.Text = from.Text;
            to.ItemsSource = from.ItemsSource;
        }

        /// <summary>
        /// Navigates the settings NavigationView to the specified category.
        /// </summary>
        public void SelectCategory(string? tag)
        {
            if (tag == null)
                return;

            foreach (object? item in SettingsNavigationView.MenuItems)
            {
                if (item is NavigationViewItem navItem && navItem.Tag is string itemTag && itemTag == tag)
                {
                    SettingsNavigationView.SelectedItem = navItem;
                    break;
                }
            }
        }

        private void SettingsNavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
            {
                CurrentCategoryDisplayName = item.Content as string ?? tag;
                CurrentCategorySlug = CurrentCategoryDisplayName
                    .ToLowerInvariant()
                    .Replace("&", "and", StringComparison.Ordinal)
                    .Replace("  ", " ", StringComparison.Ordinal)
                    .Trim()
                    .Replace(' ', '-');
                // Hide all content panels
                GeneralContent.Visibility = Visibility.Collapsed;
                AppearanceContent.Visibility = Visibility.Collapsed;
                TabsContent.Visibility = Visibility.Collapsed;
                BrowsingContent.Visibility = Visibility.Collapsed;
                SyncContent.Visibility = Visibility.Collapsed;
                PasswordsContent.Visibility = Visibility.Collapsed;
                PrivacyContent.Visibility = Visibility.Collapsed;
                SearchContent.Visibility = Visibility.Collapsed;
                WebsitesGrid.Visibility = Visibility.Collapsed;
                AdvancedContent.Visibility = Visibility.Collapsed;
                ShortcutsContent.Visibility = Visibility.Collapsed;
                ExtensionsContent.Visibility = Visibility.Collapsed;
                PlusContent.Visibility = Visibility.Collapsed;
                AboutContent.Visibility = Visibility.Collapsed;
                ProfilesContent.Visibility = Visibility.Collapsed;

                switch (tag)
                {
                    case "General":
                        GeneralContent.Visibility = Visibility.Visible;
                        LoadGeneralSettings();
                        break;
                    case "Appearance":
                        AppearanceContent.Visibility = Visibility.Visible;
                        LoadAppearanceSettings();
                        break;
                    case "Tabs":
                        TabsContent.Visibility = Visibility.Visible;
                        LoadTabsSettings();
                        break;
                    case "Browsing":
                        BrowsingContent.Visibility = Visibility.Visible;
                        LoadBrowsingSettings();
                        break;
                    case "Sync":
                        SyncContent.Visibility = Visibility.Visible;
                        LoadSyncSettings();
                        break;
                    case "Passwords":
                        PasswordsContent.Visibility = Visibility.Visible;
                        LoadPasswordsSettings();
                        break;
                    case "Privacy":
                        PrivacyContent.Visibility = Visibility.Visible;
                        LoadPrivacySettings();
                        break;
                    case "Search":
                        SearchContent.Visibility = Visibility.Visible;
                        LoadSearchSettings();
                        break;
                    case "Websites":
                        WebsitesGrid.Visibility = Visibility.Visible;
                        break;
                    case "Shortcuts":
                        ShortcutsContent.Visibility = Visibility.Visible;
                        LoadShortcutsSettings();
                        break;
                    case "Advanced":
                        AdvancedContent.Visibility = Visibility.Visible;
                        LoadAdvancedSettings();
                        break;
                    case "Extensions":
                        ExtensionsContent.Visibility = Visibility.Visible;
                        LoadExtensionsSettings();
                        break;
                    case "Plus":
                        PlusContent.Visibility = Visibility.Visible;
                        break;
                    case "About":
                        AboutVersionText.Text = "Version: " + OrionBackend.GetOrionVersion();
                        AboutContent.Visibility = Visibility.Visible;
                        break;
                    case "Profiles":
                        ProfilesContent.Visibility = Visibility.Visible;
                        if (_profiles.Count > 0 && ProfileListView.SelectedItem == null)
                            ProfileListView.SelectedIndex = 0;
                        break;
                    default:
                        throw new NotImplementedException($"Unhandled settings category tag: {tag}");
                }
                CategoryChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private long ProfileId => MainViewModel!.ActiveProfileId;

        private void SaveBool(string key, string realm, string keyName, bool value, bool defaultValue)
        {
            if (!_isLoadingSettings)
                OrionBackend.SetBoolSetting(ProfileId, key, realm, keyName, value, defaultValue);
        }

        private void SaveInt(string key, string realm, string keyName, int value, int defaultValue)
        {
            if (!_isLoadingSettings)
                OrionBackend.SetIntSetting(ProfileId, key, realm, keyName, value, defaultValue);
        }

        private void SaveString(string key, string realm, string keyName, string value, string defaultValue)
        {
            if (!_isLoadingSettings)
                OrionBackend.SetStringSetting(ProfileId, key, realm, keyName, value, defaultValue);
        }
    }
}
