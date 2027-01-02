using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Orion
{
    public sealed class FilterListsTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "orion-lists-" + Guid.NewGuid().ToString("N"));
        private readonly FakeServer _server = new();
        private readonly FilterLists _lists;

        public FilterListsTests() => _lists = new FilterLists(_folder, new HttpClient(_server));

        public void Dispose()
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, recursive: true);
        }

        private static Task<bool> Update(FilterLists lists) => lists.UpdateAsync(TestContext.Current.CancellationToken);

        private string[] FileNames() => [.. Directory.GetFiles(_folder).Select(path => Path.GetFileName(path)).Order()];

        [Fact]
        public async Task Update_DownloadsBothListsOnce()
        {
            Assert.Null(_lists.UpdatedAt);
            Assert.True(await Update(_lists));
            Assert.Equal(["easylist.txt", "easyprivacy.txt"], FileNames());
            Assert.NotNull(_lists.UpdatedAt);

            Assert.False(await Update(_lists));
            Assert.Equal(2, _server.Requests.Count);
            Assert.All(_server.Requests, uri => Assert.Equal("https", uri.Scheme));
        }

        [Theory]
        [InlineData(-5)]
        [InlineData(5)]
        public async Task Update_ReplacesOnlyAListThatIsOldOrFromTheFuture(int days)
        {
            Assert.True(await Update(_lists));
            File.SetLastWriteTimeUtc(Path.Combine(_folder, "easylist.txt"), DateTime.UtcNow.AddDays(days));
            _server.Requests.Clear();
            _server.Content = "[Adblock Plus 2.0]\n! newer\n";

            Assert.True(await Update(_lists));
            Assert.EndsWith("/easylist.txt", Assert.Single(_server.Requests).AbsolutePath);
            Assert.Contains("newer", File.ReadAllText(Path.Combine(_folder, "easylist.txt")));
            Assert.DoesNotContain("newer", File.ReadAllText(Path.Combine(_folder, "easyprivacy.txt")));
        }

        [Fact]
        public async Task Update_KeepsTheOldListsWhenTheAnswerIsSomethingElse()
        {
            Assert.True(await Update(_lists));
            foreach (string name in FileNames())
                File.SetLastWriteTimeUtc(Path.Combine(_folder, name), DateTime.UtcNow.AddDays(-5));

            _server.Content = "<html>Sign in to the Wi-Fi</html>";
            _ = await Assert.ThrowsAsync<InvalidDataException>(() => Update(_lists));
            _server.Status = HttpStatusCode.NotFound;
            _ = await Assert.ThrowsAsync<HttpRequestException>(() => Update(_lists));

            Assert.Equal(["easylist.txt", "easyprivacy.txt"], FileNames());
            Assert.StartsWith("[Adblock", File.ReadAllText(Path.Combine(_folder, "easylist.txt")));
        }

        private sealed class FakeServer : HttpMessageHandler
        {
            public List<Uri> Requests { get; } = [];
            public string Content { get; set; } = "[Adblock Plus 2.0]\n||ads.example^\n";
            public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                lock (Requests)
                    Requests.Add(request.RequestUri!);
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Content) });
            }
        }
    }
}
