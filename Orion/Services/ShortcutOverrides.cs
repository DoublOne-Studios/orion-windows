using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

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
    /// %LOCALAPPDATA%\Orion\shortcut_overrides.json and notifies open windows
    /// to rebind live without restarting.
    /// </summary>
    public static class ShortcutOverrides
    {
        private static readonly List<BuiltinShortcutInfo> _registry = [];
        private static Dictionary<string, string>? _overrides;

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

        private static Dictionary<string, string> Load()
        {
            if (_overrides != null)
                return _overrides;
            try
            {
                if (File.Exists(StorePath))
                {
                    string json = File.ReadAllText(StorePath);
                    _overrides = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
                    return _overrides;
                }
            }
            catch
            {
                // Corrupt or unreadable file — fall back to defaults.
            }
            _overrides = [];
            return _overrides;
        }

        private static void Save()
        {
            if (_overrides == null)
                return;
            try
            {
                string? dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir))
                    _ = Directory.CreateDirectory(dir);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(_overrides));
            }
            catch
            {
                // Best-effort persistence.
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

        public static void SetOverride(string id, KeyCombo? combo)
        {
            Dictionary<string, string> map = Load();
            BuiltinShortcutInfo? info = _registry.FirstOrDefault(x => x.Id == id);
            if (combo is null || (info != null && combo.Value == info.DefaultCombo))
                _ = map.Remove(id);
            else
                map[id] = combo.Value.ToGtkAccelString();
            Save();
            Changed?.Invoke();
        }

        public static void ResetAll()
        {
            Dictionary<string, string> map = Load();
            if (map.Count == 0)
                return;
            map.Clear();
            Save();
            Changed?.Invoke();
        }
    }
}
