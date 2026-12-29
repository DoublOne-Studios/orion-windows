using Xunit;

namespace Orion
{
    public class UpdateCheckTests
    {
        [Fact]
        public void Message_NamesTheVersionAndProgress()
        {
            Assert.Contains("0.9.0", new UpdateCheck(UpdateState.Ready, "0.9.0").Message);
            Assert.Contains("(0.8.0)", new UpdateCheck(UpdateState.UpToDate, "0.8.0").Message);
            Assert.Contains("(42%)", new UpdateCheck(UpdateState.Downloading, "0.9.0", 42).Message);
        }

        [Fact]
        public void Message_LeavesOutWhatIsNotKnownYet()
        {
            Assert.DoesNotContain("%", new UpdateCheck(UpdateState.Downloading, "0.9.0").Message);
            Assert.DoesNotContain("(", new UpdateCheck(UpdateState.UpToDate).Message);
        }
    }
}
