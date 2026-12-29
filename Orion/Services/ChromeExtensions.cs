using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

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
        // browserRuntimeStyle). "1" is a developer forcing the mode for every
        // profile. The app writes its own value: the processes Orion starts
        // for other profiles inherit this environment, and each must follow
        // its own profile's setting.
        private const string ChromeStyleEnvVar = "ORION_CEF_CHROME_STYLE";
        private const string ForcedByDeveloper = "1";
        private const string SetByProfile = "profile";

        /// <summary>True when this process runs Blink with Chrome extensions.</summary>
        public static bool IsActive { get; private set; }

        /// <summary>
        /// Whether a window can open the Web Store and chrome://extensions.
        /// Chromium refuses installs in private browsing, and moves
        /// chrome://extensions out of it into a window of its own.
        /// </summary>
        public static bool CanManageIn(MainWindowViewModel window) => IsActive && !window.IsPrivate;

        public static bool IsEnabledInSettings(long profileId) =>
            OrionBackend.GetBoolSetting(profileId, SettingKey, SettingRealm, SettingKeyName, false);

        /// <summary>Chromium's page about one extension.</summary>
        internal static string DetailsUrl(string id) => $"{ManageUrl}/?id={id}";

        /// <summary>
        /// The enabled extensions, by name. Empty until the first page starts
        /// the engine; <see cref="ExtensionsChanged"/> reports it then.
        /// </summary>
        internal static List<ExtensionToolbarItem> GetEnabled()
        {
            if (!IsActive)
                return [];
            using JsonDocument installed = JsonDocument.Parse(OrionBackend.GetChromeExtensions());
            return [.. installed.RootElement.EnumerateArray()
                .Where(e => e.GetProperty("enabled").GetBoolean())
                .Select(e => ChromeExtensionManifest.Read(e.GetProperty("id").GetString() ?? "", e.GetProperty("path").GetString() ?? ""))
                .OfType<ExtensionToolbarItem>()
                .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>
        /// Call right before LoadBrowserEngine. <paramref name="engine"/> is
        /// the engine about to load ("webkit" or "blink").
        /// </summary>
        internal static void ApplyBeforeEngineLoad(long profileId, string engine)
        {
            if (engine != "blink")
                return;
            bool forced = Environment.GetEnvironmentVariable(ChromeStyleEnvVar) == ForcedByDeveloper;
            IsActive = forced || IsEnabledInSettings(profileId);
            if (!forced)
                Environment.SetEnvironmentVariable(ChromeStyleEnvVar, IsActive ? SetByProfile : null);
            MainWindowViewModel.UseEngineDefaultUserAgent = IsActive;
        }
    }
}
