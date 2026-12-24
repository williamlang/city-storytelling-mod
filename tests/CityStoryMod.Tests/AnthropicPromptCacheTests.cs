using CityStoryMod.Storyteller;
using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    // The system block is the cache prefix every storyteller run shares, so
    // its exact JSON is the contract: the API matches the cache on rendered
    // bytes and takes the TTL from this one field.
    public class AnthropicPromptCacheTests
    {
        [Fact]
        public void system_block_carries_a_one_hour_breakpoint_by_default()
        {
            JArray system = AnthropicPromptCache.SystemBlocks("You are the ghostwriter.");

            system.ToString(Formatting.None).Should().Be(
                "[{\"type\":\"text\",\"text\":\"You are the ghostwriter.\","
                + "\"cache_control\":{\"type\":\"ephemeral\",\"ttl\":\"1h\"}}]");
        }

        [Fact]
        public void system_block_without_one_hour_uses_the_default_ttl()
        {
            JArray system = AnthropicPromptCache.SystemBlocks("prompt", oneHour: false);

            system.ToString(Formatting.None).Should().Be(
                "[{\"type\":\"text\",\"text\":\"prompt\",\"cache_control\":{\"type\":\"ephemeral\"}}]");
        }

        [Fact]
        public void same_prompt_serializes_to_the_same_bytes_every_time()
        {
            // A prefix that differs between two runs is a silent cache miss.
            string first = AnthropicPromptCache.SystemBlocks("prompt").ToString(Formatting.None);
            string second = AnthropicPromptCache.SystemBlocks("prompt").ToString(Formatting.None);

            second.Should().Be(first);
        }

        [Theory]
        [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"system.0.cache_control.ttl: Extra inputs are not permitted\"}}")]
        [InlineData("{\"error\":{\"message\":\"TTL of 1h is not supported for this model\"}}")]
        [InlineData("{\"error\":{\"message\":\"requires the extended-cache-ttl beta\"}}")]
        public void a_400_naming_ttl_is_a_ttl_rejection(string body)
        {
            AnthropicPromptCache.IsTtlRejection(400, body).Should().BeTrue();
        }

        [Theory]
        [InlineData(400, "{\"error\":{\"message\":\"messages.0.content: Field required\"}}")]
        [InlineData(400, "{\"error\":{\"message\":\"request was throttled\"}}")]
        [InlineData(400, "")]
        [InlineData(400, null)]
        [InlineData(429, "{\"error\":{\"message\":\"cache_control.ttl\"}}")]
        [InlineData(200, "{\"content\":[{\"type\":\"text\",\"text\":\"the ttl is one hour\"}]}")]
        public void other_responses_are_not_ttl_rejections(int status, string body)
        {
            AnthropicPromptCache.IsTtlRejection(status, body).Should().BeFalse();
        }

        [Fact]
        public void dropping_the_ttl_leaves_the_default_breakpoint_and_reports_it_once()
        {
            JArray system = AnthropicPromptCache.SystemBlocks("prompt");

            AnthropicPromptCache.DropTtl(system).Should().BeTrue();
            system.ToString(Formatting.None).Should().Be(
                AnthropicPromptCache.SystemBlocks("prompt", oneHour: false).ToString(Formatting.None));

            // Nothing left to strip, so a retry-on-rejection can't loop.
            AnthropicPromptCache.DropTtl(system).Should().BeFalse();
            AnthropicPromptCache.DropTtl(null).Should().BeFalse();
        }
    }
}
