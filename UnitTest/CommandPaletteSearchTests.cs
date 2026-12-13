using System.Collections.Generic;
using Xunit;

namespace Orion
{
    public class CommandPaletteSearchTests
    {
        [Theory]
        [InlineData("Settings")]
        [InlineData("ettings")]
        [InlineData("pref")]
        public void ActionMatch_BeatsSearchWebFallback(string query)
        {
            var actions = new List<CommandPaletteCandidate>
            {
                new(CommandPaletteKind.Action, "Settings", "")
                {
                    Action = CommandPaletteAction.Settings,
                    Keywords = "preferences options",
                },
            };

            IReadOnlyList<CommandPaletteGroupResult> groups = CommandPaletteSearch.Rank(
                query, [], [], [], actions, new CommandPaletteRankOptions { NewTabMode = true });

            Assert.NotEmpty(groups);
            Assert.Equal(CommandPaletteAction.Settings, groups[0].Matches[0].Candidate.Action);
        }

        [Fact]
        public void MatchingTabsHistoryAndBookmarks_RankAboveActions()
        {
            var tabs = new List<CommandPaletteCandidate>
            {
                new(CommandPaletteKind.Tab, "Flights to Lisbon, 14-21 March", "https://travelplanner.example/flights"),
            };
            var history = new List<CommandPaletteCandidate>
            {
                new(CommandPaletteKind.History, "Where to eat in Alfama, Lisbon", "https://tablenotes.example/alfama"),
            };
            var bookmarks = new List<CommandPaletteCandidate>
            {
                new(CommandPaletteKind.Bookmark, "Lisbon trip plan", "https://docs.example/lisbon"),
            };

            IReadOnlyList<CommandPaletteGroupResult> groups = CommandPaletteSearch.Rank(
                "lisbon", tabs, history, bookmarks, [], new CommandPaletteRankOptions());

            Assert.Equal(4, groups.Count);
            Assert.Equal(CommandPaletteKind.Tab, groups[0].Kind);
            Assert.Equal(CommandPaletteKind.Action, groups[3].Kind);
            Assert.Equal(CommandPaletteAction.SearchWeb, groups[3].Matches[0].Candidate.Action);
        }

        [Fact]
        public void SplitAddressDisplay_SeparatesHostAndPath()
        {
            (string primary, string secondary) = SiteBadges.SplitAddressDisplay("https://www.fieldnotes.blog/the-quiet-web");
            Assert.Equal("fieldnotes.blog", primary);
            Assert.Equal("/the-quiet-web", secondary);
        }
    }
}
