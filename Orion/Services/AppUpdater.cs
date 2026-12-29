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
    /// check so toggling it takes effect without a restart. "Check for
    /// updates" (<see cref="CheckNowAsync"/>) works with the setting off too.
    /// A no-op when not running from a Velopack package (dev builds) and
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
        private static Task? _running;

        /// <summary>The last check's state; Ready stays until the process exits.</summary>
        public static UpdateCheck Status { get; private set; } = new(UpdateState.Checking);

        /// <summary>Raised on the UI thread whenever <see cref="Status"/> changes.</summary>
        public static event Action<UpdateCheck>? StatusChanged;

        /// <summary>An update installs as soon as this process exits.</summary>
        internal static bool IsUpdateStaged => Status.State == UpdateState.Ready;

        public static void Initialize(DispatcherQueue dispatcherQueue, long profileId)
        {
            _profileId = profileId;
            _timer = dispatcherQueue.CreateTimer();
            _timer.Interval = CheckInterval;
            _timer.Tick += (_, _) => CheckIfEnabled();
            _timer.Start();
            CheckIfEnabled();
        }

        private static bool Enabled() => OrionBackend.GetBoolSetting(_profileId,
            "settings::general::automatically_keep_app_up_to_date", "settings::general",
            "automatically_keep_app_up_to_date", DefaultEnabled);

        private static void CheckIfEnabled()
        {
            if (Enabled())
                _ = CheckNowAsync();
        }

        /// <summary>
        /// Checks now, whatever the setting says, and downloads what it finds.
        /// Joins a check that is already running. Call on the UI thread;
        /// never throws, <see cref="Status"/> has the outcome.
        /// </summary>
        public static async Task CheckNowAsync()
        {
            if (Status.State == UpdateState.Ready)
                return;
            Task running = _running ??= RunCheckAsync();
            await running;
            if (ReferenceEquals(_running, running))
                _running = null;
        }

        private static void SetStatus(UpdateCheck status)
        {
            Status = status;
            StatusChanged?.Invoke(status);
        }

        private static async Task RunCheckAsync()
        {
            SetStatus(new UpdateCheck(UpdateState.Checking));
            try
            {
                // prerelease: true while Orion ships as a beta (versions like
                // 0.5.0-beta.1 are GitHub prereleases); stable releases are
                // newer than their prereleases, so they still win.
                var manager = new UpdateManager(new GithubSource(RepoUrl, null, true));
                if (!manager.IsInstalled)
                {
                    SetStatus(new UpdateCheck(UpdateState.NotInstalled));
                    return;
                }

                UpdateInfo? update = await manager.CheckForUpdatesAsync();
                if (update == null)
                {
                    SetStatus(new UpdateCheck(UpdateState.UpToDate, manager.CurrentVersion?.ToString() ?? ""));
                    return;
                }

                VelopackAsset target = update.TargetFullRelease;
                string version = target.Version.ToString();
                OrionBackend.LogInfo($"AppUpdater: downloading {version}");
                SetStatus(new UpdateCheck(UpdateState.Downloading, version));

                // Velopack reports progress on a worker thread; Progress<T>
                // brings it back here. A late report must not undo "ready".
                IProgress<int> progress = new Progress<int>(percent =>
                {
                    if (Status.State == UpdateState.Downloading)
                        SetStatus(new UpdateCheck(UpdateState.Downloading, version, percent));
                });
                await manager.DownloadUpdatesAsync(update, progress.Report);

                // Applies after this process exits; restart:false so quitting
                // Orion doesn't relaunch it.
                manager.WaitExitThenApplyUpdates(target, silent: true, restart: false);
                SetStatus(new UpdateCheck(UpdateState.Ready, version));
                OrionBackend.LogInfo($"AppUpdater: {version} will be installed when Orion exits");
            }
            catch (Exception ex)
            {
                // Offline, GitHub rate limits, etc. — retried at the next tick.
                OrionBackend.LogWarning($"AppUpdater: update check failed: {ex.Message}");
                SetStatus(new UpdateCheck(UpdateState.Failed));
            }
        }
#endif
    }
}
