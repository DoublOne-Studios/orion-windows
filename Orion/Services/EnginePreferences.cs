using Microsoft.UI.Dispatching;
using System;

namespace Orion
{
    /// <summary>
    /// Pushes engine-level preference settings into the loaded browser engine
    /// and keeps them live via setting observers. Initialized once per process
    /// after LoadBrowserEngine, before the first browser view exists.
    ///
    /// Values are cached because observers must not call GetSetting (it can
    /// pump the run loop, which is not allowed from inside a core callback).
    /// </summary>
    internal static class EnginePreferences
    {
        private static long _profileId;
        private static bool _minimumFontSizeEnabled;
        private static int _minimumFontSize;
        private static bool _javaScriptDisabled;

        /// <summary>
        /// settings::websites::popup_windows_default_setting_for_all_websites
        /// (Allow=1, Block=2, BlockAndNotify=3; null = never set — no gating).
        /// Cached here for App.OnCreatePopup, which runs inside an engine
        /// callback where GetSetting must not be called (it can pump the
        /// run loop).
        /// </summary>
        internal static int? PopupWindowsMode { get; private set; }

        // Rooted for process lifetime — native holds these delegates.
        private static OrionBackend.SettingChangedCallback? _enableObserver;
        private static OrionBackend.SettingChangedCallback? _sizeObserver;
        private static OrionBackend.SettingChangedCallback? _javaScriptObserver;
        private static OrionBackend.SettingChangedCallback? _popupObserver;
        private static OrionBackend.SettingChangedCallback? _removeTrackersObserver;
        private static OrionBackend.SettingChangedCallback? _thirdPartyCookiesObserver;
        private static OrionBackend.SettingChangedCallback? _httpsUpgradeObserver;
        private static OrionBackend.SettingChangedCallback? _historyObserver;
        private static OrionBackend.SettingChangedCallback? _deleteCookiesObserver;
        private static OrionBackend.SettingChangedCallback? _adBlockObserver;

        internal const string BlockThirdPartyCookiesKey = "settings::privacy::block_third_party_cookies";

        /// <summary>Cookie age limit meaning "until Orion quits".</summary>
        internal const long CookiesUntilQuit = -1;

        private static int _removeTrackersMode;
        private static bool _blockThirdPartyCookies;
        private static bool _httpsUpgrade;
        private static bool _historyDisabled;
        private static long _cookieMaxAgeSeconds;
        private static DispatcherQueueTimer? _cookieTimer;

        /// <summary>The profile's cookie age limit in seconds; 0 = none, or <see cref="CookiesUntilQuit"/>.</summary>
        internal static long CookieMaxAgeSeconds(long profileId) => CookieMaxAgeSeconds(OrionBackend.GetIntSetting(
            profileId, "settings::privacy::delete_cookies_mode", "settings::privacy", "delete_cookies_mode", 9));

        // orion::settings::DeleteCookiesMode
        private static long CookieMaxAgeSeconds(int mode) => mode switch
        {
            1 => Days(1),
            2 => Days(7),
            3 => Days(14),
            4 => Days(30),
            5 => Days(90),
            6 => Days(182),
            7 => Days(365),
            8 => CookiesUntilQuit,
            _ => 0,
        };

        private static long Days(int days) => days * 24L * 60 * 60;

        internal static void Initialize(long profileId)
        {
            _profileId = profileId;

            // Process-default UA, latched by CEF at engine initialization
            // (User-Agent header + navigator.userAgent for every view).
            // Runtime setting changes still apply per view through
            // ApplyUserAgentToAllViews.
            string? userAgent = MainWindowViewModel.GetUserAgentString(profileId);
            if (userAgent != null)
                OrionBackend.SetDefaultUserAgent(userAgent);

            // An unset setting applies nothing to the engine (whose own
            // default is no minimum) rather than inventing a value.
            _minimumFontSizeEnabled = OrionBackend.GetBoolSettingOrNull(profileId,
                "settings::browsing::enable_minimum_font_size", "settings::browsing",
                "enable_minimum_font_size") ?? false;
            _minimumFontSize = OrionBackend.GetIntSettingOrNull(profileId,
                "settings::browsing::minimum_font_size", "settings::browsing",
                "minimum_font_size") ?? 0;
            ApplyMinimumFontSize();

            _enableObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                _minimumFontSizeEnabled = newValue == "1";
                ApplyMinimumFontSize();
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::browsing::enable_minimum_font_size", _enableObserver);

            _sizeObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                if (int.TryParse(newValue, out int size))
                {
                    _minimumFontSize = size;
                    ApplyMinimumFontSize();
                }
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::browsing::minimum_font_size", _sizeObserver);

            // JavaScript for all websites: On=1, Off=2; unset = engine
            // default (on).
            _javaScriptDisabled = OrionBackend.GetIntSettingOrNull(profileId,
                "settings::websites::javascript_setting_for_all_websites", "settings::websites",
                "javascript_setting_for_all_websites") == 2;
            ApplyJavaScriptEnabled();

            _javaScriptObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                _javaScriptDisabled = newValue == "2";
                ApplyJavaScriptEnabled();
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::websites::javascript_setting_for_all_websites", _javaScriptObserver);

            PopupWindowsMode = OrionBackend.GetIntSettingOrNull(profileId,
                "settings::websites::popup_windows_default_setting_for_all_websites",
                "settings::websites", "popup_windows_default_setting_for_all_websites");
            ApplyPopupPolicyOwnership();

            _popupObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                if (int.TryParse(newValue, out int mode))
                {
                    PopupWindowsMode = mode;
                    ApplyPopupPolicyOwnership();
                }
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::websites::popup_windows_default_setting_for_all_websites", _popupObserver);

            InitializePrivacy(profileId);
        }

        private static void InitializePrivacy(long profileId)
        {
            // Defaults as in the core's settings.h, except the cookie block,
            // which is Orion's own setting.
            _removeTrackersMode = OrionBackend.GetIntSetting(profileId,
                "settings::privacy::remove_trackers_from_urls_mode", "settings::privacy",
                "remove_trackers_from_urls_mode", 1);
            _blockThirdPartyCookies = OrionBackend.GetBoolSetting(profileId,
                BlockThirdPartyCookiesKey, "settings::privacy", "block_third_party_cookies", false);
            _httpsUpgrade = OrionBackend.GetBoolSetting(profileId,
                "settings::browsing::automatic_https_upgrade", "settings::browsing",
                "automatic_https_upgrade", true);
            _historyDisabled = OrionBackend.GetBoolSetting(profileId,
                "settings::privacy::disable_history", "settings::privacy", "disable_history", false);
            _cookieMaxAgeSeconds = CookieMaxAgeSeconds(profileId);
            ApplyPrivacy();

            _removeTrackersObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId || !int.TryParse(newValue, out int mode)) return;
                _removeTrackersMode = mode;
                ApplyPrivacy();
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::privacy::remove_trackers_from_urls_mode", _removeTrackersObserver);

            _thirdPartyCookiesObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                _blockThirdPartyCookies = newValue == "1";
                ApplyPrivacy();
            };
            _ = OrionBackend.AddSettingObserver(BlockThirdPartyCookiesKey, _thirdPartyCookiesObserver);

            _httpsUpgradeObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                _httpsUpgrade = newValue == "1";
                ApplyPrivacy();
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::browsing::automatic_https_upgrade", _httpsUpgradeObserver);

            _historyObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId) return;
                _historyDisabled = newValue == "1";
                ApplyPrivacy();
            };
            _ = OrionBackend.AddSettingObserver("settings::privacy::disable_history", _historyObserver);

            _deleteCookiesObserver = (pid, _, newValue) =>
            {
                if (pid != _profileId || !int.TryParse(newValue, out int mode)) return;
                _cookieMaxAgeSeconds = CookieMaxAgeSeconds(mode);
                ApplyPrivacy();
            };
            _ = OrionBackend.AddSettingObserver(
                "settings::privacy::delete_cookies_mode", _deleteCookiesObserver);

            AdBlocker.SetEnabled(AdBlocker.IsEnabled(profileId));
            _adBlockObserver = (pid, _, newValue) =>
            {
                if (pid == _profileId)
                    AdBlocker.SetEnabled(newValue == "1");
            };
            _ = OrionBackend.AddSettingObserver(AdBlocker.SettingKey, _adBlockObserver);

            // Cookies reach the age limit while Orion runs, too.
            _cookieTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _cookieTimer.Interval = TimeSpan.FromHours(1);
            _cookieTimer.Tick += (_, _) =>
            {
                if (_cookieMaxAgeSeconds > 0)
                    ApplyPrivacy();
            };
            _cookieTimer.Start();
        }

        private static void ApplyPrivacy() => OrionBackend.SetPrivacyOptions(_removeTrackersMode,
            (sbyte)(_blockThirdPartyCookies ? 1 : 0), (sbyte)(_httpsUpgrade ? 1 : 0),
            (sbyte)(_historyDisabled ? 0 : 1), _cookieMaxAgeSeconds);

        private static void ApplyMinimumFontSize() =>
            OrionBackend.SetMinimumFontSize(_minimumFontSizeEnabled ? _minimumFontSize : 0);

        private static void ApplyJavaScriptEnabled() =>
            OrionBackend.SetJavaScriptEnabled(_javaScriptDisabled ? 0 : 1);

        /// <summary>
        /// Once the popup setting has any value, the App.OnCreatePopup gate
        /// owns popup policy — stand down the engine's own blocker (Chromium
        /// blocks gesture-less popups before they reach the gate, which made
        /// "Allow" have no effect on Blink). Unset leaves the engine default.
        /// </summary>
        private static void ApplyPopupPolicyOwnership()
        {
            if (PopupWindowsMode != null)
                OrionBackend.SetNativePopupBlocking(0);
        }
    }
}
