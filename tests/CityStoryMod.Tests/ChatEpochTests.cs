using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class ChatEpochTests
    {
        [Fact]
        public void RunIsCurrentWhileTheChatIsNotCleared()
        {
            var epoch = new ChatEpoch();
            epoch.RunStarted();

            epoch.RunIsCurrent.Should().BeTrue();
            epoch.IsCurrent(epoch.RunStamp).Should().BeTrue();
        }

        [Fact]
        public void ClearingMakesTheRunAndItsOutputStale()
        {
            var epoch = new ChatEpoch();
            epoch.RunStarted();
            int stamp = epoch.RunStamp;

            epoch.Cleared();

            epoch.RunIsCurrent.Should().BeFalse();
            epoch.IsCurrent(stamp).Should().BeFalse();
            // Output produced after the clear still carries the old epoch.
            epoch.IsCurrent(epoch.RunStamp).Should().BeFalse();
        }

        [Fact]
        public void ARunStartedAfterAClearIsCurrentAndOldStampsStayStale()
        {
            var epoch = new ChatEpoch();
            epoch.RunStarted();
            int old = epoch.RunStamp;
            epoch.Cleared();

            epoch.RunStarted();

            epoch.RunIsCurrent.Should().BeTrue();
            epoch.IsCurrent(old).Should().BeFalse();
        }
    }
}
