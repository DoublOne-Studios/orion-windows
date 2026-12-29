using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// The page Windows asked Orion to open: a link clicked in another app or
    /// a local .html file, passed on the command line.
    /// </summary>
    internal static class LaunchUrl
    {
        /// <summary>
        /// Ends flag parsing: everything after it is one URL or path. The
        /// registered open command uses it (Chromium reads the same switch),
        /// so a link with quotes in it can't smuggle in extra flags.
        /// </summary>
        public const string SingleArgumentSwitch = "--single-argument";

        /// <summary>
        /// The URL to open, or null when this launch carries none.
        /// </summary>
        /// <param name="commandLine">The raw command line, exe included.</param>
        /// <param name="args">The parsed arguments, exe excluded.</param>
        public static string? FromCommandLine(string commandLine, IReadOnlyList<string> args)
        {
            string marker = $" {SingleArgumentSwitch} ";
            int index = commandLine.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
                return Normalize(commandLine[(index + marker.Length)..]);

            string? bare = args.FirstOrDefault(a => !a.StartsWith('-'));
            return bare == null ? null : Normalize(bare);
        }

        /// <summary>The arguments that may hold Orion's own flags.</summary>
        public static IEnumerable<string> FlagArgs(IEnumerable<string> args) =>
            args.TakeWhile(a => a != SingleArgumentSwitch);

        /// <summary>
        /// A web URL, or the file URL of a local HTML file that exists; null
        /// for anything else. Other apps choose this value, so internal and
        /// script schemes (orion:, chrome:, javascript:) are refused.
        /// </summary>
        public static string? Normalize(string? value)
        {
            value = value?.Trim();
            if (value is { Length: >= 2 } && value[0] == '"' && value[^1] == '"')
                value = value[1..^1].Trim();
            if (string.IsNullOrEmpty(value) || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
                return null;

            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                // Keep the link byte for byte where possible: Uri rewrites some
                // escapes, which can break signed links.
                return value.Any(c => c <= ' ' || c == '"' || c == '\\' || char.IsControl(c)) ? uri.AbsoluteUri : value;
            }

            if (uri.IsFile && !uri.IsUnc
                && Path.GetExtension(uri.LocalPath).ToLowerInvariant() is ".htm" or ".html"
                && File.Exists(uri.LocalPath))
            {
                return uri.AbsoluteUri;
            }

            return null;
        }
    }
}
