using System;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// Colour identity for a "space" (tab group) in the sidebar layout. Tab groups
    /// carry no stored colour yet, so the colour is derived from the group id:
    /// stable across launches, and distinct for neighbouring ids.
    /// </summary>
    public static class SpaceColors
    {
        private static readonly Color[] Palette =
        [
            Color.FromArgb(255, 0xB8, 0x4A, 0x62), // burgundy-rose (DoublOne Orion wave)
            Color.FromArgb(255, 0x2F, 0xB5, 0x8C), // green
            Color.FromArgb(255, 0xE0, 0x89, 0x4B), // orange
            Color.FromArgb(255, 0x5A, 0xA7, 0xFF), // blue
            Color.FromArgb(255, 0xE0, 0x6C, 0x9F), // pink
            Color.FromArgb(255, 0xC9, 0xA8, 0x3A), // gold
        ];

        public static Color For(long groupId)
        {
            long index = groupId % Palette.Length;
            if (index < 0)
                index += Palette.Length;
            return Palette[index];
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
