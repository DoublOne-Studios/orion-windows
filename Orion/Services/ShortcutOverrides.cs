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

        private static T WithCrossProcessLock<T>(Func<T> action)
        {
            using var mutex = new Mutex(false, @"Local\Orion_ShortcutOverrides_V1");
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { acquired = true; }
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
            try
            {
                string? dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir))
                    _ = Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir!, $"shortcut_overrides.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tmp, JsonSerializer.Serialize(map));
                File.Move(tmp, StorePath, overwrite: true);
                mtimeUtc = File.GetLastWriteTimeUtc(StorePath);
                return true;
            }
            catch
            {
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

                Dictionary<string, string> fresh = WithCrossProcessLock(() => ReadDiskMapUnlocked(out _loadedMtimeUtc));
                _overrides = fresh;
                return _overrides;
            }
            catch
            {
                _overrides ??= [];
                return _overrides;
            }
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

        public static bool SetOverride(string id, KeyCombo? combo)
        {
            BuiltinShortcutInfo? info = _registry.FirstOrDefault(x => x.Id == id);
            bool saved = WithCrossProcessLock(() =>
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
                return true;
            });

            if (saved)
                Changed?.Invoke();
            return saved;
        }

        public static bool ResetAll()
        {
            bool saved = WithCrossProcessLock(() =>
            {
                Dictionary<string, string> empty = [];
                if (!WriteDiskMapUnlocked(empty, out DateTime newMtime))
                    return false;
                _overrides = empty;
                _loadedMtimeUtc = newMtime;
                return true;
            });

            if (saved)
                Changed?.Invoke();
            return saved;
        }
    }
}
