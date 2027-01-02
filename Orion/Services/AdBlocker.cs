using Microsoft.UI.Dispatching;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Orion
{
    public enum AdBlockerState
    {
        Off,
        /// <summary>Waiting for the first download of the lists; nothing is blocked yet.</summary>
        Downloading,
        On,
        /// <summary>No lists, and the download failed. Tried again at the next check.</summary>
        Failed,
        /// <summary>This build or engine has no ad blocker.</summary>
        Unavailable,
    }

    /// <summary>
    /// "Block ads and trackers" (Settings > Privacy): keeps the filter lists
    /// fresh while the setting is on and hands them to the engine, which
    /// checks each request (OrionBackend/ad_blocker.cpp). Never downloads
    /// anything while the setting is off. UI thread only.
    /// </summary>
    internal static class AdBlocker
    {
        /// <summary>Orion's own setting; the core has no equivalent.</summary>
        internal const string SettingKey = "settings::privacy::block_ads_and_trackers";

        private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

        private static readonly FilterLists s_lists = new(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppDataFolder.AppId, "data", "filter-lists"),
            new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }));

        private static bool _enabled;
        private static bool _updating;
        private static DispatcherQueueTimer? _timer;

        internal static AdBlockerState State { get; private set; }

        internal static event Action? StateChanged;

        /// <summary>Whether the profile turned it on. Off until someone does.</summary>
        internal static bool IsEnabled(long profileId) => OrionBackend.GetBoolSetting(profileId,
            SettingKey, "settings::privacy", "block_ads_and_trackers", false);

        /// <summary>Also called from inside a setting observer, so it must not read settings.</summary>
        internal static void SetEnabled(bool enabled)
        {
            if (_enabled == enabled)
                return;
            _enabled = enabled;
            if (!enabled)
            {
                _timer?.Stop();
                _ = OrionBackend.SetAdBlockLists(null);
                SetState(AdBlockerState.Off);
                return;
            }

            // Yesterday's lists will do until newer ones are here.
            if (s_lists.UpdatedAt == null)
                SetState(AdBlockerState.Downloading);
            else if (!ApplyLists())
                return;

            if (_timer == null)
            {
                _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
                _timer.Interval = CheckInterval;
                _timer.Tick += (_, _) => _ = UpdateListsAsync();
            }
            _timer.Start();
            _ = UpdateListsAsync();
        }

        private static async Task UpdateListsAsync()
        {
            if (_updating)
                return;
            _updating = true;
            try
            {
                if (s_lists.UpdatedAt == null)
                    SetState(AdBlockerState.Downloading);
                bool changed = await s_lists.UpdateAsync();
                // May have been turned off while downloading.
                if (_enabled && (changed || State != AdBlockerState.On))
                    _ = ApplyLists();
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"AdBlocker: updating the filter lists failed: {ex.Message}");
                if (_enabled && s_lists.UpdatedAt == null)
                    SetState(AdBlockerState.Failed);
            }
            finally
            {
                _updating = false;
            }
        }

        private static bool ApplyLists()
        {
            bool available = OrionBackend.SetAdBlockLists(s_lists.Folder) != 0;
            SetState(available ? AdBlockerState.On : AdBlockerState.Unavailable);
            return available;
        }

        private static void SetState(AdBlockerState state)
        {
            if (State == state)
                return;
            State = state;
            StateChanged?.Invoke();
        }
    }
}
