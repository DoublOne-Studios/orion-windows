using System;
using System.IO;
using Xunit;

namespace Orion
{
    public sealed class ChromeExtensionManifestTests : IDisposable
    {
        private const string Id = "ddkjiahejlhfcafbddmgiahcphecmpfh";
        private readonly string _folder = Directory.CreateTempSubdirectory("orion-extension-").FullName;

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private void Write(string path, string content)
        {
            string full = Path.Combine(_folder, path);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        [Fact]
        public void ReadsNamePopupOptionsAndIcon()
        {
            Write("manifest.json", """
                {
                  // comments are allowed
                  "name": "Blocker",
                  "action": { "default_popup": "/popup.html", "default_icon": { "16": "16.png", "32": "img/32.png", "64": "64.png" } },
                  "options_ui": { "page": "options.html" },
                }
                """);
            Write("img/32.png", "icon");

            ExtensionToolbarItem? item = ChromeExtensionManifest.Read(Id, _folder);

            Assert.NotNull(item);
            Assert.Equal("Blocker", item.Title);
            Assert.Equal($"chrome-extension://{Id}/popup.html", item.PopupUri);
            Assert.Equal($"chrome-extension://{Id}/options.html", item.OptionsUri);
            Assert.Equal("icon"u8.ToArray(), item.IconData);
        }

        [Fact]
        public void NameComesFromTheDefaultLocale()
        {
            Write("manifest.json", """{ "name": "__MSG_appName__", "default_locale": "xx" }""");
            Write("_locales/xx/messages.json", """{ "AppName": { "message": "Translated" } }""");

            Assert.Equal("Translated", ChromeExtensionManifest.Read(Id, _folder)?.Title);
        }

        [Theory]
        [InlineData("Product __MSG_appName__", "Product Translated")]
        [InlineData("__MSG_appName__ Plus __MSG_app_name__", "Translated Plus Other")]
        [InlineData("__MSG_missing__", Id)]
        public void EveryMessageInTheNameIsReplaced(string name, string expected)
        {
            Write("manifest.json", $$"""{ "name": "{{name}}", "default_locale": "xx" }""");
            Write("_locales/xx/messages.json", """{ "appName": { "message": "Translated" }, "app_name": { "message": "Other" } }""");

            Assert.Equal(expected, ChromeExtensionManifest.Read(Id, _folder)?.Title);
        }

        [Fact]
        public void LockedIconKeepsTheExtension()
        {
            Write("manifest.json", """{ "name": "Busy", "icons": { "48": "48.png" } }""");
            Write("48.png", "icon");
            using FileStream locked = new(Path.Combine(_folder, "48.png"), FileMode.Open, FileAccess.Read, FileShare.None);

            ExtensionToolbarItem? item = ChromeExtensionManifest.Read(Id, _folder);

            Assert.Equal("Busy", item?.Title);
            Assert.Null(item?.IconData);
        }

        [Fact]
        public void WithoutAnActionThereIsNoPopup()
        {
            Write("manifest.json", """{ "name": "Quiet", "icons": { "128": "missing.png" }, "options_page": "o.html" }""");

            ExtensionToolbarItem? item = ChromeExtensionManifest.Read(Id, _folder);

            Assert.Equal("", item?.PopupUri);
            Assert.Equal($"chrome-extension://{Id}/o.html", item?.OptionsUri);
            Assert.Null(item?.IconData);
        }

        [Fact]
        public void IconOutsideTheFolderIsIgnored()
        {
            Write("inner/manifest.json", """{ "name": "Escape", "icons": { "48": "../secret.png" } }""");
            Write("secret.png", "secret");

            Assert.Null(ChromeExtensionManifest.Read(Id, Path.Combine(_folder, "inner"))?.IconData);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("not json")]
        [InlineData("[]")]
        public void UnreadableManifestGivesNothing(string? manifest)
        {
            if (manifest != null)
                Write("manifest.json", manifest);

            Assert.Null(ChromeExtensionManifest.Read(Id, _folder));
        }
    }
}
