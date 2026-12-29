using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Orion
{
    /// <summary>
    /// Metadata for a built-in rebindable keyboard shortcut, populated by
    /// MainWindowContent when registering shortcuts so Settings -> Shortcuts
    /// can render the editor without duplicating the table.
    /// </summary>
    public sealed record BuiltinShortcutInfo(string Id, string DisplayName, KeyCombo DefaultCombo);

    /// <summary>
    /// Persists user overrides for built-in keyboard shortcuts in
    /// %LOCALAPPDATA%\Orion\shortcut_overrides.json with cross-process locking
    /// so separate profile processes never clobber each other's edits.
    /// </summary>
    public static class ShortcutOverrides
    {
        private static readonly List<BuiltinShortcutInfo> _registry = [];
        private static Dictionary<string, string>? _overrides;
        private static DateTime _loadedMtimeUtc;
        // The store revision open windows were last told about (Changed).
        // Kept apart from _loadedMtimeUtc: a lookup can reload the map before
        // the watcher's callback runs, and that must not swallow the event.
        private static DateTime _notifiedMtimeUtc;
        private static FileSystemWatcher? _watcher;
        private static Microsoft.UI.Dispatching.DispatcherQueue? _dispatcher;
        private static bool _externalCheckQueued;
        // Retries a watcher reload that failed (file still locked mid-replace,
        // say): unlocking the file raises no further watcher event.
        private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _retryTimer;
        private static int _retriesLeft;
        private const int MaxReloadRetries = 5;

        public static IReadOnlyList<BuiltinShortcutInfo> Registry => _registry;

        public static event Action? Changed;

        private static string StorePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Orion", "shortcut_overrides.json");

        public static void RegisterDefault(string id, string displayName, KeyCombo defaultCombo)
        {
            int existing = _registry.FindIndex(x => x.Id == id);
            var info = new BuiltinShortcutInfo(id, displayName, defaultCombo);
            if (existing >= 0)
                _registry[existing] = info;
            else
                _registry.Add(info);
        }

        /// <summary>
        /// Runs <paramref name="action"/> while holding the lock every profile
        /// process takes around the store. Throws TimeoutException if the lock
        /// can't be had: running unlocked could let a stale map overwrite
        /// another process's edit.
        /// </summary>
        private static T WithCrossProcessLock<T>(Func<T> action)
        {
            using var mutex = new Mutex(false, @"Local\Orion_ShortcutOverrides_V1");
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new TimeoutException("Another Orion process holds the shortcut overrides lock");
                return action();
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }

        private static Dictionary<string, string> ReadDiskMapUnlocked(out DateTime mtimeUtc)
        {
            mtimeUtc = DateTime.MinValue;
            if (!File.Exists(StorePath))
                return [];
            mtimeUtc = File.GetLastWriteTimeUtc(StorePath);
            string json = File.ReadAllText(StorePath);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }

        private static bool WriteDiskMapUnlocked(Dictionary<string, string> map, out DateTime mtimeUtc)
        {
            mtimeUtc = DateTime.MinValue;
            string? tmp = null;
            try
            {
                string? dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir))
                    _ = Directory.CreateDirectory(dir);
                tmp = Path.Combine(dir!, $"shortcut_overrides.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tmp, JsonSerializer.Serialize(map));
                File.Move(tmp, StorePath, overwrite: true);
                tmp = null;
                mtimeUtc = File.GetLastWriteTimeUtc(StorePath);
                return true;
            }
            catch
            {
                // The store file is untouched (the move is the only write to it).
                if (tmp != null)
                {
                    try { File.Delete(tmp); } catch { }
                }
                return false;
            }
        }

        private static Dictionary<string, string> Load()
        {
            // Reload automatically if another profile process wrote newer bindings.
            try
            {
                DateTime currentMtime = File.Exists(StorePath) ? File.GetLastWriteTimeUtc(StorePath) : DateTime.MinValue;
                if (_overrides != null && currentMtime == _loadedMtimeUtc)
                    return _overrides;

                // No lock: writers replace the file with one atomic rename, so
                // a read sees the old map or the new one. Taking the lock here
                // would stall the UI thread on every lookup while another
                // process holds it. A read that loses a race fails and is
                // retried on the next call.
                Dictionary<string, string> fresh = ReadDiskMapUnlocked(out DateTime mtime);
                // Windows bind from the first map they read, so that revision
                // needs no Changed.
                if (_overrides == null)
                    _notifiedMtimeUtc = mtime;
                bool unnotified = _overrides != null && mtime != _notifiedMtimeUtc;
                _overrides = fresh;
                _loadedMtimeUtc = mtime;
                // A lookup picked up a revision the windows haven't heard
                // about (the watcher's retries ran out first). Notify from the
                // dispatcher: lookups run inside Settings row refreshes, and an
                // inline Changed would re-enter them.
                if (unnotified)
                    _ = _dispatcher?.TryEnqueue(ReloadIfChangedExternally);
                return _overrides;
            }
            catch
            {
                // Unreadable (locked mid-replace, corrupt): use the last good
                // map, and leave the recorded mtime alone so the next call
                // retries instead of caching the failure. Writes re-read the
                // file under the lock and refuse to replace an unreadable one.
                _overrides ??= [];
                return _overrides;
            }
        }

        /// <summary>
        /// Picks up edits saved by other profile processes (they share the
        /// file): when it changes on disk, the map reloads and Changed fires
        /// so open windows rebind live. Call on the UI thread; idempotent.
        /// </summary>
        public static void WatchForExternalChanges()
        {
            if (_watcher != null)
                return;
            _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            string? dir = Path.GetDirectoryName(StorePath);
            if (_dispatcher == null || string.IsNullOrEmpty(dir))
                return;
            try
            {
                _ = Directory.CreateDirectory(dir);
                // The prefix also matches the temp files a writer renames over the store.
                var watcher = new FileSystemWatcher(dir, "shortcut_overrides*")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                watcher.Changed += OnStoreTouched;
                watcher.Created += OnStoreTouched;
                watcher.Deleted += OnStoreTouched;
                watcher.Renamed += OnStoreTouched;
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"ShortcutOverrides: cannot watch {dir}: {ex.Message}");
            }
        }

        // Raised on a thread-pool thread; coalesced onto the UI thread.
        private static void OnStoreTouched(object sender, FileSystemEventArgs e)
        {
            if (_externalCheckQueued || _dispatcher == null)
                return;
            _externalCheckQueued = true;
            if (!_dispatcher.TryEnqueue(OnExternalChange))
                _externalCheckQueued = false;
        }

        private static void OnExternalChange()
        {
            _externalCheckQueued = false;
            _retriesLeft = MaxReloadRetries;
            _retryTimer?.Stop();
            ReloadIfChangedExternally();
        }

        private static void ReloadIfChangedExternally()
        {
            DateTime current;
            try
            {
                current = File.Exists(StorePath) ? File.GetLastWriteTimeUtc(StorePath) : DateTime.MinValue;
            }
            catch
            {
                ScheduleReloadRetry();
                return;
            }
            // Our own writes record their mtime, so they don't re-notify.
            if (current == _notifiedMtimeUtc)
                return;
            _ = Load();
            // A failed reload keeps the old revision; try again shortly.
            if (_loadedMtimeUtc != current)
            {
                ScheduleReloadRetry();
                return;
            }
            _notifiedMtimeUtc = current;
            Changed?.Invoke();
        }

        private static void ScheduleReloadRetry()
        {
            if (_retriesLeft <= 0 || _dispatcher == null)
                return;
            _retriesLeft--;
            if (_retryTimer == null)
            {
                _retryTimer = _dispatcher.CreateTimer();
                _retryTimer.Interval = TimeSpan.FromMilliseconds(500);
                _retryTimer.IsRepeating = false;
                _retryTimer.Tick += (_, _) => ReloadIfChangedExternally();
            }
            _retryTimer.Start();
        }

        public static KeyCombo GetEffective(string id, KeyCombo defaultCombo)
        {
            Dictionary<string, string> map = Load();
            if (map.TryGetValue(id, out string? raw) && KeyCombo.TryParseGtkAccel(raw, out KeyCombo combo))
                return combo;
            return defaultCombo;
        }

        public static bool HasOverride(string id) => Load().ContainsKey(id);

        /// <summary>
        /// Returns the DisplayName of another built-in shortcut currently bound
        /// to <paramref name="combo"/>, or null if free.
        /// </summary>
        public static string? ConflictFor(string excludeId, KeyCombo combo)
        {
            foreach (BuiltinShortcutInfo info in _registry)
            {
                if (info.Id == excludeId)
                    continue;
                if (GetEffective(info.Id, info.DefaultCombo) == combo)
                    return info.DisplayName;
            }
            return null;
        }

        /// <summary>Like WithCrossProcessLock, but a lock timeout counts as a failed save.</summary>
        private static bool TrySaveWithCrossProcessLock(Func<bool> save)
        {
            try
            {
                return WithCrossProcessLock(save);
            }
            catch (TimeoutException ex)
            {
                OrionBackend.LogWarning($"ShortcutOverrides: {ex.Message}; not saving");
                return false;
            }
        }

        public static bool SetOverride(string id, KeyCombo? combo)
        {
            BuiltinShortcutInfo? info = _registry.FirstOrDefault(x => x.Id == id);
            bool saved = TrySaveWithCrossProcessLock(() =>
            {
                Dictionary<string, string> map;
                try { map = ReadDiskMapUnlocked(out _); }
                catch { return false; }

                if (combo is null || (info != null && combo.Value == info.DefaultCombo))
                    _ = map.Remove(id);
                else
                    map[id] = combo.Value.ToGtkAccelString();

                if (!WriteDiskMapUnlocked(map, out DateTime newMtime))
                    return false;

                _overrides = map;
                _loadedMtimeUtc = newMtime;
                _notifiedMtimeUtc = newMtime;
                return true;
            });

            if (saved)
                Changed?.Invoke();
            return saved;
        }

        public static bool ResetAll()
        {
            bool saved = TrySaveWithCrossProcessLock(() =>
            {
                Dictionary<string, string> empty = [];
                if (!WriteDiskMapUnlocked(empty, out DateTime newMtime))
                    return false;
                _overrides = empty;
                _loadedMtimeUtc = newMtime;
                _notifiedMtimeUtc = newMtime;
                return true;
            });

            if (saved)
                Changed?.Invoke();
            return saved;
        }
    }
}
