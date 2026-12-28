using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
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

        /// <summary>
        /// Runs a file operation, retrying briefly when another program
        /// (antivirus, the search indexer, a backup tool) holds the file:
        /// on Windows they often open a file right after it is written.
        /// A missing file is an answer, not a lock, so it is not retried.
        /// </summary>
        private static T WithFileRetry<T>(Func<T> operation)
        {
            const int attempts = 4;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return operation();
                }
                catch (Exception ex) when (attempt < attempts
                    && ex is (IOException or UnauthorizedAccessException)
                        and not (FileNotFoundException or DirectoryNotFoundException))
                {
                    Thread.Sleep(25 * attempt);
                }
            }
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
                loaded = JsonSerializer.Deserialize<SpaceStyleStore>(WithFileRetry(() => File.ReadAllText(path)));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // No styles saved yet: an empty baseline.
            }
            catch (JsonException)
            {
                // Corrupt file: nothing recoverable, start from defaults.
            }
            catch (Exception ex)
            {
                // Locked, access denied, I/O error: possibly transient.
                OrionBackend.LogWarning($"SpaceColors: cannot read space styles for profile {profileId}: {ex.GetType().Name}: {ex.Message}");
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
                string json = JsonSerializer.Serialize(store);
                string temp = tempPath;
                _ = WithFileRetry(() => { File.WriteAllText(temp, json); return true; });
                _ = WithFileRetry(() => { File.Move(temp, path, overwrite: true); return true; });
                tempPath = null;
                return true;
            }
            catch (Exception ex)
            {
                OrionBackend.LogWarning($"SpaceColors: cannot save space styles for profile {profileId}: {ex.GetType().Name}: {ex.Message}");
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

        /// <summary>The colour at the given alpha, for washes and selected states.</summary>
        public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
