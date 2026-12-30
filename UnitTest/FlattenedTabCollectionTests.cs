using System.Collections.Specialized;
using Xunit;

namespace Orion
{
    public class FlattenedTabCollectionTests
    {
        // Flat group: root0, root1, root2
        private readonly TabGroup _flat;
        private readonly BrowserTab _root0, _root1, _root2;

        // Nested group: root0 → [child0, child1], root1
        // Depth-first order: root0, child0, child1, root1
        private readonly TabGroup _nested;
        private readonly BrowserTab _nroot0, _nchild0, _nchild1, _nroot1;

        public FlattenedTabCollectionTests()
        {
            _flat = new TabGroup();
            _root0 = new BrowserTab { Id = 1 };
            _root1 = new BrowserTab { Id = 2 };
            _root2 = new BrowserTab { Id = 3 };
            _flat.Tabs.Add(_root0);
            _flat.Tabs.Add(_root1);
            _flat.Tabs.Add(_root2);

            _nested = new TabGroup();
            _nroot0 = new BrowserTab { Id = 1 };
            _nchild0 = new BrowserTab { Id = 2 };
            _nchild1 = new BrowserTab { Id = 3 };
            _nroot1 = new BrowserTab { Id = 4 };
            _nroot0.Children.Add(_nchild0);
            _nroot0.Children.Add(_nchild1);
            _nested.Tabs.Add(_nroot0);
            _nested.Tabs.Add(_nroot1);
        }

        [Fact]
        public void Count_EmptyGroup_IsZero() => Assert.Empty(new TabGroup().FlattenedTabCollection);

        [Fact]
        public void Count_FlatGroup_MatchesTabCount() => Assert.Equal(3, _flat.FlattenedTabCollection.Count);

        [Fact]
        public void Count_WithChildren_IsDepthFirstTotal() => Assert.Equal(4, _nested.FlattenedTabCollection.Count);

        [Fact]
        public void Indexer_ReturnsDepthFirstOrder()
        {
            FlattenedTabCollection flat = _nested.FlattenedTabCollection;
            Assert.Equal(_nroot0, flat[0]);
            Assert.Equal(_nchild0, flat[1]);
            Assert.Equal(_nchild1, flat[2]);
            Assert.Equal(_nroot1, flat[3]);
        }

        [Fact]
        public void Contains_ReturnsTrueForTabInCollection()
        {
            Assert.Contains(_root0, _flat.FlattenedTabCollection);
            Assert.Contains(_root1, _flat.FlattenedTabCollection);
        }

        [Fact]
        public void Contains_ReturnsFalseForUnknownTab() => Assert.DoesNotContain(new BrowserTab { Id = 99 }, _flat.FlattenedTabCollection);

        [Fact]
        public void IndexOf_ReturnsCorrectFlatIndex()
        {
            Assert.Equal(0, _flat.FlattenedTabCollection.IndexOf(_root0));
            Assert.Equal(1, _flat.FlattenedTabCollection.IndexOf(_root1));
            Assert.Equal(2, _flat.FlattenedTabCollection.IndexOf(_root2));
        }

        [Fact]
        public void Refresh_FiresCollectionChangedReset()
        {
            bool resetFired = false;
            _flat.FlattenedTabCollection.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    resetFired = true;
                }
            };

            _flat.FlattenedTabCollection.Refresh();

            Assert.True(resetFired);
        }
    }
}
