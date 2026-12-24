using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class SessionSlotTests
    {
        readonly SessionSlot<string> _slot = new SessionSlot<string>();

        [Fact]
        public void hands_back_what_was_stored_once_and_only_for_its_key()
        {
            _slot.Take("a", out int gen).Should().BeNull();
            _slot.Store("a", "s1", gen);
            _slot.Take("a", out gen).Should().Be("s1");
            _slot.Take("a", out gen).Should().BeNull();

            _slot.Store("a", "s1", gen);
            _slot.Take("b", out _).Should().BeNull();
            _slot.Take("a", out _).Should().BeNull();
        }

        [Fact]
        public void a_reset_during_the_run_beats_its_store()
        {
            _slot.Take("a", out int gen);
            _slot.Reset().Should().BeFalse();
            _slot.Store("a", "s1", gen);
            _slot.Take("a", out gen).Should().BeNull();

            _slot.Store("a", "s2", gen);
            _slot.Reset().Should().BeTrue();
            _slot.Take("a", out _).Should().BeNull();
        }
    }

    public class ClaudeChatTests
    {
        const string City = "C:/city";
        readonly SessionSlot<string> _chat = new SessionSlot<string>();
        readonly List<string> _resumed = new List<string>();

        // Runs one chat prompt; `script` gives the outcome of each process in turn.
        Task<RunResult> Prompt(params ClaudeAttempt[] script)
        {
            int n = 0;
            return ClaudeChat.RunAsync(_chat, City, id =>
            {
                _resumed.Add(id);
                return Task.FromResult(script[n++]);
            }, _ => { });
        }

        static ClaudeAttempt Ok(string session) =>
            new ClaudeAttempt { Result = RunResult.Ok(1), SessionId = session, Answered = true };

        static ClaudeAttempt Failed(bool answered, string kind = null) =>
            new ClaudeAttempt { Result = RunResult.Failed("no"), SessionId = "failed", Answered = answered, ErrorKind = kind };

        static readonly ClaudeAttempt Cancelled =
            new ClaudeAttempt { Result = RunResult.Cancelled(), Cancelled = true };

        [Fact]
        public async Task each_prompt_resumes_the_session_the_last_one_reported()
        {
            await Prompt(Ok("s1"));
            await Prompt(Ok("s2"));
            await Prompt(Ok("s2"));
            _resumed.Should().Equal(null, "s1", "s2");
        }

        [Fact]
        public async Task a_session_that_cannot_be_resumed_is_replaced_within_the_same_prompt()
        {
            await Prompt(Ok("s1"));
            RunResult result = await Prompt(Failed(answered: false), Ok("s2"));
            result.Success.Should().BeTrue();

            await Prompt(Ok("s2"));
            _resumed.Should().Equal(null, "s1", null, "s2");
        }

        [Fact]
        public async Task a_first_prompt_that_fails_is_not_repeated()
        {
            RunResult result = await Prompt(Failed(answered: false));
            result.Success.Should().BeFalse();
            await Prompt(Ok("s1"));
            _resumed.Should().Equal(null, null);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("invalid_request")]
        [InlineData("unknown")]
        public async Task a_failure_after_the_model_answered_is_not_repeated_but_ends_the_session(string kind)
        {
            await Prompt(Ok("s1"));
            (await Prompt(Failed(answered: true, kind))).Success.Should().BeFalse();
            await Prompt(Ok("s2"));
            _resumed.Should().Equal(null, "s1", null);
        }

        [Fact]
        public async Task a_cancel_or_a_used_up_plan_keeps_the_session()
        {
            await Prompt(Ok("s1"));
            await Prompt(Cancelled);
            await Prompt(Failed(answered: true, kind: "rate_limit"));
            await Prompt(Ok("s1"));
            _resumed.Should().Equal(null, "s1", "s1", "s1");
        }

        [Fact]
        public async Task a_reset_while_the_run_finishes_wins()
        {
            await ClaudeChat.RunAsync(_chat, City, id =>
            {
                _chat.Reset();
                return Task.FromResult(Ok("s1"));
            }, _ => { });
            await Prompt(Ok("s2"));
            _resumed.Should().Equal(new string[] { null });
        }

        [Fact]
        public async Task another_city_does_not_continue_this_ones_chat()
        {
            await Prompt(Ok("s1"));
            string resumed = "unset";
            await ClaudeChat.RunAsync(_chat, "C:/other", id =>
            {
                resumed = id;
                return Task.FromResult(Ok("s2"));
            }, _ => { });
            resumed.Should().BeNull();
        }
    }
}
