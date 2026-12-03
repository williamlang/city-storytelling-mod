using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    // ToolTurn decides which of a turn's tool calls are safe to run; the
    // Conversation tests below cover when a finished conversation may take a
    // follow-up prompt.
    public class ToolTurnTests
    {
        static ToolCall Call(string id, string name) =>
            new ToolCall { Id = id, Name = name, Input = new JObject { ["path"] = id + ".md" } };

        static AssistantTurn Turn(TurnStop stop, params ToolCall[] calls) =>
            new AssistantTurn { ToolCalls = calls, RequiresToolResponse = calls.Length > 0, Stop = stop };

        [Fact]
        public void runs_every_call_of_a_normal_turn_in_order()
        {
            var ran = new List<string>();

            List<ToolResult> results = ToolTurn.Execute(
                Turn(TurnStop.Normal, Call("a", "read_file"), Call("b", "write_file")),
                (name, input) => { ran.Add(name); return "ok:" + name; });

            ran.Should().Equal("read_file", "write_file");
            results.Should().HaveCount(2);
            results[0].ToolUseId.Should().Be("a");
            results[0].Content.Should().Be("ok:read_file");
            results[0].IsError.Should().BeFalse();
            results[1].ToolUseId.Should().Be("b");
        }

        [Fact]
        public void a_cut_off_turn_does_not_run_its_last_call()
        {
            var ran = new List<string>();
            var warnings = new List<string>();

            List<ToolResult> results = ToolTurn.Execute(
                Turn(TurnStop.MaxTokens, Call("a", "read_file"), Call("b", "write_file")),
                (name, input) => { ran.Add(name); return "ok"; },
                warnings.Add);

            // The first call was emitted in full; only the last was cut off.
            ran.Should().Equal("read_file");
            results.Should().HaveCount(2, "every call needs a reply even when it wasn't run");
            results[0].IsError.Should().BeFalse();
            results[1].ToolUseId.Should().Be("b");
            results[1].IsError.Should().BeTrue();
            results[1].Content.Should().Be(ToolTurn.TruncatedCallMessage);
            warnings.Should().ContainSingle().Which.Should().Contain("write_file");
        }

        [Fact]
        public void a_cut_off_turn_with_one_call_runs_nothing()
        {
            bool ran = false;

            List<ToolResult> results = ToolTurn.Execute(
                Turn(TurnStop.MaxTokens, Call("a", "write_file")),
                (name, input) => { ran = true; return "ok"; });

            ran.Should().BeFalse();
            results.Should().ContainSingle().Which.IsError.Should().BeTrue();
        }

        [Fact]
        public void the_cut_off_message_names_the_tools_to_recover_with()
        {
            ToolTurn.TruncatedCallMessage.Should().Contain("append_file").And.Contain("edit_file");
        }

        [Fact]
        public void a_throwing_tool_becomes_an_error_result_and_later_calls_still_run()
        {
            var ran = new List<string>();

            List<ToolResult> results = ToolTurn.Execute(
                Turn(TurnStop.Normal, Call("a", "edit_file"), Call("b", "read_file")),
                (name, input) =>
                {
                    ran.Add(name);
                    if (name == "edit_file") throw new Exception("old_string was not found");
                    return "ok";
                });

            ran.Should().Equal("edit_file", "read_file");
            results[0].IsError.Should().BeTrue();
            results[0].Content.Should().Be("Error: old_string was not found");
            results[1].IsError.Should().BeFalse();
        }
    }

    public class ConversationResumeTests
    {
        // Minimal provider: each Send* reports whatever turn the test queued.
        class FakeConversation : Conversation
        {
            public bool NextAwaitsTools;
            public TurnStop NextStop = TurnStop.Normal;
            public TokenUsage NextUsage = new TokenUsage { InputTokens = 1000, OutputTokens = 200 };
            public int Budget = 120000;

            public override int MaxResumeContextTokens => Budget;

            AssistantTurn Next() =>
                BuildTurn("text", new List<ToolCall>(), NextAwaitsTools, NextUsage, NextStop);

            public override Task<AssistantTurn> SendInitial(string system, string userPrompt, IReadOnlyList<ToolSchema> tools, CancellationToken ct)
                => Task.FromResult(Next());
            public override Task<AssistantTurn> SendToolResults(IReadOnlyList<ToolResult> results, CancellationToken ct)
                => Task.FromResult(Next());
            public override Task<AssistantTurn> SendUserMessage(string userPrompt, CancellationToken ct)
                => Task.FromResult(Next());
        }

        static Task<AssistantTurn> Start(FakeConversation conv) =>
            conv.SendInitial("system", "hello", new ToolSchema[0], CancellationToken.None);

        [Fact]
        public void a_conversation_that_has_not_run_cannot_be_resumed()
        {
            var conv = new FakeConversation();

            conv.Started.Should().BeFalse();
            conv.CanResume.Should().BeFalse();
        }

        [Fact]
        public async Task a_cleanly_finished_conversation_can_be_resumed()
        {
            var conv = new FakeConversation();

            await Start(conv);

            conv.Started.Should().BeTrue();
            conv.CanResume.Should().BeTrue();
        }

        [Fact]
        public async Task a_conversation_with_unanswered_tool_calls_cannot_be_resumed()
        {
            var conv = new FakeConversation { NextAwaitsTools = true };

            await Start(conv);

            conv.CanResume.Should().BeFalse();
        }

        [Theory]
        [InlineData(TurnStop.MaxTokens)]
        [InlineData(TurnStop.Refusal)]
        public async Task a_conversation_that_ended_abnormally_cannot_be_resumed(TurnStop stop)
        {
            var conv = new FakeConversation { NextStop = stop };

            await Start(conv);

            conv.CanResume.Should().BeFalse();
        }

        [Fact]
        public async Task resumability_follows_the_most_recent_turn()
        {
            var conv = new FakeConversation { NextAwaitsTools = true };
            await Start(conv);
            conv.CanResume.Should().BeFalse();

            conv.NextAwaitsTools = false;
            await conv.SendToolResults(new ToolResult[0], CancellationToken.None);

            conv.CanResume.Should().BeTrue();
        }

        [Fact]
        public async Task context_size_counts_cached_input_and_output()
        {
            var conv = new FakeConversation
            {
                NextUsage = new TokenUsage { InputTokens = 100, CacheReadTokens = 5000, CacheWriteTokens = 300, OutputTokens = 40 },
            };

            await Start(conv);

            conv.LastContextTokens.Should().Be(5440);
        }

        [Fact]
        public async Task a_conversation_over_its_context_budget_cannot_be_resumed()
        {
            var conv = new FakeConversation
            {
                Budget = 5000,
                NextUsage = new TokenUsage { InputTokens = 4000, CacheReadTokens = 2000, OutputTokens = 100 },
            };

            await Start(conv);

            conv.CanResume.Should().BeFalse();
        }

        [Fact]
        public async Task a_zero_budget_disables_resuming_entirely()
        {
            var conv = new FakeConversation { Budget = 0 };

            await Start(conv);

            conv.CanResume.Should().BeFalse();
        }
    }
}
