using System;
using Xunit;

namespace Orion
{
    public class NormalizeUrlTests
    {
        [Theory]
        [InlineData("http://example.com")]
        [InlineData("https://kagi.com/stats")]
        [InlineData("about:blank")]
        [InlineData("orion://settings")]
        public void AlreadyHasScheme_ReturnsUnchanged(string input) => Assert.Equal(input, MainWindowViewModel.NormalizeUrl(input));

        [Theory]
        [InlineData("example.com", "https://example.com")]
        [InlineData("kagi.com/search", "https://kagi.com/search")]
        [InlineData("192.168.1.1", "https://192.168.1.1")]
        public void LooksLikeUrl_PrefixesHttps(string input, string expected) => Assert.Equal(expected, MainWindowViewModel.NormalizeUrl(input));

        [Theory]
        [InlineData("hello world")]
        [InlineData("python tutorial")]
        public void SearchQuery_DefaultsToKagi(string query)
        {
            string result = MainWindowViewModel.NormalizeUrl(query);
            Assert.StartsWith("https://kagi.com/search?q=", result);
            Assert.Contains(Uri.EscapeDataString(query), result);
        }

        [Theory]
        [InlineData("hello world", "https://www.google.com/search?q=%s", "https://www.google.com/search?q=hello%20world")]
        [InlineData("rust lang", "https://duckduckgo.com/?q=%s", "https://duckduckgo.com/?q=rust%20lang")]
        public void SearchQuery_UsesProvidedTemplate(string query, string template, string expected) => Assert.Equal(expected, MainWindowViewModel.NormalizeUrl(query, template));

        [Theory]
        [InlineData("todo: buy milk")]
        [InlineData("re:invent")]
        [InlineData("note:remember")]
        [InlineData("hello")]
        [InlineData("what is 1.5 times 2")]
        [InlineData(".")]
        [InlineData("a..b")]
        [InlineData("")]
        [InlineData("   ")]
        public void WordColonAndPlainText_AreSearches(string input) => Assert.Null(MainWindowViewModel.TryResolveAddress(input));

        [Theory]
        [InlineData("localhost:3000", "http://localhost:3000")]
        [InlineData("localhost", "http://localhost")]
        [InlineData("localhost/admin", "http://localhost/admin")]
        [InlineData("devbox:8080/api", "http://devbox:8080/api")]
        [InlineData("192.168.1.1:8443", "http://192.168.1.1:8443")]
        [InlineData("example.com", "https://example.com")]
        [InlineData("  example.com  ", "https://example.com")]
        [InlineData("example.com.", "https://example.com.")]
        [InlineData("orion://settings", "orion://settings")]
        [InlineData("about:blank", "about:blank")]
        [InlineData("https://kagi.com/stats", "https://kagi.com/stats")]
        [InlineData("myapp://open", "myapp://open")]
        public void Addresses_Resolve(string input, string expected) => Assert.Equal(expected, MainWindowViewModel.TryResolveAddress(input));

        [Fact]
        public void WordColon_NormalizesToSearch() =>
            Assert.StartsWith("https://kagi.com/search?q=re%3Ainvent", MainWindowViewModel.NormalizeUrl("re:invent"));
    }
}
