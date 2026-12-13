using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Orion
{
    /// <summary>One row of the command bar.</summary>
    public sealed partial class CommandPaletteItem(CommandPaletteCandidate candidate, string title, string subtitle, string glyph)
        : ObservableObject
    {
        public CommandPaletteCandidate Candidate { get; } = candidate;
        public CommandPaletteKind Kind => Candidate.Kind;
        public string Title { get; } = title;
        public string Subtitle { get; } = subtitle;
        public string Glyph { get; } = glyph;
        public string Detail => Candidate.Detail;

        /// <summary>Site rows (tabs, history, bookmarks) render a coloured rounded-square badge.</summary>
        public bool UsesSiteBadge => Kind is CommandPaletteKind.Tab or CommandPaletteKind.History or CommandPaletteKind.Bookmark;
        public bool HasDot => !UsesSiteBadge && Candidate.DotColor != null;
        public bool UsesGlyph => !UsesSiteBadge && Candidate.DotColor == null;

        private SolidColorBrush? _badgeBrush;
        private SolidColorBrush? _dotBrush;

        public SolidColorBrush BadgeBrush => _badgeBrush ??= SiteBadges.BrushFor(Candidate.Url, Title);
        public string BadgeText { get; } = SiteBadges.InitialFor(title, candidate.Url);
        public SolidColorBrush DotBrush => _dotBrush ??= new SolidColorBrush(Candidate.DotColor ?? Microsoft.UI.Colors.Transparent);

        /// <summary>Keyboard selection (the row Enter acts on), not ListView selection.</summary>
        [ObservableProperty]
        public partial bool IsSelected { get; set; }

        /// <summary>What Enter does, e.g. "Switch to tab"; shown on the selected row.</summary>
        [ObservableProperty]
        public partial string Hint { get; set; } = "";

        [ObservableProperty]
        public partial ImageSource? Favicon { get; set; }

        public string AutomationName => Subtitle.Length > 0 ? $"{Title}, {Subtitle}" : Title;

        public override string ToString() => AutomationName;
    }

    /// <summary>
    /// One titled group of rows. ItemsSource is the untyped view
    /// CollectionViewSource.ItemsPath reads (same shape as TabOverviewGroup.Tabs).
    /// </summary>
    public sealed record CommandPaletteGroup(string Name, CommandPaletteKind Kind, IReadOnlyList<CommandPaletteItem> Items)
    {
        public System.Collections.IEnumerable ItemsSource => Items;
    }

    /// <summary>
    /// State of the command bar (Ctrl+T / Ctrl+K): the candidate sources, the
    /// current query and filter, the ranked groups and the keyboard
    /// selection. Ranking lives in CommandPaletteSearch; the host fills the
    /// sources and acts on the chosen row.
    /// </summary>
    public sealed partial class CommandPaletteViewModel : ObservableObject
    {
        private IReadOnlyList<CommandPaletteCandidate> _tabs = [];
        private IReadOnlyList<CommandPaletteCandidate> _history = [];
        private IReadOnlyList<CommandPaletteCandidate> _bookmarks = [];
        private IReadOnlyList<CommandPaletteCandidate> _actions = [];
        private object? _activeTab;
        private bool _beginning;

        public string SearchUrlTemplate { get; set; } = SearchEngines.DefaultUrlTemplate;
        public string SearchEngineName { get; set; } = "";

        /// <summary>Ctrl+T mode: Enter opens in a new tab (Ctrl+Enter here). Ctrl+K mode is the reverse.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ModeText), nameof(EnterHintText), nameof(AlternateHintText))]
        public partial bool OpensInNewTab { get; set; }

        /// <summary>Tab-key filter: null shows every group.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ScopeText))]
        public partial CommandPaletteKind? Scope { get; set; }

        public string Query { get; private set; } = "";

        /// <summary>The ranked groups; replaced (never mutated) on every change.</summary>
        public IReadOnlyList<CommandPaletteGroup> Groups
        {
            get;
            private set => SetProperty(ref field, value);
        } = [];

        /// <summary>The row Enter acts on: the first row after every re-rank.</summary>
        public CommandPaletteItem? SelectedItem
        {
            get;
            private set => SetProperty(ref field, value);
        }

        public IReadOnlyList<CommandPaletteItem> Items { get; private set; } = [];

        public string ModeText => OpensInNewTab ? "New tab" : "This tab";
        public string EnterHintText => OpensInNewTab ? "open in new tab" : "open";
        public string AlternateHintText => OpensInNewTab ? "open here" : "open in new tab";
        public string ScopeText => Scope is { } scope ? GroupName(scope) : "";

        public static string GroupName(CommandPaletteKind kind) => kind switch
        {
            CommandPaletteKind.Tab => "Open tabs",
            CommandPaletteKind.History => "History",
            CommandPaletteKind.Bookmark => "Bookmarks",
            _ => "Actions",
        };

        /// <summary>
        /// Starts a session: tabs and actions are cheap and given up front;
        /// history and bookmarks are either given here (a recent cached copy)
        /// or follow through SetLibrary. Sets the mode, clears the filter and
        /// ranks once, so nothing is ranked against the previous session's
        /// sources (whose tabs may be closed by now).
        /// </summary>
        public void Begin(IReadOnlyList<CommandPaletteCandidate> tabs,
            IReadOnlyList<CommandPaletteCandidate> actions, object? activeTab, string query = "",
            bool opensInNewTab = true,
            IReadOnlyList<CommandPaletteCandidate>? history = null,
            IReadOnlyList<CommandPaletteCandidate>? bookmarks = null)
        {
            _tabs = tabs;
            _actions = actions;
            _activeTab = activeTab;
            _history = history ?? [];
            _bookmarks = bookmarks ?? [];
            Query = query;
            _beginning = true;
            try
            {
                Scope = null;
                OpensInNewTab = opensInNewTab;
            }
            finally
            {
                _beginning = false;
            }
            Rebuild(keepSelection: false);
        }

        /// <summary>Adds history and bookmarks, keeping the selected row if it is still shown.</summary>
        public void SetLibrary(IReadOnlyList<CommandPaletteCandidate> history, IReadOnlyList<CommandPaletteCandidate> bookmarks)
        {
            if (ReferenceEquals(history, _history) && ReferenceEquals(bookmarks, _bookmarks))
                return;
            _history = history;
            _bookmarks = bookmarks;
            Rebuild(keepSelection: true);
        }

        public void UpdateQuery(string query)
        {
            if (query == Query)
                return;
            Query = query;
            Rebuild(keepSelection: false);
        }

        /// <summary>
        /// Tab / Shift+Tab: steps the filter through the groups that have
        /// matches for the current query, then back to all of them.
        /// </summary>
        public void CycleScope(bool forward)
        {
            List<CommandPaletteKind?> stops = [null];
            IReadOnlyList<CommandPaletteGroupResult> all = Rank(scope: null);
            foreach (CommandPaletteKind kind in Enum.GetValues<CommandPaletteKind>())
            {
                if (all.Any(g => g.Kind == kind))
                    stops.Add(kind);
            }
            int index = stops.IndexOf(Scope);
            index = ((index < 0 ? 0 : index) + (forward ? 1 : -1) + stops.Count) % stops.Count;
            SetScope(stops[index]);
        }

        public void SetScope(CommandPaletteKind? scope)
        {
            if (Scope == scope)
                return;
            Scope = scope;
            Rebuild(keepSelection: false);
        }

        partial void OnOpensInNewTabChanged(bool value)
        {
            if (_beginning)
                return;
            // The empty-query layout depends on the mode, and so do the hints.
            if (Query.Trim().Length == 0)
                Rebuild(keepSelection: false);
            else
                UpdateHints();
        }

        /// <summary>Moves the keyboard selection, wrapping at both ends.</summary>
        public void MoveSelection(int delta)
        {
            if (Items.Count == 0)
                return;
            int index = SelectedItem == null ? -1 : IndexOf(SelectedItem);
            index = index < 0
                ? (delta > 0 ? 0 : Items.Count - 1)
                : (((index + delta) % Items.Count) + Items.Count) % Items.Count;
            Select(Items[index]);
        }

        /// <summary>Moves the selection without wrapping (Page Up/Down).</summary>
        public void MoveSelectionClamped(int delta)
        {
            if (Items.Count == 0)
                return;
            int index = SelectedItem == null ? 0 : IndexOf(SelectedItem);
            Select(Items[Math.Clamp(index + delta, 0, Items.Count - 1)]);
        }

        public void Select(CommandPaletteItem? item)
        {
            if (SelectedItem == item)
                return;
            SelectedItem?.IsSelected = false;
            SelectedItem = item;
            item?.IsSelected = true;
        }

        private int IndexOf(CommandPaletteItem item)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (ReferenceEquals(Items[i], item))
                    return i;
            }
            return -1;
        }

        private IReadOnlyList<CommandPaletteGroupResult> Rank(CommandPaletteKind? scope) =>
            CommandPaletteSearch.Rank(Query, _tabs, _history, _bookmarks, _actions, new CommandPaletteRankOptions
            {
                SearchUrlTemplate = SearchUrlTemplate,
                NewTabMode = OpensInNewTab,
                ActiveTab = _activeTab,
                Scope = scope,
            });

        private void Rebuild(bool keepSelection)
        {
            CommandPaletteCandidate? previous = keepSelection ? SelectedItem?.Candidate : null;

            var groups = new List<CommandPaletteGroup>();
            var items = new List<CommandPaletteItem>();
            foreach (CommandPaletteGroupResult result in Rank(Scope))
            {
                var rows = result.Matches.Select(m => CreateItem(m.Candidate)).ToList();
                groups.Add(new CommandPaletteGroup(GroupName(result.Kind), result.Kind, rows));
                items.AddRange(rows);
            }

            SelectedItem?.IsSelected = false;
            SelectedItem = null;
            Items = items;
            Groups = groups;
            UpdateHints();

            CommandPaletteItem? keep = previous == null ? null : items.FirstOrDefault(i => SameCandidate(i.Candidate, previous));
            Select(keep ?? items.FirstOrDefault());
        }

        private static bool SameCandidate(CommandPaletteCandidate a, CommandPaletteCandidate b) =>
            a.Kind == b.Kind && a.Action == b.Action && a.Url == b.Url && ReferenceEquals(a.Tag, b.Tag);

        private CommandPaletteItem CreateItem(CommandPaletteCandidate c)
        {
            string fallbackSub = c.Subtitle.Length > 0 ? c.Subtitle : CommandPaletteSearch.DisplayUrl(c.Url);
            (string title, string subtitle, string glyph) = c.Kind switch
            {
                CommandPaletteKind.Tab => (DisplayTitle(c), TabSubtitle(c), Glyph(c, PhosphorIcons.Browsers)),
                CommandPaletteKind.History => (DisplayTitle(c), fallbackSub, Glyph(c, PhosphorIcons.ClockCounterClockwise)),
                CommandPaletteKind.Bookmark => (DisplayTitle(c), fallbackSub, Glyph(c, PhosphorIcons.Star)),
                _ => c.Action switch
                {
                    CommandPaletteAction.SearchWeb => (c.Title, "", Glyph(c, PhosphorIcons.MagnifyingGlass)),
                    CommandPaletteAction.OpenAddress => (c.Title, "Open address", Glyph(c, PhosphorIcons.GlobeSimple)),
                    _ => (c.Title, c.Subtitle, Glyph(c, PhosphorIcons.Sparkle)),
                },
            };
            return new CommandPaletteItem(c, title, subtitle, glyph);
        }

        private static string TabSubtitle(CommandPaletteCandidate c)
        {
            if (c.Subtitle.Length > 0)
                return c.Subtitle;
            string host = SiteBadges.HostOf(c.Url);
            return host.Length > 0 ? host : CommandPaletteSearch.DisplayUrl(c.Url);
        }

        private static string DisplayTitle(CommandPaletteCandidate c) =>
            string.IsNullOrWhiteSpace(c.Title) ? CommandPaletteSearch.DisplayUrl(c.Url) : c.Title;

        private static string Glyph(CommandPaletteCandidate c, string fallback) => c.Glyph.Length > 0 ? c.Glyph : fallback;

        private void UpdateHints()
        {
            foreach (CommandPaletteItem item in Items)
                item.Hint = HintFor(item.Candidate);
        }

        private string HintFor(CommandPaletteCandidate c) => c.Kind switch
        {
            CommandPaletteKind.Tab => "Switch to tab",
            CommandPaletteKind.Action when c.Action == CommandPaletteAction.SearchWeb => OpensInNewTab ? "Search in new tab" : "Search",
            CommandPaletteKind.Action when c.Action != CommandPaletteAction.OpenAddress => "Run",
            _ => OpensInNewTab ? "Open in new tab" : "Open",
        };

        /// <summary>
        /// Whether the row's page should open in a new tab. Ctrl+Enter
        /// (alternate) flips the mode. Null for rows that do not open a URL.
        /// </summary>
        public bool? OpensInNewTabFor(CommandPaletteItem item, bool alternate)
        {
            bool opensUrl = item.Kind is CommandPaletteKind.History or CommandPaletteKind.Bookmark
                || item.Candidate.Action is CommandPaletteAction.OpenAddress or CommandPaletteAction.SearchWeb;
            return opensUrl ? OpensInNewTab != alternate : null;
        }
    }
}
