using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orion
{
    /// <summary>
    /// Reads what Orion's toolbar needs from an extension Chromium has
    /// installed: its name, icon, popup page and options page.
    /// </summary>
    internal static partial class ChromeExtensionManifest
    {
        private const int PreferredIconSize = 32;

        // Manifests may have comments, and some have trailing commas.
        private static readonly JsonDocumentOptions JsonOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>Null when the folder holds no readable manifest.</summary>
        public static ExtensionToolbarItem? Read(string id, string folder)
        {
            try
            {
                using JsonDocument manifest = Parse(Path.Combine(folder, "manifest.json"));
                JsonElement root = manifest.RootElement;
                JsonElement? action = Object(root, "action") ?? Object(root, "browser_action") ?? Object(root, "page_action");

                return new ExtensionToolbarItem
                {
                    Id = id,
                    Title = Localize(Text(root, "name"), folder, Text(root, "default_locale")) is { Length: > 0 } name ? name : id,
                    PopupUri = PageUri(id, action is { } a ? Text(a, "default_popup") : ""),
                    OptionsUri = PageUri(id, Object(root, "options_ui") is { } options && Text(options, "page") is { Length: > 0 } page
                        ? page : Text(root, "options_page")),
                    IconData = ReadIcon(folder, action, root),
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private static JsonDocument Parse(string path) => JsonDocument.Parse(File.ReadAllText(path), JsonOptions);

        private static string PageUri(string id, string page) =>
            page.Length == 0 ? "" : $"chrome-extension://{id}/{page.TrimStart('/')}";

        private static JsonElement? Object(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value : null;

        private static string Text(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "" : "";

        [GeneratedRegex("__MSG_([A-Za-z0-9_@]+?)__")]
        private static partial Regex MessageToken();

        // Each "__MSG_name__" points into _locales\<language>\messages.json.
        private static string Localize(string text, string folder, string defaultLocale) =>
            MessageToken().Replace(text, token => Message(token.Groups[1].Value, folder, defaultLocale)).Trim();

        private static string Message(string key, string folder, string defaultLocale)
        {
            string language = CultureInfo.CurrentUICulture.Name.Replace('-', '_');
            foreach (string locale in new[] { language, language.Split('_')[0], defaultLocale })
            {
                string path = Path.Combine(folder, "_locales", locale, "messages.json");
                if (locale.Length == 0 || !File.Exists(path))
                    continue;
                using JsonDocument messages = Parse(path);
                // Message names are case-insensitive.
                foreach (JsonProperty message in messages.RootElement.EnumerateObject())
                {
                    if (message.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                        && message.Value.ValueKind == JsonValueKind.Object
                        && Text(message.Value, "message") is { Length: > 0 } translated)
                        return translated;
                }
            }
            return "";
        }

        private static byte[]? ReadIcon(string folder, JsonElement? action, JsonElement root)
        {
            string icon = action is { } a ? IconPath(a, "default_icon") : "";
            if (icon.Length == 0)
                icon = IconPath(root, "icons");
            if (icon.Length == 0)
                return null;

            // Only files of the extension itself.
            string path = Path.GetFullPath(Path.Combine(folder, icon.TrimStart('/')));
            if (!path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(path))
            {
                return null;
            }

            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The toolbar has a stand-in icon.
                return null;
            }
        }

        // One path, or one per size: the smallest that is still sharp.
        private static string IconPath(JsonElement parent, string name)
        {
            if (Object(parent, name) is not { } sizes)
            {
                return Text(parent, name);
            }

            List<(int Size, string Path)> icons = [.. sizes.EnumerateObject()
                .Where(icon => icon.Value.ValueKind == JsonValueKind.String && int.TryParse(icon.Name, out _))
                .Select(icon => (int.Parse(icon.Name, CultureInfo.InvariantCulture), icon.Value.GetString() ?? ""))
                .OrderBy(icon => icon.Item1)];
            return icons.Count == 0 ? "" : icons.Find(icon => icon.Size >= PreferredIconSize).Path ?? icons[^1].Path;
        }
    }
}
