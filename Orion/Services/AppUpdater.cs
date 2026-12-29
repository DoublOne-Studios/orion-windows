#if !PACKAGED
using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Velopack;
using Velopack.Sources;
#endif

namespace Orion
{
    /// <summary>
    /// Auto-update for self-distributed (Velopack) installs. Checks GitHub
    /// Releases at startup and every <see cref="CheckInterval"/>, downloads a
    /// newer release in the background, and has Velopack apply it once this
    /// process exits, so the next launch runs the new version.
    ///
    /// Gated by the "Keep Orion up to date automatically" setting
    /// (settings::general::automatically_keep_app_up_to_date), read at each
    /// check so toggling it takes effect without a restart. A no-op when not
    /// running from a Velopack install (dev builds, the portable zip) and
    /// compiled out of the Store (MSIX) build, which the Store updates.
    ///
    /// Releases are produced by scripts/release_velopack.py.cmd.
    /// </summary>
    internal static class AppUpdater
    {
        /// <summary>
        /// Windows default for the auto-update setting when the user never set
        /// it: on, so beta users receive fixes. Overrides the core's
        /// settings.h default (false), which the raw settings API only uses
        /// when the caller passes no default of its own.
        /// </summary>
        public const bool DefaultEnabled = true;

#if !PACKAGED
        private const string RepoUrl = "https://github.com/DoublOne-Studios/orion-windows";
        private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

        private static long _profileId;
        private static DispatcherQueueTimer? _timer;
        private static bool _checking;
        private static VelopackAsset? _staged;

        /// <summary>An update installs as soon as this process exits.</summary>
        internal static bool IsUpdateStaged => _staged != null;

        public static void Initialize(DispatcherQueue dispatcherQueue, long profileId)
        {
            _profileId = profileId;
            _timer = dispatcherQueue.CreateTimer();
            _timer.Interval = CheckInterval;
            _timer.Tick += (_, _) => _ = CheckAsync();
            _timer.Start();
            _ = CheckAsync();
        }

        private static bool Enabled() => OrionBackend.GetBoolSetting(_profileId,
            "settings::general::automatically_keep_app_up_to_date", "settings::general",
            "automatically_keep_app_up_to_date", DefaultEnabled);

        private static async Task CheckAsync()
        {
            if (_checking || _staged != null || !Enabled())
                return;
            _checking = true;
            try
            {
                // prerelease: true while Orion ships as a beta (versions like
                // 0.5.0-beta.1 are GitHub prereleases); stable releases are
                // newer than their prereleases, so they still win.
                var manager = new UpdateManager(new GithubSource(RepoUrl, null, true));
                if (!manager.IsInstalled)
                    return;

                UpdateInfo? update = await manager.CheckForUpdatesAsync();
                if (update == null)
                    return;

                VelopackAsset target = update.TargetFullRelease;
                OrionBackend.LogInfo($"AppUpdater: downloading {target.Version}");
                await manager.DownloadUpdatesAsync(update);

                // Applies after this process exits; restart:false so quitting
                // Orion doesn't relaunch it.
                manager.WaitExitThenApplyUpdates(target, silent: true, restart: false);
                _staged = target;
                OrionBackend.LogInfo($"AppUpdater: {target.Version} will be installed when Orion exits");
            }
            catch (Exception ex)
            {
                // Offline, GitHub rate limits, etc. — retried at the next tick.
                OrionBackend.LogWarning($"AppUpdater: update check failed: {ex.Message}");
            }
            finally
            {
                _checking = false;
            }
        }
#endif
    }
}
