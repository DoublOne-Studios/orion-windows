using System;
using System.Collections.Generic;

namespace Orion
{
    /// <summary>
    /// Works out how the tab lists show tabs that nest under the tab that
    /// opened them: which rows show, how far each is indented, and which rows a
    /// connecting line joins.
    /// </summary>
    public static class NestedTabRows
    {
        /// <summary>Indent per level, in pixels.</summary>
        public const int IndentStep = 20;

        /// <summary>Deeper tabs stop moving right here, so titles keep their room.</summary>
        public const int MaxIndentLevel = 3;

        /// <summary>A visible row: the tab, its indent, and how many tabs nest under it.</summary>
        public readonly record struct Row(BrowserTab Tab, int IndentLevel, int NestedCount);

        /// <summary>A line from one row down to the rows nested directly under it (row indexes).</summary>
        public sealed record Line(int ParentRow, int IndentLevel, IReadOnlyList<int> ChildRows);

        /// <summary>A top tab's piece of the line under its flow.</summary>
        public enum FlowSegment { None, Start, Middle, End }

        /// <summary>
        /// The visible rows, top to bottom. Tabs under a folded tab are left
        /// out unless <paramref name="showFolded"/>. A tab for which
        /// <paramref name="listedElsewhere"/> is true (pinned, favourite) gets
        /// no row, and its children move up to its level.
        /// </summary>
        public static List<Row> Build(IEnumerable<BrowserTab> roots, Func<BrowserTab, bool> listedElsewhere,
            bool showFolded = false)
        {
            var rows = new List<Row>();
            foreach (BrowserTab root in roots)
                _ = Add(root, 0, visible: true);
            return rows;

            // Returns how many tabs the subtree adds to its parent's count.
            int Add(BrowserTab tab, int depth, bool visible)
            {
                if (listedElsewhere(tab))
                {
                    int promoted = 0;
                    foreach (BrowserTab child in tab.Children)
                        promoted += Add(child, depth, visible);
                    return promoted;
                }

                int row = rows.Count;
                if (visible)
                    rows.Add(new Row(tab, Math.Min(depth, MaxIndentLevel), 0));
                int nested = 0;
                foreach (BrowserTab child in tab.Children)
                    nested += Add(child, depth + 1, visible && (showFolded || !tab.IsCollapsed));
                if (visible)
                    rows[row] = rows[row] with { NestedCount = nested };
                return nested + 1;
            }
        }

        /// <summary>
        /// The connecting lines for rows with these indents. Past the deepest
        /// indent a tab sits level with the one that opened it, and both hang
        /// off the same line.
        /// </summary>
        public static List<Line> Lines(IReadOnlyList<int> indentLevels)
        {
            var lines = new List<Line>();
            for (int i = 0; i < indentLevels.Count; i++)
            {
                int level = indentLevels[i];
                var children = new List<int>();
                for (int j = i + 1; j < indentLevels.Count && indentLevels[j] > level; j++)
                {
                    if (indentLevels[j] == level + 1)
                        children.Add(j);
                }
                if (children.Count > 0)
                    lines.Add(new Line(i, level, children));
            }
            return lines;
        }

        /// <summary>
        /// In a row of tabs side by side one line runs under a whole flow, from
        /// the top-level tab to the last tab nested anywhere under it.
        /// </summary>
        public static List<FlowSegment> FlowSegments(IReadOnlyList<int> indentLevels)
        {
            var segments = new List<FlowSegment>(indentLevels.Count);
            for (int i = 0; i < indentLevels.Count; i++)
            {
                bool nested = indentLevels[i] > 0;
                bool goesOn = i + 1 < indentLevels.Count && indentLevels[i + 1] > 0;
                segments.Add((nested, goesOn) switch
                {
                    (false, false) => FlowSegment.None,
                    (false, true) => FlowSegment.Start,
                    (true, true) => FlowSegment.Middle,
                    (true, false) => FlowSegment.End,
                });
            }
            return segments;
        }
    }
}
