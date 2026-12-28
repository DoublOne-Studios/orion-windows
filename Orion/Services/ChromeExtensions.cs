using System;

namespace Orion
{
    /// <summary>
    /// Chrome extensions on the Blink engine (experimental). CEF runs
    /// Chromium's own extension system only in Chrome-style browsers, so
    /// turning the setting on makes every tab Chrome-style: chrome://extensions,
    /// Chrome Web Store installs and content scripts then work as in Chromium.
    /// The WebKit extension runtime (the catalog and its installed list) stays
    /// WebKit-only.
    ///
    /// Read once per launch, before the engine loads: a change applies on the
    /// next start.
    /// </summary>
    internal static class ChromeExtensions
    {
        internal const string SettingKey = "settings::advanced::allow_installation_of_3rd_party_chrome_extensions";
        internal const string SettingRealm = "settings::advanced";
        internal const string SettingKeyName = "allow_installation_of_3rd_party_chrome_extensions";

        internal const string ManageUrl = "chrome://extensions";
        internal const string WebStoreUrl = "https://chromewebstore.google.com/";

        // Read by OrionEngineB when it creates a browser (cef.cpp,
        // browserRuntimeStyle); CEF's child processes inherit it harmlessly.
        private const string ChromeStyleEnvVar = "ORION_CEF_CHROME_STYLE";

        /// <summary>True when this process runs Blink with Chrome extensions.</summary>
        public static bool IsActive { get; private set; }

        public static bool IsEnabledInSettings(long profileId) =>
            OrionBackend.GetBoolSetting(profileId, SettingKey, SettingRealm, SettingKeyName, false);

        /// <summary>
        /// Call right before LoadBrowserEngine. <paramref name="engine"/> is
        /// the engine about to load ("webkit" or "blink").
        /// </summary>
        internal static void ApplyBeforeEngineLoad(long profileId, string engine)
        {
            if (engine != "blink")
                return;
            // A developer may already have set the switch by hand.
            bool alreadySet = Environment.GetEnvironmentVariable(ChromeStyleEnvVar) == "1";
            IsActive = alreadySet || IsEnabledInSettings(profileId);
            if (IsActive && !alreadySet)
                Environment.SetEnvironmentVariable(ChromeStyleEnvVar, "1");
            MainWindowViewModel.UseEngineDefaultUserAgent = IsActive;
        }
    }
}
