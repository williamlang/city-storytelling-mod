using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Provider-agnostic conversation state. Each LLM provider (Anthropic, OpenAI,
    // Gemini, Ollama) subclasses this and maintains its own native wire format
    // (Anthropic's JArray of {role, content}, OpenAI's tool_calls field, Gemini's
    // contents+parts, etc.). The shared AgentLoop talks to providers through this
    // abstraction without knowing the differences.
    //
    // Lifecycle: call SendInitial once with the system prompt and the first user
    // turn, then loop SendToolResults until AssistantTurn says the model is done
    // (no tool calls or stop reason indicates end_turn). A conversation that
    // finished cleanly (CanResume) can take a follow-up via SendUserMessage in a
    // later run, which is how the in-game chat keeps its memory between
    // submissions — StorytellerDispatcher holds the instance in between.
    //
    // Token accounting: each provider's response parser calls BuildTurn(...) which
    // accumulates into TotalUsage and fires TurnCompleted. Callers read TotalUsage
    // at the end of a run (AgentLoop surfaces it onto RunResult), or subscribe to
    // TurnCompleted for live per-hop updates.
    public abstract class Conversation
    {
        // Sum of every per-turn TokenUsage parsed during this conversation's
        // lifetime. Mutated only via BuildTurn so subclasses can't desync the
        // total from the per-turn values their parsers set on AssistantTurn.
        public TokenUsage TotalUsage { get; private set; }

        // Fires after every assistant turn the conversation parses, carrying
        // the full turn (text content, tool calls, per-turn usage). Lets a UI
        // panel display the streaming conversation without polling. Handlers
        // run on the thread that completed the HTTP request — marshal to the
        // main thread before touching ECS / Unity state.
        public event Action<AssistantTurn> AssistantTurnCompleted;

        // Fires when AgentLoop is about to send a batch of tool results back
        // to the model. The UI uses this to render "tool: read_file → returned
        // X bytes" entries between assistant bubbles. Invoked via the
        // NotifyToolResults helper (AgentLoop calls it; subclasses don't).
        public event Action<IReadOnlyList<ToolResult>> ToolResultsRecorded;

        public abstract Task<AssistantTurn> SendInitial(
            string system,
            string userPrompt,
            IReadOnlyList<ToolSchema> tools,
            CancellationToken ct);

        public abstract Task<AssistantTurn> SendToolResults(
            IReadOnlyList<ToolResult> results,
            CancellationToken ct);

        // Appends a new user turn to a conversation that already ran. Only
        // valid when CanResume is true — the system prompt and tool list from
        // SendInitial are reused as-is.
        public abstract Task<AssistantTurn> SendUserMessage(
            string userPrompt,
            CancellationToken ct);

        // True once the first response has been parsed.
        public bool Started { get; private set; }

        // Size of the context the model saw on its most recent turn, plus what
        // it wrote back — i.e. roughly what the next request will cost to
        // re-send. Used to decide when a resumed chat has grown too big.
        public int LastContextTokens { get; private set; }

        // Above this, a follow-up starts a fresh conversation instead of
        // resuming. History is re-sent on every hop, so an unbounded chat gets
        // steadily more expensive and eventually overflows the model's window;
        // canon files on disk are the storyteller's durable memory, so dropping
        // the transcript loses conversational thread, not world state.
        public virtual int MaxResumeContextTokens => 120000;

        bool _lastTurnAwaitsTools;
        TurnStop _lastStop;

        // A conversation can take another user turn only if the last response
        // closed its turn cleanly (no tool calls left unanswered — providers
        // reject a history with dangling tool calls — and not cut off,
        // refused or unusable, where the history may be missing its final assistant turn)
        // and the transcript is still within budget.
        public bool CanResume =>
            Started
            && !_lastTurnAwaitsTools
            && _lastStop == TurnStop.Normal
            && LastContextTokens <= MaxResumeContextTokens;

        // Provider parsers call this once per response in lieu of constructing
        // an AssistantTurn directly. Keeps TotalUsage in sync and ensures the
        // AssistantTurnCompleted event fires consistently across providers.
        protected AssistantTurn BuildTurn(
            string textContent,
            IReadOnlyList<ToolCall> toolCalls,
            bool requiresToolResponse,
            TokenUsage usage,
            TurnStop stop = TurnStop.Normal,
            string stopDetail = null)
        {
            TotalUsage += usage;
            Started = true;
            _lastTurnAwaitsTools = requiresToolResponse;
            _lastStop = stop;
            LastContextTokens = usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens + usage.OutputTokens;
            AssistantTurn turn = new AssistantTurn
            {
                TextContent = textContent,
                ToolCalls = toolCalls,
                RequiresToolResponse = requiresToolResponse,
                Usage = usage,
                Stop = stop,
                StopDetail = stopDetail,
            };
            AssistantTurnCompleted?.Invoke(turn);
            return turn;
        }

        // AgentLoop calls this before passing tool results back into the
        // conversation, so observers see tool outputs in their correct
        // chronological place between assistant turns.
        public void NotifyToolResults(IReadOnlyList<ToolResult> results)
        {
            ToolResultsRecorded?.Invoke(results);
        }
    }

    public class AssistantTurn
    {
        // Any free text the model emitted alongside (or instead of) tool calls.
        public string TextContent;

        // Tool calls the model wants executed. Empty when the model is done.
        public IReadOnlyList<ToolCall> ToolCalls;

        // True when the loop should execute ToolCalls and call SendToolResults.
        // False when the model is done (either text-only response or end_turn).
        public bool RequiresToolResponse;

        public TokenUsage Usage;

        // Why the model stopped, normalized across providers. Anything other
        // than Normal means the turn's content can't be taken at face value.
        public TurnStop Stop;

        // The provider's own reason, set when Stop is Failed.
        public string StopDetail;
    }

    public enum TurnStop
    {
        // Finished its turn or handed off to tools.
        Normal,

        // Hit the output-token cap mid-generation. Text is cut off, and the
        // last tool call (if any) may carry incomplete arguments that still
        // parse as valid JSON — it must not be executed.
        MaxTokens,

        // The provider's safety layer declined or blocked the response. None
        // of the turn's tool calls should run.
        Refusal,

        // The provider produced no usable reply (an empty response, a tool
        // call it couldn't form). None of the turn's tool calls should run.
        Failed,
    }

    public class ToolCall
    {
        public string Id;
        public string Name;
        public JObject Input;
    }

    public class ToolResult
    {
        public string ToolUseId;
        public string Content;
        public bool IsError;
    }

    public struct TokenUsage
    {
        public int InputTokens;
        public int CacheReadTokens;
        public int CacheWriteTokens;
        public int OutputTokens;

        public static TokenUsage operator +(TokenUsage a, TokenUsage b) => new TokenUsage
        {
            InputTokens = a.InputTokens + b.InputTokens,
            CacheReadTokens = a.CacheReadTokens + b.CacheReadTokens,
            CacheWriteTokens = a.CacheWriteTokens + b.CacheWriteTokens,
            OutputTokens = a.OutputTokens + b.OutputTokens,
        };
    }

    public class ToolSchema
    {
        public string Name;
        public string Description;
        public JObject InputSchema; // JSON Schema describing the tool's input
    }
}
