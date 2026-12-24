using System.Collections.Generic;
using System.Linq;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class ClaudeStreamTests
    {
        readonly List<AssistantTurn> _turns = new List<AssistantTurn>();
        readonly List<ToolResult> _results = new List<ToolResult>();
        readonly List<string> _warnings = new List<string>();
        readonly ClaudeStream _stream;

        public ClaudeStreamTests()
        {
            _stream = new ClaudeStream(_turns.Add, _results.AddRange, _ => { }, _warnings.Add);
        }

        void Feed(params string[] lines)
        {
            foreach (string line in lines) _stream.Feed(line.Replace('\'', '"'));
        }

        static string Assistant(string id, string block, int input, int output, string extra = "") =>
            "{'type':'assistant'," + extra + "'message':{'id':'" + id + "','content':[" + block + "],"
            + "'usage':{'input_tokens':" + input + ",'cache_read_input_tokens':1000,'cache_creation_input_tokens':50,'output_tokens':" + output + "}}}";

        const string Text = "{'type':'text','text':'Harrow wakes.'}";
        const string Call = "{'type':'tool_use','id':'t1','name':'Read','input':{'file_path':'clock.json'}}";

        static TokenUsage Sum(IEnumerable<AssistantTurn> turns) =>
            turns.Aggregate(default(TokenUsage), (sum, t) => sum + t.Usage);

        [Fact]
        public void a_message_split_over_several_events_is_counted_once()
        {
            Feed(
                Assistant("m1", Text, 3, 5),
                Assistant("m1", Call, 3, 5),
                Assistant("m1", Call, 3, 5),
                Assistant("m2", Text, 4, 6));

            _turns.Should().HaveCount(4);
            TokenUsage live = Sum(_turns);
            live.InputTokens.Should().Be(7);
            live.OutputTokens.Should().Be(11);
            live.CacheReadTokens.Should().Be(2000);
            live.CacheWriteTokens.Should().Be(100);
            _stream.Usage.Should().Be(live);
        }

        [Fact]
        public void the_result_event_has_the_final_figure()
        {
            Feed(
                Assistant("m1", Text, 3, 5),
                "{'type':'result','subtype':'success','usage':{'input_tokens':9,'cache_read_input_tokens':4000,'output_tokens':620}}");

            _stream.Usage.Should().Be(new TokenUsage { InputTokens = 9, CacheReadTokens = 4000, OutputTokens = 620 });
            _stream.ResultSubtype.Should().Be("success");
        }

        [Theory]
        [InlineData("{'type':'result','subtype':'success','is_error':true,'result':'Please run /login'}", "Please run /login")]
        [InlineData("{'type':'result','subtype':'error_during_execution','errors':['one','two'],'result':'x'}", "one; two")]
        [InlineData("{'type':'result','subtype':'success','result':''}", null)]
        public void the_failure_reason_comes_from_the_result_event(string line, string expected)
        {
            Feed(line);
            _stream.FailureReason.Should().Be(expected);
        }

        [Fact]
        public void several_results_add_up_because_each_covers_its_own_turn()
        {
            Feed(
                "{'type':'result','subtype':'success','usage':{'input_tokens':9,'output_tokens':600}}",
                "{'type':'result','subtype':'success','usage':{'input_tokens':1,'output_tokens':20}}");
            _stream.Usage.Should().Be(new TokenUsage { InputTokens = 10, OutputTokens = 620 });
        }

        [Fact]
        public void a_zeroed_result_falls_back_to_the_live_sum()
        {
            Feed(
                Assistant("m1", Text, 3, 5),
                "{'type':'result','subtype':'error_during_execution','errors':['one','two'],'usage':{'input_tokens':0,'output_tokens':0}}");
            _stream.Usage.InputTokens.Should().Be(3);
            _stream.ResultSubtype.Should().Be("error_during_execution");
            _stream.ResultErrors.Should().Be("one; two");
        }

        [Fact]
        public void subagent_messages_reach_the_chat_but_not_the_count()
        {
            Feed(Assistant("sub1", Call, 700, 9, extra: "'parent_tool_use_id':'t1',"));
            _turns.Should().ContainSingle();
            _stream.Usage.Should().Be(default(TokenUsage));
        }

        [Fact]
        public void turns_and_tool_results_carry_their_content()
        {
            Feed(
                Assistant("m1", Text + "," + Call, 1, 1),
                "{'type':'user','message':{'content':[{'type':'tool_result','tool_use_id':'t1','content':'plain'},"
                + "{'type':'tool_result','tool_use_id':'t2','is_error':true,'content':[{'type':'text','text':'a'},{'type':'text','text':'b'}]}]}}");

            AssistantTurn turn = _turns.Single();
            turn.TextContent.Should().Be("Harrow wakes.");
            turn.RequiresToolResponse.Should().BeTrue();
            turn.ToolCalls.Single().Name.Should().Be("Read");
            _results.Select(r => (r.ToolUseId, r.Content, r.IsError))
                .Should().Equal(("t1", "plain", false), ("t2", "ab", true));
        }

        [Fact]
        public void the_newest_session_id_wins_and_only_ids_are_taken()
        {
            _stream.SessionId.Should().BeNull();
            Feed("{'type':'system','subtype':'init','session_id':'0b5e6c1e-0000-4000-8000-000000000001'}");
            _stream.SessionId.Should().Be("0b5e6c1e-0000-4000-8000-000000000001");
            Feed("{'type':'result','subtype':'success','session_id':'0b5e6c1e-0000-4000-8000-000000000002'}");
            Feed("{'type':'system','session_id':'x & del'}", "{'type':'system','session_id':'--fork-session'}");
            _stream.SessionId.Should().Be("0b5e6c1e-0000-4000-8000-000000000002");
        }

        [Fact]
        public void tells_an_answered_run_from_one_that_never_got_going()
        {
            Feed("{'type':'system','subtype':'init'}", "{'type':'result','subtype':'error_during_execution'}");
            _stream.Answered.Should().BeFalse();
            Feed(Assistant("m1", Text, 0, 0, extra: "'error':'rate_limit',"));
            _stream.Answered.Should().BeTrue();
            _stream.ErrorKind.Should().Be("rate_limit");
        }

        [Fact]
        public void a_line_that_is_not_json_is_skipped_with_a_warning()
        {
            Feed("", "Waiting for background work", Assistant("m1", Text, 1, 1));
            _warnings.Should().ContainSingle();
            _turns.Should().ContainSingle();
        }
    }
}
