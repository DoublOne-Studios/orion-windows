using System;
using System.IO;

namespace Orion
{
    /// <summary>
    /// Names of Orion's per-user folders. Debug builds get their own: the
    /// native core runs its profiles-DB self-test in Debug, and that test
    /// deletes profile rows, so a Debug build must never open real data.
    /// Keep <see cref="AppId"/> equal to kOrionAppId in OrionBackend/utils.h.
    /// </summary>
    internal static class AppDataFolder
    {
#if DEBUG
        /// <summary>The core's data folder under %LOCALAPPDATA%; also scopes the single-instance mutex and pipe.</summary>
        public const string AppId = "com.kagi.orion.debug";
        private const string StyleFolder = "Orion.debug";
#else
        /// <summary>The core's data folder under %LOCALAPPDATA%; also scopes the single-instance mutex and pipe.</summary>
        public const string AppId = "com.kagi.orion";
        private const string StyleFolder = "Orion";
#endif

        /// <summary>
        /// A file or folder next to the core's own. Found through the
        /// variable, as the core does, so a test that redirects it redirects
        /// this too.
        /// </summary>
        public static string CorePath(string name) =>
            Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppId, "data", name);

        /// <summary>A file in %LOCALAPPDATA%\Orion (space styles, shortcut overrides).</summary>
        public static string StylePath(string fileName) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                StyleFolder, fileName);
    }
}
