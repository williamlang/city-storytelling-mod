using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Logging;

namespace CityStoryMod.Storyteller
{
    // Owns the in-flight storyteller run (if any) and exposes its status to the
    // main thread for UI consumption.
    //
    // Concurrency is gated by an in-process Task reference (RunSlot) rather than
    // a .lock file on disk: a single CS2 process owns the city dir, so there's no
    // inter-process contention to defend against, and if the game crashes the
    // Task dies with it (no stale lock to age out on next launch).
    //
    // HTTP and file I/O are safe to do on a background thread. The hard Unity
    // rule — never touch Unity APIs or ECS state off the main thread — does not
    // apply to the API client's work. Tick() drains run completion onto the
    // main thread; event handlers (AssistantTurn, ToolResults) fire on the
    // background thread — UISystems that subscribe must marshal as needed.
    public class StorytellerDispatcher
    {
        public delegate Task<RunResult> RunFunc(CancellationToken ct);

        static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(3);

        readonly ILog _log;
        readonly RunSlot _slot = new RunSlot();
        Conversation _activeConversation;

        // Chat continuity: what the player's next prompt picks up from their last
        // one. API providers park the Conversation itself, the CLI its session
        // id. Only runs the player starts use these; autonomous runs neither take
        // nor replace them. SessionSlot has the rules for resets and mismatches.
        public readonly SessionSlot<Conversation> ApiSession = new SessionSlot<Conversation>();
        public readonly SessionSlot<string> CliSession = new SessionSlot<string>();

        // Forget conversational context on both paths: the next run starts
        // fresh. Called on chat-clear, which also covers the save-load edge.
        public void ResetSession()
        {
            bool hadSession = ApiSession.Reset() | CliSession.Reset();
            if (hadSession) _log.Info("Storyteller session continuity reset.");
        }

        public StorytellerDispatcher(ILog log) { _log = log; }

        // True from Start until Tick has delivered the run's result.
        public bool IsRunning => _slot.IsBusy;
        public RunResult LastResult { get; private set; }
        public DateTime? LastResultAtUtc { get; private set; }

        // Wall-clock duration of the in-flight run, or null when idle. Useful
        // for the status line ("Running… 12s").
        public TimeSpan? RunDuration => _slot.Elapsed;

        // Per-run streaming events for the UI to subscribe to. Forwarded from
        // the active Conversation via AttachConversation; consumers don't need
        // to know about the conversation directly. Fired on the worker thread.
        public event Action<string> RunStarted;
        public event Action<AssistantTurn> AssistantTurn;
        public event Action<IReadOnlyList<ToolResult>> ToolResults;
        public event Action<RunResult> RunFinished;

        // Wires a Conversation's events through to this dispatcher's events.
        // RunFunc implementations call this with the Conversation they're
        // about to drive so UI subscribers see the streaming turns without
        // needing a direct reference. Returns the same instance for chaining.
        public Conversation AttachConversation(Conversation conv)
        {
            if (conv == null) return null;
            // A resumed conversation is attached once per run. If the previous
            // run's Tick hasn't detached it yet, subscribing again would fire
            // every event twice.
            if (_activeConversation != null)
            {
                _activeConversation.AssistantTurnCompleted -= ForwardAssistantTurn;
                _activeConversation.ToolResultsRecorded -= ForwardToolResults;
            }
            _activeConversation = conv;
            conv.AssistantTurnCompleted += ForwardAssistantTurn;
            conv.ToolResultsRecorded += ForwardToolResults;
            return conv;
        }

        void ForwardAssistantTurn(AssistantTurn turn) => AssistantTurn?.Invoke(turn);
        void ForwardToolResults(IReadOnlyList<ToolResult> results) => ToolResults?.Invoke(results);

        // Direct event-emission for run paths that don't drive a Conversation
        // (e.g. ClaudeCliRunner parsing the CLI's --output-format stream-json
        // output and synthesizing turns from the JSONL stream). Same wire as
        // ForwardAssistantTurn / ForwardToolResults but callable from outside.
        public void EmitAssistantTurn(AssistantTurn turn) => AssistantTurn?.Invoke(turn);
        public void EmitToolResults(IReadOnlyList<ToolResult> results) => ToolResults?.Invoke(results);

        public bool Start(string runName, RunFunc func)
        {
            if (IsRunning)
            {
                _log.Info($"Storyteller run '{runName}' rejected: another run is in flight.");
                return false;
            }
            RunStarted?.Invoke(runName);
            _slot.Start(ct => func(ct), ex => _log.Warn($"Storyteller run '{runName}' failed: {ex}"));
            _log.Info($"Storyteller run '{runName}' started.");
            return true;
        }

        public void Cancel()
        {
            if (!IsRunning) return;
            _slot.Cancel();
            _log.Info("Storyteller run cancellation requested.");
        }

        // Called once, when the mod is unloaded.
        public void Shutdown()
        {
            if (!_slot.CancelAndWait(ShutdownWait))
                _log.Warn("Storyteller run still going at shutdown; not waiting for it.");
        }

        // Called from the main thread (ExportSystem.OnUpdate). Drains a completed
        // run into LastResult/LastResultAtUtc and frees the slot so a new run can
        // start. Cheap when no run is in flight (one null check).
        public void Tick()
        {
            if (!_slot.TryFinish(out RunResult result)) return;
            LastResult = result;
            LastResultAtUtc = DateTime.UtcNow;

            // Detach from the conversation so its events don't keep firing into
            // our forwarders after the run ends.
            if (_activeConversation != null)
            {
                _activeConversation.AssistantTurnCompleted -= ForwardAssistantTurn;
                _activeConversation.ToolResultsRecorded -= ForwardToolResults;
                _activeConversation = null;
            }

            _log.Info($"Storyteller run finished: success={LastResult.Success}, files_written={LastResult.FilesWritten}, duration={LastResult.Duration.TotalSeconds:F1}s");
            RunFinished?.Invoke(LastResult);
        }
    }
}
