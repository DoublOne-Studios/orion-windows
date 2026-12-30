using System.Linq;
using Xunit;

namespace Orion
{
    public class NestedTabRowsTests
    {
        private static BrowserTab Tab(string title, params BrowserTab[] children)
        {
            var tab = new BrowserTab { Title = title };
            foreach (BrowserTab child in children)
                tab.Children.Add(child);
            return tab;
        }

        private static string[] Describe(params BrowserTab[] roots) =>
            [.. NestedTabRows.Build(roots, t => t.IsPinned)
                .Select(r => $"{r.Tab.Title}:{r.IndentLevel}:{r.NestedCount}")];

        [Fact]
        public void Build_IndentsNestedTabsUpToTheDeepestLevel()
        {
            BrowserTab tree = Tab("a", Tab("b", Tab("c", Tab("d", Tab("e")))));
            Assert.Equal(["a:0:4", "b:1:3", "c:2:2", "d:3:1", "e:3:0"], Describe(tree));
        }

        [Fact]
        public void Build_FoldedTab_HidesItsTabsButCountsThem()
        {
            BrowserTab folded = Tab("a", Tab("b", Tab("c")), Tab("d"));
            folded.IsCollapsed = true;
            Assert.Equal(["a:0:3", "e:0:0"], Describe(folded, Tab("e")));
        }

        [Fact]
        public void Build_ShowFolded_KeepsTheTabsUnderAFoldedTab()
        {
            BrowserTab folded = Tab("a", Tab("b"));
            folded.IsCollapsed = true;
            Assert.Equal([0, 1], NestedTabRows.Build([folded], _ => false, showFolded: true).Select(r => r.IndentLevel));
        }

        [Fact]
        public void Build_TabListedElsewhere_LeavesItsTabsBehind()
        {
            BrowserTab pinned = Tab("b", Tab("c"));
            pinned.IsPinned = true;
            Assert.Equal(["a:0:2", "c:1:0", "d:1:0"], Describe(Tab("a", pinned, Tab("d"))));
        }

        [Fact]
        public void Lines_JoinEachTabToTheTabsDirectlyUnderIt()
        {
            string[] lines = [.. NestedTabRows.Lines([0, 1, 2, 1, 0, 1])
                .Select(l => $"{l.ParentRow}@{l.IndentLevel}:{string.Join(",", l.ChildRows)}")];
            Assert.Equal(["0@0:1,3", "1@1:2", "4@0:5"], lines);
        }

        [Fact]
        public void Lines_NothingNested_DrawsNothing() => Assert.Empty(NestedTabRows.Lines([0, 0, 0]));

        [Theory]
        [InlineData(new[] { 0, 0 }, "None None")]
        [InlineData(new[] { 0, 1 }, "Start End")]
        [InlineData(new[] { 0, 1, 2, 1, 0, 0, 1 }, "Start Middle Middle End None Start End")]
        public void FlowSegments_RunFromTheTopLevelTabToItsLastNestedTab(int[] indentLevels, string expected) =>
            Assert.Equal(expected, string.Join(" ", NestedTabRows.FlowSegments(indentLevels)));
    }
}
