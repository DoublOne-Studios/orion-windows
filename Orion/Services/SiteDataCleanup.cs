using System;

namespace Orion
{
    /// <summary>Items kept in Orion's own database. Mirrors ResetKind in exports.cpp.</summary>
    [Flags]
    public enum ResetItems : uint
    {
        None = 0,
        History = 1 << 0,
        Bookmarks = 1 << 1,
        ReadingList = 1 << 2,
        Snapshots = 1 << 3,
        Downloads = 1 << 4,
        Settings = 1 << 5,
        Passwords = 1 << 6,
    }

    /// <summary>Data the Blink engine keeps in files. Mirrors SiteDataKind in utils.h.</summary>
    [Flags]
    public enum SiteData : uint
    {
        None = 0,
        Cookies = 1 << 0,
        Cache = 1 << 1,
        Storage = 1 << 2,
        History = 1 << 3,
    }

    /// <summary>
    /// Deletes cookies, cache, site storage and Chromium's own history. The
    /// engine holds those files open while it runs, so Reset Orion only notes
    /// what to delete and restarts; the next launch deletes it before the
    /// engine starts. Cookies also go here when the profile deletes them on
    /// quit, in case the last quit didn't get to it (a crash).
    /// </summary>
    internal static class SiteDataCleanup
    {
        private static string PendingKey(long profileId) => $"settings::privacy::pending_site_data_reset_{profileId}";

        /// <summary>
        /// Notes what the profile's next launch deletes. False when the note
        /// couldn't be saved, so nothing will be deleted.
        /// </summary>
        internal static bool Schedule(long profileId, SiteData kinds)
        {
            if (kinds == SiteData.None)
                return true;
            OrionBackend.SetAppSetting(PendingKey(profileId), ((uint)(kinds | Pending(profileId))).ToString());
            return (Pending(profileId) & kinds) == kinds;
        }

        /// <summary>Call after core init and before the first web view.</summary>
        internal static void Run(long profileId)
        {
            SiteData pending = Pending(profileId);
            SiteData kinds = pending;
            if (EnginePreferences.CookieMaxAgeSeconds(profileId) == EnginePreferences.CookiesUntilQuit)
                kinds |= SiteData.Cookies;
            if (kinds == SiteData.None)
                return;

            SiteData left = OrionBackend.ClearSiteData(profileId, kinds);
            if (pending == SiteData.None)
                return;
            // Whatever is left stays noted, so the launch after this one retries.
            SiteData retry = left & pending;
            OrionBackend.SetAppSetting(PendingKey(profileId), retry == SiteData.None ? "" : ((uint)retry).ToString());
            if (Pending(profileId) != retry)
                OrionBackend.LogError($"SiteDataCleanup> couldn't update the note; the next launch deletes {pending} again");
        }

        private static SiteData Pending(long profileId) =>
            uint.TryParse(OrionBackend.GetAppSetting(PendingKey(profileId), ""), out uint kinds)
                ? (SiteData)kinds
                : SiteData.None;
    }
}
