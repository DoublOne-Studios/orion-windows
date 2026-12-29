using System;
using System.IO;
using Xunit;

namespace Orion
{
    public class LaunchUrlTests
    {
        private const string Exe = "\"C:\\Orion\\Orion.exe\"";

        [Theory]
        [InlineData("https://example.com/a?b=c#d")]
        [InlineData("http://example.com")]
        [InlineData("https://example.com/x?sig=a%2Fb%7E")]
        public void WebUrl_IsKeptAsIs(string url)
        {
            Assert.Equal(url, LaunchUrl.Normalize(url));
            Assert.Equal(url, LaunchUrl.Normalize($"\"{url}\""));
            Assert.Equal(url, LaunchUrl.FromCommandLine($"{Exe} {url}", [url]));
            Assert.Equal(url, LaunchUrl.FromCommandLine($"{Exe} --single-argument {url}", ["--single-argument", url]));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("example")]
        [InlineData("javascript:alert(1)")]
        [InlineData("orion://settings")]
        [InlineData("chrome://settings")]
        [InlineData("data:text/html,hi")]
        [InlineData("file:///C:/does-not-exist-orion.html")]
        public void AnythingElse_IsRefused(string? value) => Assert.Null(LaunchUrl.Normalize(value));

        [Fact]
        public void OnlyFlags_CarryNoUrl() =>
            Assert.Null(LaunchUrl.FromCommandLine($"{Exe} --profile=2", ["--profile=2"]));

        [Fact]
        public void QuotesInALink_CannotAddFlags()
        {
            string[] args = ["--single-argument", "https://example.com/", "--profile=9"];
            string? url = LaunchUrl.FromCommandLine(
                $"{Exe} --single-argument https://example.com/\" --profile=9", args);

            Assert.NotNull(url);
            Assert.StartsWith("https://example.com/", url);
            Assert.DoesNotContain(' ', url);
            Assert.DoesNotContain('"', url);
            Assert.Empty(LaunchUrl.FlagArgs(args));
        }

        [Fact]
        public void LocalHtmlFile_BecomesFileUrl()
        {
            string html = Path.Combine(Path.GetTempPath(), $"orion test {Guid.NewGuid():N}.html");
            string text = Path.ChangeExtension(html, ".txt");
            File.WriteAllText(html, "");
            File.WriteAllText(text, "");
            try
            {
                Assert.Equal(new Uri(html).AbsoluteUri, LaunchUrl.Normalize(html));
                Assert.Null(LaunchUrl.Normalize(text));
            }
            finally
            {
                File.Delete(html);
                File.Delete(text);
            }
        }
    }
}
