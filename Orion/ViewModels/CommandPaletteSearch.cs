using System;
using System.Collections.Generic;
using System.Linq;

namespace Orion
{
    /// <summary>Which source a command bar row comes from; also its display group.</summary>
    public enum CommandPaletteKind
    {
        Tab,
        History,
        Bookmark,
        Action,
    }

    /// <summary>What an Action row does. OpenAddress and SearchWeb are built from the query.</summary>
    public enum CommandPaletteAction
    {
        None,
        OpenAddress,
        SearchWeb,
        NewTab,
        NewTabInSpace,
        NewWindow,
        NewPrivateWindow,
        ReopenClosedTab,
        MarkTabDone,
        Settings,
        Downloads,
        History,
        ToggleSidebar,
        FocusMode,
        TabOverview,
        AddBookmark,
        FindInPage,
        CheckForUpdates,
    }

    /// <summary>
    /// One searchable thing: an open tab, a history entry, a bookmark or an
    /// action. Plain data, so ranking is testable without any UI or core.
    /// </summary>
    public sealed record CommandPaletteCandidate(CommandPaletteKind Kind, string Title, string Url)
    {
        /// <summary>Host object behind the row (the BrowserTab for tabs).</summary>
        public object? Tag { get; init; }

        public CommandPaletteAction Action { get; init; }

        /// <summary>Extra words an action matches on ("preferences" for Settings).</summary>
        public string Keywords { get; init; } = "";

        /// <summary>Segoe Fluent Icons glyph shown when there is no favicon.</summary>
        public string Glyph { get; init; } = "";

        /// <summary>Dim right-aligned text: an action's shortcut, a tab's group name.</summary>
        public string Detail { get; init; } = "";

        /// <summary>Optional subtitle override (e.g. "host · yesterday" or "Bookmarks › Travel").</summary>
        public string Subtitle { get; init; } = "";

        /// <summary>Optional space dot colour for NewTabInSpace actions.</summary>
        public Windows.UI.Color? DotColor { get; init; }

        /// <summary>History visits folded into this entry by PrepareHistory.</summary>
        public int Visits { get; init; } = 1;
    }

    public sealed record CommandPaletteMatch(CommandPaletteCandidate Candidate, int Score);

    public sealed record CommandPaletteGroupResult(CommandPaletteKind Kind, IReadOnlyList<CommandPaletteMatch> Matches);

    public sealed record CommandPaletteRankOptions
    {
        public string SearchUrlTemplate { get; init; } = SearchEngines.DefaultUrlTemplate;

        /// <summary>Ctrl+T: Enter opens in a new tab, and an empty query offers "New tab" first.</summary>
        public bool NewTabMode { get; init; }

        /// <summary>The active tab's Tag; left out of the empty-query tab list.</summary>
        public object? ActiveTab { get; init; }

        /// <summary>Restricts results to one group (Tab key filter); that group may then fill MaxTotal.</summary>
        public CommandPaletteKind? Scope { get; init; }

        public int PerGroup { get; init; } = CommandPaletteSearch.DefaultPerGroup;
        public int MaxTotal { get; init; } = CommandPaletteSearch.DefaultMaxTotal;
    }

    /// <summary>
    /// Ranking for the command bar. Every query token must match the title
    /// (word prefix, or substring for 2+ chars) or the URL (host prefix,
    /// host label, host substring, or path substring for 3+ chars); the score
    /// is the per-token average plus whole-query bonuses and a small per-kind
    /// bias. Groups are ordered by their best row, so the row Enter picks is
    /// always the first one. "Search the web" is always offered for a
    /// non-empty query, with a baseline score that strong matches beat.
    /// </summary>
    public static class CommandPaletteSearch
    {
        public const int DefaultPerGroup = 3;
        public const int DefaultMaxTotal = 12;

        public const int OpenAddressScore = 100;
        public const int SearchWebScore = 8;
        public const int SearchWebScoreForAddress = 6;
        public const int SpaceFallbackActionScore = 5;

        private const int TabBonus = 10;
        private const int BookmarkBonus = 7;
        private const int MaxVisitBonus = 6;
        private const int TitleStartsWithQueryBonus = 25;
        private const int HostStartsWithQueryBonus = 30;

        private static readonly string[] Schemes = ["https://", "http://"];

        private static readonly CommandPaletteKind[] CanonicalOrder =
            [CommandPaletteKind.Tab, CommandPaletteKind.History, CommandPaletteKind.Bookmark, CommandPaletteKind.Action];

        /// <summary>Same rule as the address bar (MainWindowViewModel.TryResolveAddress).</summary>
        public static bool LooksLikeAddress(string input) => MainWindowViewModel.TryResolveAddress(input) != null;

        /// <summary>The search URL for a query, even when the query looks like an address.</summary>
        public static string SearchUrl(string query, string searchUrlTemplate) =>
            searchUrlTemplate.Replace("%s", Uri.EscapeDataString(query.Trim()));

        /// <summary>
        /// Comparison key for "same page": no scheme, no www., no fragment,
        /// no trailing slash, lower case.
        /// </summary>
        public static string UrlKey(string url)
        {
            string key = url.Trim().ToLowerInvariant();
            int hash = key.IndexOf('#');
            if (hash >= 0)
                key = key[..hash];
            key = StripScheme(key);
            if (key.StartsWith("www.", StringComparison.Ordinal))
                key = key[4..];
            return key.TrimEnd('/');
        }

        /// <summary>A URL as shown under a row's title: no scheme, no www., no trailing slash.</summary>
        public static string DisplayUrl(string url)
        {
            string text = StripScheme(url.Trim());
            if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                text = text[4..];
            return text.TrimEnd('/');
        }

        private static string StripScheme(string url)
        {
            foreach (string scheme in Schemes)
            {
                if (url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                    return url[scheme.Length..];
            }
            return url;
        }

        private static bool IsBlankPage(string url) =>
            url.Length == 0 || url == "about:blank" || BrowserTab.IsStartPageUrl(url);

        /// <summary>
        /// Folds raw visits (most recent first) into one candidate per page,
        /// keeping the most recent title and counting visits.
        /// </summary>
        public static List<CommandPaletteCandidate> PrepareHistory(
            IEnumerable<(string Title, string Url, string RelativeWhen)> visits)
        {
            var result = new List<CommandPaletteCandidate>();
            var indexByKey = new Dictionary<string, int>();
            foreach ((string title, string url, string when) in visits)
            {
                if (IsBlankPage(url))
                    continue;
                string key = UrlKey(url);
                if (indexByKey.TryGetValue(key, out int index))
                {
                    result[index] = result[index] with { Visits = result[index].Visits + 1 };
                    continue;
                }
                indexByKey[key] = result.Count;
                string host = SiteBadges.HostOf(url);
                string baseSub = host.Length > 0 ? host : DisplayUrl(url);
                string subtitle = when.Length > 0 ? $"{baseSub} · {when}" : baseSub;
                result.Add(new CommandPaletteCandidate(CommandPaletteKind.History,
                    string.IsNullOrWhiteSpace(title) ? DisplayUrl(url) : title, url)
                {
                    Subtitle = subtitle,
                });
            }
            return result;
        }

        public static List<CommandPaletteCandidate> PrepareHistory(IEnumerable<(string Title, string Url)> visits) =>
            PrepareHistory(visits.Select(v => (v.Title, v.Url, "")));

        public static IReadOnlyList<CommandPaletteGroupResult> Rank(
            string query,
            IReadOnlyList<CommandPaletteCandidate> tabs,
            IReadOnlyList<CommandPaletteCandidate> history,
            IReadOnlyList<CommandPaletteCandidate> bookmarks,
            IReadOnlyList<CommandPaletteCandidate> actions,
            CommandPaletteRankOptions options)
        {
            string trimmed = query.Trim();
            int perGroup = options.Scope != null ? options.MaxTotal : options.PerGroup;

            var groups = trimmed.Length == 0
                ? RankEmpty(tabs, history, actions, options, perGroup)
                : RankQuery(trimmed, tabs, history, bookmarks, actions, options, perGroup);

            if (options.Scope is { } scope)
                groups = [.. groups.Where(g => g.Kind == scope)];

            // Cap the total, trimming the lowest-ranked groups first.
            var capped = new List<CommandPaletteGroupResult>();
            int remaining = options.MaxTotal;
            foreach (CommandPaletteGroupResult group in groups)
            {
                if (remaining <= 0)
                    break;
                if (group.Matches.Count == 0)
                    continue;
                IReadOnlyList<CommandPaletteMatch> matches = group.Matches.Count > remaining
                    ? [.. group.Matches.Take(remaining)]
                    : group.Matches;
                capped.Add(group with { Matches = matches });
                remaining -= matches.Count;
            }
            return capped;
        }

        /// <summary>
        /// No query: other open tabs and recent history, plus the actions.
        /// Ctrl+T leads with the actions ("New tab" is the host's first
        /// action), so Ctrl+T, Enter still opens a plain new tab.
        /// </summary>
        private static List<CommandPaletteGroupResult> RankEmpty(
            IReadOnlyList<CommandPaletteCandidate> tabs,
            IReadOnlyList<CommandPaletteCandidate> history,
            IReadOnlyList<CommandPaletteCandidate> actions,
            CommandPaletteRankOptions options,
            int perGroup)
        {
            int tabCount = options.Scope != null ? perGroup : perGroup + 1;
            var openKeys = new HashSet<string>(tabs.Select(t => UrlKey(t.Url)));

            var tabGroup = new CommandPaletteGroupResult(CommandPaletteKind.Tab,
                [.. tabs.Where(t => options.ActiveTab == null || !ReferenceEquals(t.Tag, options.ActiveTab))
                    .Take(tabCount).Select(t => new CommandPaletteMatch(t, 0))]);
            var historyGroup = new CommandPaletteGroupResult(CommandPaletteKind.History,
                [.. history.Where(h => !openKeys.Contains(UrlKey(h.Url)))
                    .Take(perGroup).Select(h => new CommandPaletteMatch(h, 0))]);
            var actionGroup = new CommandPaletteGroupResult(CommandPaletteKind.Action,
                [.. actions.Take(options.Scope != null ? perGroup : perGroup + 1).Select(a => new CommandPaletteMatch(a, 0))]);

            return options.NewTabMode
                ? [actionGroup, tabGroup, historyGroup]
                : [tabGroup, historyGroup, actionGroup];
        }

        private static List<CommandPaletteGroupResult> RankQuery(
            string query,
            IReadOnlyList<CommandPaletteCandidate> tabs,
            IReadOnlyList<CommandPaletteCandidate> history,
            IReadOnlyList<CommandPaletteCandidate> bookmarks,
            IReadOnlyList<CommandPaletteCandidate> actions,
            CommandPaletteRankOptions options,
            int perGroup)
        {
            string[] tokens = query.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            List<CommandPaletteMatch> tabMatches = Top(tabs, query, tokens, perGroup, exclude: null);

            // A shown open tab beats a bookmark of the same page, and a shown
            // bookmark beats its history entry. Only rows actually shown hide
            // their duplicates: a tab that doesn't match the query (or a group
            // the scope filter hides) must not suppress a matching bookmark.
            var shownKeys = new HashSet<string>();
            if (options.Scope is null or CommandPaletteKind.Tab)
                shownKeys.UnionWith(tabMatches.Select(m => UrlKey(m.Candidate.Url)));
            List<CommandPaletteMatch> bookmarkMatches = Top(bookmarks, query, tokens, perGroup,
                exclude: options.Scope == null ? shownKeys : null);
            if (options.Scope is null or CommandPaletteKind.Bookmark)
                shownKeys.UnionWith(bookmarkMatches.Select(m => UrlKey(m.Candidate.Url)));
            List<CommandPaletteMatch> historyMatches = Top(history, query, tokens, perGroup,
                exclude: options.Scope == null ? shownKeys : null);

            var actionMatches = new List<CommandPaletteMatch>();
            string? address = MainWindowViewModel.TryResolveAddress(query);
            bool isAddress = address != null;
            if (address != null)
            {
                actionMatches.Add(new CommandPaletteMatch(
                    new CommandPaletteCandidate(CommandPaletteKind.Action, DisplayUrl(query), address)
                    {
                        Action = CommandPaletteAction.OpenAddress,
                        Glyph = PhosphorIcons.GlobeSimple,
                    },
                    OpenAddressScore));
            }
            actionMatches.AddRange(Top(actions, query, tokens, perGroup, exclude: null));
            actionMatches.Add(new CommandPaletteMatch(
                new CommandPaletteCandidate(CommandPaletteKind.Action, $"Search the web for \u201c{query}\u201d",
                    SearchUrl(query, options.SearchUrlTemplate))
                {
                    Action = CommandPaletteAction.SearchWeb,
                    Glyph = PhosphorIcons.MagnifyingGlass,
                },
                isAddress ? SearchWebScoreForAddress : SearchWebScore));

            // Keep an "Open a new tab in <space>" companion under Actions, like the prototype board.
            foreach (CommandPaletteCandidate spaceAction in actions.Where(a => a.Action == CommandPaletteAction.NewTabInSpace))
            {
                if (actionMatches.All(m => !ReferenceEquals(m.Candidate, spaceAction)))
                {
                    actionMatches.Add(new CommandPaletteMatch(spaceAction, SpaceFallbackActionScore));
                    break;
                }
            }
            actionMatches = [.. actionMatches.OrderByDescending(m => m.Score)];
            // "Search the web" is always offered for a typed query: when
            // stronger commands fill the group, it takes the last slot.
            if (actionMatches.Count > perGroup)
            {
                CommandPaletteMatch? searchWeb = actionMatches.FirstOrDefault(m => m.Candidate.Action == CommandPaletteAction.SearchWeb);
                List<CommandPaletteMatch> kept = [.. actionMatches.Take(perGroup)];
                if (searchWeb != null && !kept.Contains(searchWeb) && perGroup > 0)
                    kept[^1] = searchWeb;
                actionMatches = kept;
            }

            var groups = new List<CommandPaletteGroupResult>
            {
                new(CommandPaletteKind.Tab, tabMatches),
                new(CommandPaletteKind.History, historyMatches),
                new(CommandPaletteKind.Bookmark, bookmarkMatches),
                new(CommandPaletteKind.Action, actionMatches),
            };
            int BestNonFallbackScore() => Math.Max(
                tabMatches.Count > 0 ? tabMatches[0].Score : 0,
                Math.Max(
                    historyMatches.Count > 0 ? historyMatches[0].Score : 0,
                    bookmarkMatches.Count > 0 ? bookmarkMatches[0].Score : 0));

            bool actionsLead = actionMatches.Count > 0
                && actionMatches[0].Candidate.Action is not (CommandPaletteAction.SearchWeb or CommandPaletteAction.NewTabInSpace)
                && actionMatches[0].Score >= BestNonFallbackScore();

            return [.. groups
                .Where(g => g.Matches.Count > 0)
                .OrderBy(g => actionsLead && g.Kind == CommandPaletteKind.Action ? -1 : Array.IndexOf(CanonicalOrder, g.Kind))];
        }

        private static List<CommandPaletteMatch> Top(
            IReadOnlyList<CommandPaletteCandidate> candidates, string query, string[] tokens,
            int count, HashSet<string>? exclude)
        {
            var matches = new List<CommandPaletteMatch>();
            foreach (CommandPaletteCandidate candidate in candidates)
            {
                if (exclude != null && exclude.Contains(UrlKey(candidate.Url)))
                    continue;
                int score = Score(candidate, query, tokens);
                if (score > 0)
                    matches.Add(new CommandPaletteMatch(candidate, score));
            }
            // Stable sort: equal scores keep source order (recency for history).
            return [.. matches.OrderByDescending(m => m.Score).Take(count)];
        }

        /// <summary>Score of one candidate for a query; 0 means no match.</summary>
        public static int Score(CommandPaletteCandidate candidate, string query)
        {
            string trimmed = query.Trim();
            return trimmed.Length == 0
                ? 0
                : Score(candidate, trimmed, trimmed.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        private static int Score(CommandPaletteCandidate candidate, string query, string[] tokens)
        {
            bool isAction = candidate.Kind == CommandPaletteKind.Action;
            string title = isAction && candidate.Keywords.Length > 0
                ? candidate.Title + " " + candidate.Keywords
                : candidate.Title;
            (string host, string rest) = isAction ? ("", "") : SplitUrl(candidate.Url);

            int sum = 0;
            foreach (string token in tokens)
            {
                int tokenScore = ScoreToken(token, title, host, rest);
                if (tokenScore == 0)
                    return 0;
                sum += tokenScore;
            }

            int score = sum / tokens.Length;
            if (candidate.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                score += TitleStartsWithQueryBonus;
            if (host.Length > 0 && tokens.Length == 1 && host.StartsWith(tokens[0], StringComparison.Ordinal))
                score += HostStartsWithQueryBonus;

            score += candidate.Kind switch
            {
                CommandPaletteKind.Tab => TabBonus,
                CommandPaletteKind.Bookmark => BookmarkBonus,
                CommandPaletteKind.History => Math.Min(candidate.Visits - 1, MaxVisitBonus),
                _ => 0,
            };
            return Math.Max(score, 1);
        }

        private static int ScoreToken(string token, string title, string host, string rest)
        {
            int best = 0;
            int wordStart = WordPrefixIndex(title, token);
            if (wordStart == 0)
                best = 36;
            else if (wordStart > 0)
                best = 28;
            else if (token.Length >= 2 && title.Contains(token, StringComparison.OrdinalIgnoreCase))
                best = 16;

            if (host.Length > 0)
            {
                if (host.StartsWith(token, StringComparison.Ordinal))
                    best = Math.Max(best, 34);
                else if (host.Contains("." + token, StringComparison.Ordinal))
                    best = Math.Max(best, 24);
                else if (token.Length >= 2 && host.Contains(token, StringComparison.Ordinal))
                    best = Math.Max(best, 14);
                else if (token.Length >= 3 && rest.Contains(token, StringComparison.Ordinal))
                    best = Math.Max(best, 8);
            }
            return best;
        }

        /// <summary>Index of the first match of token that starts a word in text, else -1.</summary>
        private static int WordPrefixIndex(string text, string token)
        {
            int i = 0;
            while ((i = text.IndexOf(token, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                if (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                    return i;
                i++;
            }
            return -1;
        }

        /// <summary>Lower-case host without www., and the rest (path, query) without the fragment.</summary>
        private static (string Host, string PathAndQuery) SplitUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.Host))
                return ("", url.ToLowerInvariant());
            string host = uri.Host.ToLowerInvariant();
            if (host.StartsWith("www.", StringComparison.Ordinal))
                host = host[4..];
            return (host, uri.PathAndQuery.ToLowerInvariant());
        }
    }
}
