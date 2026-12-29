using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orion
{
    /// <summary>
    /// Registers Orion with Windows as a web browser, for the current user
    /// only, so it can be picked under Settings > Apps > Default apps. Windows
    /// doesn't let an app make itself the default: the user picks it there.
    /// </summary>
    internal static class DefaultBrowser
    {
#if DEBUG
        // A dev build must not take over the installed app's registration.
        private const string AppName = "DoublOne Orion (Debug)";
        private const string ProgId = "DoublOneOrionDebugHTML";
#else
        private const string AppName = "DoublOne Orion";
        private const string ProgId = "DoublOneOrionHTML";
#endif
        private const string ClientKey = $@"Software\Clients\StartMenuInternet\{AppName}";
        private const string ProgIdKey = $@"Software\Classes\{ProgId}";
        private const string RegisteredAppsKey = @"Software\RegisteredApplications";
        private static readonly string[] s_schemes = ["http", "https"];
        private static readonly string[] s_extensions = [".htm", ".html"];

        /// <summary>Safe to repeat: rewrites the entries for the running exe.</summary>
        public static void Register()
        {
            if (Environment.ProcessPath is not string exe)
                return;
            try
            {
                string icon = $"{exe},0";

                using (RegistryKey progId = Registry.CurrentUser.CreateSubKey(ProgIdKey))
                {
                    progId.SetValue(null, $"{AppName} Document");
                    SetDefault(progId, "DefaultIcon", icon);
                    SetDefault(progId, @"shell\open\command", $"\"{exe}\" {LaunchUrl.SingleArgumentSwitch} %1");
                    using RegistryKey application = progId.CreateSubKey("Application");
                    application.SetValue("ApplicationName", AppName);
                    application.SetValue("ApplicationIcon", icon);
                }

                using (RegistryKey client = Registry.CurrentUser.CreateSubKey(ClientKey))
                {
                    client.SetValue(null, AppName);
                    SetDefault(client, "DefaultIcon", icon);
                    SetDefault(client, @"shell\open\command", $"\"{exe}\"");
                    using RegistryKey capabilities = client.CreateSubKey("Capabilities");
                    capabilities.SetValue("ApplicationName", AppName);
                    capabilities.SetValue("ApplicationIcon", icon);
                    capabilities.SetValue("ApplicationDescription", "Browse the web with DoublOne Orion");
                    using (RegistryKey startMenu = capabilities.CreateSubKey("StartMenu"))
                        startMenu.SetValue("StartMenuInternet", AppName);
                    using (RegistryKey urls = capabilities.CreateSubKey("URLAssociations"))
                    {
                        foreach (string scheme in s_schemes)
                            urls.SetValue(scheme, ProgId);
                    }
                    using RegistryKey files = capabilities.CreateSubKey("FileAssociations");
                    foreach (string extension in s_extensions)
                        files.SetValue(extension, ProgId);
                }

                foreach (string extension in s_extensions)
                {
                    using RegistryKey openWith = Registry.CurrentUser.CreateSubKey(
                        $@"Software\Classes\{extension}\OpenWithProgids");
                    openWith.SetValue(ProgId, "");
                }

                using (RegistryKey apps = Registry.CurrentUser.CreateSubKey(RegisteredAppsKey))
                    apps.SetValue(AppName, $@"{ClientKey}\Capabilities");

                NotifyShell();
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"DefaultBrowser: registering with Windows failed: {ex.Message}");
            }
        }

        /// <summary>Removes what <see cref="Register"/> wrote (uninstall).</summary>
        public static void Unregister()
        {
            try
            {
                using (RegistryKey? apps = Registry.CurrentUser.OpenSubKey(RegisteredAppsKey, writable: true))
                    apps?.DeleteValue(AppName, throwOnMissingValue: false);
                foreach (string extension in s_extensions)
                {
                    using RegistryKey? openWith = Registry.CurrentUser.OpenSubKey(
                        $@"Software\Classes\{extension}\OpenWithProgids", writable: true);
                    openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                }
                Registry.CurrentUser.DeleteSubKeyTree(ClientKey, throwOnMissingSubKey: false);
                Registry.CurrentUser.DeleteSubKeyTree(ProgIdKey, throwOnMissingSubKey: false);
                NotifyShell();
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"DefaultBrowser: unregistering from Windows failed: {ex.Message}");
            }
        }

        /// <summary>True when Windows sends both http and https links to this app.</summary>
        public static bool IsDefault() => IsDefaultFor("http") && IsDefaultFor("https");

        private static bool IsDefaultFor(string protocol)
        {
            var progId = new StringBuilder(256);
            uint length = (uint)progId.Capacity;
            return AssocQueryStringW(ASSOCF_IS_PROTOCOL, ASSOCSTR_PROGID, protocol, null, progId, ref length) == 0
                && string.Equals(progId.ToString(), ProgId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Opens Windows' Default apps page, on Orion's entry where Windows supports it.</summary>
        public static void OpenWindowsSettings()
        {
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(
                    $"ms-settings:defaultapps?registeredAppUser={Uri.EscapeDataString(AppName)}")
                { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"DefaultBrowser: could not open Windows Settings: {ex.Message}");
            }
        }

        private static void SetDefault(RegistryKey parent, string subKey, string value)
        {
            using RegistryKey key = parent.CreateSubKey(subKey);
            key.SetValue(null, value);
        }

        // Without this, Default apps can miss the change until the next sign-in.
        private static void NotifyShell() =>
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);

        private const int SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0;
        private const uint ASSOCF_IS_PROTOCOL = 0x1000;
        private const int ASSOCSTR_PROGID = 20;

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int AssocQueryStringW(uint flags, int str, string assoc, string? extra,
            StringBuilder result, ref uint length);
    }
}
