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
            ("Rose",   Color.FromArgb(255, 0xB8, 0x4A, 0x62)), // burgundy-rose (DoublOne Orion wave)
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

        private static readonly Dictionary<long, SpaceStyleStore> _storesByProfile = [];

        public static event Action<long>? Changed;

        private static long CurrentProfileId()
        {
            try { return OrionBackend.GetCurrentProfileId(); }
            catch { return 0; }
        }

        private static string StorePathForProfile(long profileId) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Orion", $"space_styles_{profileId}.json");

        /// <summary>The current profile's styles, for display; defaults while the file can't be read.</summary>
        private static SpaceStyleStore LoadStore()
        {
            _ = TryLoadStore(out SpaceStyleStore store);
            return store;
        }

        /// <summary>
        /// Loads the current profile's styles. False when the file exists but
        /// could not be read (locked, access denied, I/O error): the defaults
        /// returned then are not cached, so the next call reads again, and
        /// writers must not use them as a baseline, which would replace every
        /// saved choice. A missing file or unparseable JSON is a real (empty)
        /// baseline.
        /// </summary>
        private static bool TryLoadStore(out SpaceStyleStore store)
        {
            long profileId = CurrentProfileId();
            if (_storesByProfile.TryGetValue(profileId, out SpaceStyleStore? cached))
            {
                store = cached;
                return true;
            }

            SpaceStyleStore? loaded = null;
            try
            {
                // Read directly: File.Exists also answers false when access
                // fails, which would make an unreadable file look missing.
                string path = StorePathForProfile(profileId);
                loaded = JsonSerializer.Deserialize<SpaceStyleStore>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // No styles saved yet: an empty baseline.
            }
            catch (JsonException)
            {
                // Corrupt file: nothing recoverable, start from defaults.
            }
            catch (Exception)
            {
                // Locked, access denied, I/O error: possibly transient.
                store = new SpaceStyleStore();
                return false;
            }

            loaded ??= new SpaceStyleStore();
            loaded.Colors ??= [];
            loaded.Emojis ??= [];
            _storesByProfile[profileId] = loaded;
            store = loaded;
            return true;
        }

        private static bool SaveStore(long profileId, SpaceStyleStore store)
        {
            string? tempPath = null;
            try
            {
                string path = StorePathForProfile(profileId);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    _ = Directory.CreateDirectory(dir);
                tempPath = Path.Combine(dir!, $"space_styles_{profileId}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tempPath, JsonSerializer.Serialize(store));
                File.Move(tempPath, path, overwrite: true);
                tempPath = null;
                return true;
            }
            catch
            {
                if (tempPath != null)
                {
                    try { File.Delete(tempPath); }
                    catch { /* ignore temp cleanup failure */ }
                }
                return false;
            }
        }

        private static bool MutateStore(long notifyGroupId, Func<SpaceStyleStore, bool> mutator)
        {
            long profileId = CurrentProfileId();
            // Never write from defaults standing in for an unreadable file.
            if (!TryLoadStore(out SpaceStyleStore current))
                return false;
            var candidate = new SpaceStyleStore
            {
                Colors = new Dictionary<long, int>(current.Colors),
                Emojis = new Dictionary<long, string>(current.Emojis),
            };
            if (!mutator(candidate))
                return true;
            if (!SaveStore(profileId, candidate))
                return false;
            _storesByProfile[profileId] = candidate;
            Changed?.Invoke(notifyGroupId);
            return true;
        }

        // Group ID 0 is no persisted group (a failed allocation, or a private
        // window's in-memory space): it never gets or shows a stored style.

        public static Color For(long groupId)
        {
            SpaceStyleStore store = LoadStore();
            if (groupId != 0 && store.Colors.TryGetValue(groupId, out int customIndex)
                && customIndex >= 0 && customIndex < NamedPalette.Length)
            {
                return NamedPalette[customIndex].Color;
            }
            long index = groupId % NamedPalette.Length;
            if (index < 0)
                index += NamedPalette.Length;
            return NamedPalette[index].Color;
        }

        public static bool SetColorOverride(long groupId, int? paletteIndex) =>
            groupId != 0 && MutateStore(groupId, store =>
            {
                if (paletteIndex is int idx && idx >= 0 && idx < NamedPalette.Length)
                    store.Colors[groupId] = idx;
                else
                    _ = store.Colors.Remove(groupId);
                return true;
            });

        public static string? GetEmoji(long groupId)
        {
            SpaceStyleStore store = LoadStore();
            return groupId != 0 && store.Emojis.TryGetValue(groupId, out string? emoji) && !string.IsNullOrWhiteSpace(emoji)
                ? emoji
                : null;
        }

        public static bool SetEmojiOverride(long groupId, string? emoji) =>
            groupId != 0 && MutateStore(groupId, store =>
            {
                if (!string.IsNullOrWhiteSpace(emoji))
                    store.Emojis[groupId] = emoji;
                else
                    _ = store.Emojis.Remove(groupId);
                return true;
            });

        public static bool CopyOverrides(long fromGroupId, long toGroupId)
        {
            if (fromGroupId == toGroupId)
                return true;
            if (toGroupId == 0)
                return false;
            return MutateStore(toGroupId, store =>
            {
                bool copied = false;
                if (store.Colors.TryGetValue(fromGroupId, out int colorIndex))
                {
                    store.Colors[toGroupId] = colorIndex;
                    copied = true;
                }
                if (store.Emojis.TryGetValue(fromGroupId, out string? emoji) && !string.IsNullOrWhiteSpace(emoji))
                {
                    store.Emojis[toGroupId] = emoji;
                    copied = true;
                }
                return copied;
            });
        }

        /// <summary>Forgets a deleted space's color and emoji; a no-op when it has neither.</summary>
        public static bool RemoveOverrides(long groupId) =>
            MutateStore(groupId, store => store.Colors.Remove(groupId) | store.Emojis.Remove(groupId));

        /// <summary>Opaque mix of <paramref name="accent"/> into <paramref name="baseColor"/>, like CSS color-mix.</summary>
        public static Color Mix(Color baseColor, Color accent, double amount)
        {
            static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + ((b - a) * t));
            return Color.FromArgb(255, Lerp(baseColor.R, accent.R, amount), Lerp(baseColor.G, accent.G, amount), Lerp(baseColor.B, accent.B, amount));
        }

        /// <summary>
        /// The colour as a text selection highlight. WinUI always draws
        /// selected text white and ignores the highlight's alpha, so lighter
        /// colours are darkened (same hue) until white reads well on them:
        /// 4.5:1, the WCAG AA contrast for normal text.
        /// </summary>
        public static Color TextHighlight(Color color)
        {
            Color black = Color.FromArgb(255, 0, 0, 0);
            Color result = Mix(color, black, 0);
            for (double amount = 0.01; ContrastWithWhite(result) < 4.5; amount += 0.01)
                result = Mix(color, black, amount);
            return result;
        }

        /// <summary>WCAG contrast ratio between white and the colour, from 1 (white) to 21 (black).</summary>
        public static double ContrastWithWhite(Color color)
        {
            static double Linear(byte channel)
            {
                double c = channel / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            double luminance = (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
            return 1.05 / (luminance + 0.05);
        }

        /// <summary>The colour at the given alpha, for washes and selected states.</summary>
        public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
