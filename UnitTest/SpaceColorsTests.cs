using Windows.UI;
using Xunit;

namespace Orion
{
    public class SpaceColorsTests
    {
        [Fact]
        public void TextHighlight_KeepsWhiteTextReadableOnEverySpaceColor()
        {
            foreach ((string name, Color color) in SpaceColors.NamedPalette)
            {
                Color highlight = SpaceColors.TextHighlight(color);
                Assert.True(SpaceColors.ContrastWithWhite(highlight) >= 4.5, name);
                Assert.Equal(255, highlight.A);
            }
        }

        [Fact]
        public void TextHighlight_LeavesDarkEnoughColorsAlone()
        {
            Color rose = Color.FromArgb(255, 0xB8, 0x4A, 0x62);
            Assert.Equal(rose, SpaceColors.TextHighlight(rose));
        }

        [Fact]
        public void ContrastWithWhite_MatchesTheKnownEnds()
        {
            Assert.Equal(1, SpaceColors.ContrastWithWhite(Color.FromArgb(255, 255, 255, 255)), 3);
            Assert.Equal(21, SpaceColors.ContrastWithWhite(Color.FromArgb(255, 0, 0, 0)), 3);
        }
    }
}
