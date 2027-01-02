using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Orion
{
    /// <summary>
    /// The ad blocker's filter lists: a folder of .txt files, downloaded from
    /// the lists' own site and refreshed when they get old. Processes of other
    /// profiles share the folder.
    /// </summary>
    internal sealed class FilterLists(string folder, HttpClient client)
    {
        private sealed record Source(string FileName, string Url);

        private static readonly Source[] s_sources =
        [
            new("easylist.txt", "https://easylist.to/easylist/easylist.txt"),
            new("easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt"),
        ];

        /// <summary>The lists ask for a refresh after four days.</summary>
        internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(4);

        public string Folder => folder;

        /// <summary>When the oldest list was downloaded (UTC); null while one is missing.</summary>
        public DateTime? UpdatedAt
        {
            get
            {
                FileInfo[] files = [.. s_sources.Select(source => new FileInfo(PathOf(source)))];
                return files.All(file => file.Exists) ? files.Min(file => file.LastWriteTimeUtc) : null;
            }
        }

        private string PathOf(Source source) => Path.Combine(folder, source.FileName);

        private bool IsCurrent(Source source)
        {
            var file = new FileInfo(PathOf(source));
            // A date in the future (the clock was wrong) would never get old.
            return file.Exists && (DateTime.UtcNow - file.LastWriteTimeUtc).Duration() < MaxAge;
        }

        /// <summary>
        /// Downloads the missing and old lists. True when any file changed.
        /// Throws when a download fails; the lists already there stay.
        /// </summary>
        public async Task<bool> UpdateAsync(CancellationToken cancel = default)
        {
            Source[] old = [.. s_sources.Where(source => !IsCurrent(source))];
            await Task.WhenAll(old.Select(source => DownloadAsync(source, cancel)));
            return old.Length > 0;
        }

        private async Task DownloadAsync(Source source, CancellationToken cancel)
        {
            byte[] content = await client.GetByteArrayAsync(source.Url, cancel).ConfigureAwait(false);
            // Hotel Wi-Fi and the like answer with a sign-in page.
            if (!content.AsSpan().StartsWith("[Adblock"u8))
                throw new InvalidDataException($"{source.Url} isn't a filter list");

            _ = Directory.CreateDirectory(folder);
            // Another profile's Orion may read or replace the file right now.
            string temporary = PathOf(source) + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(temporary, content, cancel).ConfigureAwait(false);
                File.Move(temporary, PathOf(source), overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
