using Microsoft.UI.Xaml.Media;
using System;
using Windows.UI;

namespace Orion
{
    /// <summary>
    /// Deterministic coloured rounded-square badges for websites and internal
    /// pages across the sidebar, start page, and command bar.
    /// </summary>
    public static class SiteBadges
    {
        private static readonly Color[] Palette =
        [
            Color.FromArgb(255, 0x3B, 0x76, 0xE6), // blue
            Color.FromArgb(255, 0xD9, 0x82, 0x3B), // amber/orange
            Color.FromArgb(255, 0x2B, 0xAC, 0x80), // emerald
            Color.FromArgb(255, 0x4E, 0x9B, 0xF5), // sky
            Color.FromArgb(255, 0xD9, 0x57, 0x76), // rose
            Color.FromArgb(255, 0x56, 0x5C, 0x6E), // neutral slate
            Color.FromArgb(255, 0xC2, 0x9B, 0x27), // gold
            Color.FromArgb(255, 0x7E, 0x6D, 0xF2), // violet
        ];

        public static readonly Color NewTabColor = Color.FromArgb(255, 0x7E, 0x6D, 0xF2);
        public static readonly Color InternalColor = Color.FromArgb(255, 0x55, 0x5A, 0x6B);

        public static Color ColorFor(string? url, string? title = null)
        {
            if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTabUrl(url))
                return NewTabColor;
            if (url.StartsWith("orion://", StringComparison.OrdinalIgnoreCase))
                return InternalColor;
            string key = HostOf(url);
            if (key.Length == 0)
                key = title ?? url;
            return Palette[StableHash(key) % Palette.Length];
        }

        public static SolidColorBrush BrushFor(string? url, string? title = null) =>
            new(ColorFor(url, title));

        public static string InitialFor(string? title, string? url)
        {
            if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTabUrl(url))
                return "+";
            if (url.StartsWith("orion://settings", StringComparison.OrdinalIgnoreCase))
                return "S";
            if (url.StartsWith("orion://downloads", StringComparison.OrdinalIgnoreCase))
                return "D";

            string host = HostOf(url);
            string source = !string.IsNullOrWhiteSpace(title) && !url.Equals(title, StringComparison.OrdinalIgnoreCase)
                ? title.Trim()
                : ShortSiteName(host);
            if (source.Length == 0)
                source = host;

            foreach (char c in source)
            {
                if (char.IsLetterOrDigit(c))
                    return char.ToUpperInvariant(c).ToString();
            }
            return "•";
        }

        public static string HostOf(string? url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.Host))
                return "";
            string host = uri.Host.ToLowerInvariant();
            return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        }

        /// <summary>Splits a URL into a clean host/page name and a muted "/path" suffix for the sidebar address pill.</summary>
        public static (string Primary, string Secondary) SplitAddressDisplay(string? url)
        {
            if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTabUrl(url))
                return ("", "");

            if (url.StartsWith("orion://", StringComparison.OrdinalIgnoreCase))
            {
                string rest = url["orion://".Length..].Trim('/');
                int slash = rest.IndexOf('/');
                string page = slash >= 0 ? rest[..slash] : rest;
                string sub = slash >= 0 ? rest[slash..] : "";
                string nice = page.Length > 0 ? char.ToUpperInvariant(page[0]) + page[1..] : "Orion";
                return (nice, sub);
            }

            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !string.IsNullOrEmpty(uri.Host))
            {
                string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? uri.Host[4..]
                    : uri.Host;
                string path = uri.PathAndQuery;
                if (path == "/")
                    path = "";
                return (host, path);
            }

            return (url, "");
        }

        public static string ShortSiteName(string host)
        {
            string[] parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
            string label = parts.Length >= 2 ? parts[^2] : host;
            return label.Length == 0 ? host : char.ToUpperInvariant(label[0]) + label[1..];
        }

        public static int StableHash(string s)
        {
            unchecked
            {
                int h = 17;
                foreach (char c in s)
                    h = (h * 31) + c;
                return h & 0x7FFFFFFF;
            }
        }
    }
}
