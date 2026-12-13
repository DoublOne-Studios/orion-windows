using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// Colour and optional emoji identity for a "space" (tab group) in the
    /// sidebar layout. Overrides are persisted locally keyed by group id;
    /// groups without an override keep the deterministic palette color.
    /// </summary>
    public static class SpaceColors
    {
        public static readonly (string Name, Color Color)[] NamedPalette =
        [
            ("Violet", Color.FromArgb(255, 0x8B, 0x7C, 0xFF)),
            ("Green",  Color.FromArgb(255, 0x2F, 0xB5, 0x8C)),
            ("Orange", Color.FromArgb(255, 0xE0, 0x89, 0x4B)),
            ("Blue",   Color.FromArgb(255, 0x5A, 0xA7, 0xFF)),
            ("Pink",   Color.FromArgb(255, 0xE0, 0x6C, 0x9F)),
            ("Gold",   Color.FromArgb(255, 0xC9, 0xA8, 0x3A)),
        ];

        private sealed class SpaceStyleStore
        {
            public Dictionary<long, int> Colors { get; set; } = [];
            public Dictionary<long, string> Emojis { get; set; } = [];
        }

        private static SpaceStyleStore? _store;

        private static string StorePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Orion", "space_styles.json");

        private static SpaceStyleStore LoadStore()
        {
            if (_store != null)
                return _store;
            try
            {
                if (File.Exists(StorePath))
                {
                    string json = File.ReadAllText(StorePath);
                    _store = JsonSerializer.Deserialize<SpaceStyleStore>(json) ?? new SpaceStyleStore();
                    return _store;
                }
            }
            catch
            {
                // Ignore corrupt/unreadable preference file and fall back to defaults.
            }
            _store = new SpaceStyleStore();
            return _store;
        }

        private static void SaveStore()
        {
            if (_store == null)
                return;
            try
            {
                string? dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir))
                    _ = Directory.CreateDirectory(dir);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(_store));
            }
            catch
            {
                // Best-effort persistence only.
            }
        }

        public static Color For(long groupId)
        {
            SpaceStyleStore store = LoadStore();
            if (store.Colors.TryGetValue(groupId, out int customIndex)
                && customIndex >= 0 && customIndex < NamedPalette.Length)
            {
                return NamedPalette[customIndex].Color;
            }
            long index = groupId % NamedPalette.Length;
            if (index < 0)
                index += NamedPalette.Length;
            return NamedPalette[index].Color;
        }

        public static void SetColorOverride(long groupId, int? paletteIndex)
        {
            SpaceStyleStore store = LoadStore();
            if (paletteIndex is int idx && idx >= 0 && idx < NamedPalette.Length)
                store.Colors[groupId] = idx;
            else
                _ = store.Colors.Remove(groupId);
            SaveStore();
        }

        public static string? GetEmoji(long groupId)
        {
            SpaceStyleStore store = LoadStore();
            return store.Emojis.TryGetValue(groupId, out string? emoji) && !string.IsNullOrWhiteSpace(emoji)
                ? emoji
                : null;
        }

        public static void SetEmojiOverride(long groupId, string? emoji)
        {
            SpaceStyleStore store = LoadStore();
            if (!string.IsNullOrWhiteSpace(emoji))
                store.Emojis[groupId] = emoji;
            else
                _ = store.Emojis.Remove(groupId);
            SaveStore();
        }

        /// <summary>Opaque mix of <paramref name="accent"/> into <paramref name="baseColor"/>, like CSS color-mix.</summary>
        public static Color Mix(Color baseColor, Color accent, double amount)
        {
            static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + ((b - a) * t));
            return Color.FromArgb(255, Lerp(baseColor.R, accent.R, amount), Lerp(baseColor.G, accent.G, amount), Lerp(baseColor.B, accent.B, amount));
        }

        /// <summary>The colour at the given alpha, for washes and selected states.</summary>
        public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
