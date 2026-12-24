using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class CommandPromptTests
    {
        [Fact]
        public void replaces_the_arguments_placeholder()
        {
            CommandPrompt.Compose("Focus: `$ARGUMENTS`", "transit", "hint")
                .Should().Be("Focus: `transit`\n\n---\n\nhint");
        }

        [Fact]
        public void leaves_no_placeholder_without_arguments()
        {
            CommandPrompt.Compose("Focus: `$ARGUMENTS`", null, "hint", "extra $ARGUMENTS")
                .Should().Be("Focus: ``\n\n---\n\nhint\n\n---\n\nextra $ARGUMENTS");
        }
    }
}
