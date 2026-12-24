using System.Collections.Generic;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    // How a provider's response is read. The responses are invented.
    public class ResponseParsingTests
    {
        static JObject OpenAi(string finishReason, string message) => JObject.Parse(
            "{\"choices\":[{\"finish_reason\":\"" + finishReason + "\",\"message\":" + message + "}]}");

        const string OpenAiCall =
            "{\"content\":null,\"tool_calls\":[{\"id\":\"c1\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\\\"a.md\\\"}\"}}]}";

        static JObject Gemini(string candidate) => JObject.Parse("{\"candidates\":[" + candidate + "]}");

        [Fact]
        public void openai_refusal_field_is_a_refusal()
        {
            ParsedResponse p = OpenAiResponse.Parse(OpenAi("stop", "{\"content\":null,\"refusal\":\"I can't help with that.\"}"));

            p.Stop.Should().Be(TurnStop.Refusal);
            p.Text.Should().Be("I can't help with that.");
        }

        [Fact]
        public void openai_null_refusal_is_not_a_refusal()
        {
            ParsedResponse p = OpenAiResponse.Parse(OpenAi("stop", "{\"content\":\"Done.\",\"refusal\":null}"));

            p.Stop.Should().Be(TurnStop.Normal);
            p.Text.Should().Be("Done.");
            p.AwaitsTools.Should().BeFalse();
        }

        [Theory]
        [InlineData("tool_calls", TurnStop.Normal)]
        [InlineData("stop", TurnStop.Normal)]
        [InlineData("something_new", TurnStop.Normal)]
        [InlineData("length", TurnStop.MaxTokens)]
        public void openai_tool_calls_are_answered_whatever_the_finish_reason(string reason, TurnStop stop)
        {
            ParsedResponse p = OpenAiResponse.Parse(OpenAi(reason, OpenAiCall));

            p.AwaitsTools.Should().BeTrue();
            p.Stop.Should().Be(stop);
            p.Calls.Should().ContainSingle().Which.Input["path"].ToString().Should().Be("a.md");
        }

        [Fact]
        public void openai_unparseable_arguments_become_empty_and_warn()
        {
            var warnings = new List<string>();

            ParsedResponse p = OpenAiResponse.Parse(
                OpenAi("length", "{\"tool_calls\":[{\"id\":\"c1\",\"function\":{\"name\":\"write_file\",\"arguments\":\"{\\\"path\"}}]}"),
                warnings.Add);

            p.Calls[0].Input.Count.Should().Be(0);
            warnings.Should().ContainSingle();
        }

        [Theory]
        [InlineData("end_turn", TurnStop.Normal)]
        [InlineData("stop_sequence", TurnStop.Normal)]
        [InlineData("pause_turn", TurnStop.Normal)]
        [InlineData("tool_use", TurnStop.Normal)]
        [InlineData("max_tokens", TurnStop.MaxTokens)]
        [InlineData("model_context_window_exceeded", TurnStop.MaxTokens)]
        public void anthropic_tool_calls_are_answered_whatever_the_stop_reason(string reason, TurnStop stop)
        {
            ParsedResponse p = AnthropicResponse.Parse(JObject.Parse(
                "{\"stop_reason\":\"" + reason + "\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"read_file\",\"input\":{}}]}"));

            p.AwaitsTools.Should().BeTrue();
            p.Stop.Should().Be(stop);
        }

        [Theory]
        [InlineData("SAFETY")]
        [InlineData("RECITATION")]
        [InlineData("PROHIBITED_CONTENT")]
        public void gemini_safety_finish_is_a_refusal(string reason)
        {
            GeminiResponse.Parse(Gemini("{\"finishReason\":\"" + reason + "\"}")).Stop
                .Should().Be(TurnStop.Refusal);
        }

        [Fact]
        public void gemini_blocked_prompt_is_a_refusal()
        {
            GeminiResponse.Parse(JObject.Parse("{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}")).Stop
                .Should().Be(TurnStop.Refusal);
        }

        [Theory]
        [InlineData("MALFORMED_FUNCTION_CALL")]
        [InlineData("OTHER")]
        [InlineData("STOP")]
        public void gemini_empty_reply_without_a_block_is_a_failure_not_a_refusal(string reason)
        {
            ParsedResponse p = GeminiResponse.Parse(Gemini("{\"finishReason\":\"" + reason + "\"}"));

            p.Stop.Should().Be(TurnStop.Failed);
            p.StopDetail.Should().Be(reason);
        }

        [Fact]
        public void gemini_no_candidates_and_no_block_reason_is_a_failure()
        {
            GeminiResponse.Parse(new JObject()).Stop.Should().Be(TurnStop.Failed);
        }

        [Fact]
        public void gemini_cut_off_with_no_content_is_still_a_cut_off()
        {
            GeminiResponse.Parse(Gemini("{\"finishReason\":\"MAX_TOKENS\"}")).Stop.Should().Be(TurnStop.MaxTokens);
        }

        [Fact]
        public void gemini_reads_text_and_calls()
        {
            ParsedResponse p = GeminiResponse.Parse(Gemini(
                "{\"finishReason\":\"STOP\",\"content\":{\"parts\":[{\"text\":\"ok\"},{\"functionCall\":{\"name\":\"list_dir\"}}]}}"));

            p.Text.Should().Be("ok");
            p.AwaitsTools.Should().BeTrue();
            p.Calls[0].Id.Should().Be("gemini-call-0-list_dir");
        }

        [Fact]
        public void gemini_counts_thinking_tokens_as_output()
        {
            ParsedResponse p = GeminiResponse.Parse(JObject.Parse(
                "{\"usageMetadata\":{\"promptTokenCount\":100,\"cachedContentTokenCount\":30,\"candidatesTokenCount\":40,\"thoughtsTokenCount\":500}}"));

            p.Usage.InputTokens.Should().Be(70);
            p.Usage.OutputTokens.Should().Be(540);
        }
    }
}
