using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Logging;

namespace CityStoryMod.Storyteller
{
    // Runs the storyteller by shelling out to the `claude` CLI (Claude Code) with
    // the city dir as the working directory. The CLI uses whatever auth it's been
    // logged into (Max subscription, Pro, or its own API key), so no key flows
    // through this mod. The CLI also runs its OWN tool loop with Read/Write/Edit/
    // Glob/Grep against the cwd — we don't use the AgentLoop / ToolExecutor in
    // this mod for this path.
    //
    // Output mode is `--output-format stream-json --verbose`, which makes Claude
    // Code emit a JSONL event stream on stdout. ClaudeStream parses each line as
    // it arrives into AssistantTurn / ToolResult events on Mod.Storyteller so the
    // PromptUISystem renders the chat the same way it does for API providers.
    // ChildProcess runs the process itself, ClaudeChat decides which session a
    // chat prompt continues.
    //
    // The prompt is piped on stdin rather than passed as a positional argument —
    // sidesteps any Windows command-line quoting hazards for free-form user text.
    public static class ClaudeCliRunner
    {
        // Subdirs under the city dir where storyteller writes land. Skips snapshots/
        // (mod-written) and .claude/ (template, never rewritten).
        static readonly string[] s_TrackedSubdirs =
        {
            "canon", "characters", "companies", "places", "factions",
            "events", "sessions", "stories", "secrets",
        };

        // A slash command nobody typed (e.g. an autonomous /story-driven). Runs in
        // a session of its own and leaves the player's chat alone.
        public static async Task<RunResult> RunAsync(
            string cityDir, string commandName, ILog log, CancellationToken ct) =>
            (await RunOnceAsync(cityDir, "/" + commandName, null, log, ct)).Result;

        // A prompt from the player: continues their chat session in this city.
        public static async Task<RunResult> RunPromptAsync(
            string cityDir, string prompt, ILog log, CancellationToken ct)
        {
            StorytellerDispatcher dispatcher = Mod.Storyteller;
            if (dispatcher == null)
                return (await RunOnceAsync(cityDir, prompt, null, log, ct)).Result;

            return await ClaudeChat.RunAsync(
                dispatcher.CliSession, Path.GetFullPath(cityDir),
                resumeId => RunOnceAsync(cityDir, prompt, resumeId, log, ct),
                msg => log.Info(msg));
        }

        static async Task<ClaudeAttempt> RunOnceAsync(
            string cityDir, string prompt, string resumeId, ILog log, CancellationToken ct)
        {
            if (!Directory.Exists(cityDir))
                return Unanswered(RunResult.Failed($"City dir does not exist: {cityDir}"));
            if (string.IsNullOrWhiteSpace(prompt))
                return Unanswered(RunResult.Failed("Empty prompt."));

            string exe = ResolveClaudeExe();
            if (exe == null)
                return Unanswered(RunResult.Failed(
                    "Could not find the `claude` executable on PATH. "
                    + "Install Claude Code (https://claude.ai/code) and confirm `claude --version` "
                    + "works from the same shell CS2 was launched from."));

            DateTime startedUtc = DateTime.UtcNow;
            StorytellerDispatcher dispatcher = Mod.Storyteller;

            // The Emit* methods are themselves event invocations and safe to call
            // from the output reader thread (PromptUISystem queues).
            var stream = new ClaudeStream(
                turn => dispatcher?.EmitAssistantTurn(turn),
                results => dispatcher?.EmitToolResults(results),
                msg => log.Info(msg),
                msg => log.Warn($"ClaudeCliRunner: {msg}"));
            var stderrTail = new StringBuilder();

            // `--resume <id>` rather than `--continue`: the latter picks the
            // newest session in the folder, which may be an autonomous run's or
            // one the player had in a terminal.
            //
            // `--permission-mode acceptEdits` auto-accepts Edit/Write/Create
            // tool calls. Print mode has no interactive TTY to prompt
            // against, so without this the agent silently fails to write
            // canon files during /new-city, /session-end, etc. Scoped
            // settings.json scaffolded into each city folder
            // (template/.claude/settings.json) handles Bash(git *) and
            // other narrower allows; this flag is the belt-and-suspenders
            // for the common write path.
            //
            // --verbose is required to use stream-json with -p.
            string args = "-p " + (resumeId == null ? "" : $"--resume {resumeId} ")
                + "--permission-mode acceptEdits --output-format stream-json --verbose";

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = cityDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            log.Info($"ClaudeCliRunner: spawning `{exe} {args}` (cwd={cityDir}) prompt='{prompt}'");

            int? exit;
            try
            {
                // The prompt goes over stdin so any quotes / newlines / shell
                // metacharacters in user-typed text don't need escaping.
                exit = await ChildProcess.RunAsync(
                    psi, prompt,
                    stream.Feed,
                    line => { lock (stderrTail) stderrTail.AppendLine(line); },
                    msg => log.Warn($"ClaudeCliRunner: {msg}"),
                    ct);
            }
            catch (Win32Exception ex)
            {
                return Unanswered(RunResult.Failed($"Failed to start `claude`: {ex.Message}"));
            }

            if (exit == null)
            {
                log.Info("ClaudeCliRunner: cancelled.");
                return new ClaudeAttempt { Result = RunResult.Cancelled(), Cancelled = true };
            }

            RunResult result = Outcome(exit.Value, stream, stderrTail, CountFilesTouchedSince(cityDir, startedUtc), log);
            return new ClaudeAttempt
            {
                Result = result.WithUsage(stream.Usage),
                SessionId = stream.SessionId,
                Answered = stream.Answered,
                ErrorKind = stream.ErrorKind,
            };
        }

        static ClaudeAttempt Unanswered(RunResult result) => new ClaudeAttempt { Result = result };

        static RunResult Outcome(int exit, ClaudeStream stream, StringBuilder stderrTail, int filesWritten, ILog log)
        {
            if (exit != 0)
            {
                string reason;
                lock (stderrTail) reason = TruncateTail(stderrTail.ToString(), 400);
                if (reason.Length == 0) reason = Truncate(stream.FailureReason, 400);
                if (reason.Length == 0) reason = "no reason given";
                log.Warn($"ClaudeCliRunner: exit={exit}: {reason}");
                return RunResult.Failed($"claude -p exited with code {exit}: {reason}");
            }

            // Exit code 0 but the CLI's own result event reported a
            // non-success subtype (e.g. error_during_execution from the
            // 2.0.76 effortLevel bug). Treat as failure so the UI shows
            // a visible error instead of a silent "success, 0 files".
            if (stream.ResultSubtype != null && stream.ResultSubtype != "success")
            {
                string msg = stream.ResultErrors != null
                    ? $"claude -p result: {stream.ResultSubtype} — {Truncate(stream.ResultErrors, 400)}"
                    : $"claude -p result: {stream.ResultSubtype}";
                log.Warn($"ClaudeCliRunner: {msg}");
                return RunResult.Failed(msg);
            }

            TokenUsage usage = stream.Usage;
            log.Info($"ClaudeCliRunner: exit=0, session={stream.SessionId}, files touched={filesWritten}, tokens in={usage.InputTokens} (cache read={usage.CacheReadTokens}, write={usage.CacheWriteTokens}) out={usage.OutputTokens}.");
            return RunResult.Ok(filesWritten);
        }

        // PATH lookup for `claude` / `claude.exe` / `claude.cmd` — Claude Code on
        // Windows ships as a .cmd wrapper around the Node binary. ProcessStartInfo
        // with UseShellExecute=false won't resolve PATH or extensions on its own.
        // Pure helper lives in PathUtils.FindExecutable so the test project can
        // exercise it without referencing Game.dll.
        static readonly string[] s_ClaudeExeNames = { "claude.cmd", "claude.exe", "claude.bat", "claude" };
        static string ResolveClaudeExe() =>
            PathUtils.FindExecutable(Environment.GetEnvironmentVariable("PATH") ?? "", s_ClaudeExeNames);

        static int CountFilesTouchedSince(string cityDir, DateTime sinceUtc)
        {
            int n = 0;
            foreach (string sub in s_TrackedSubdirs)
            {
                string dir = Path.Combine(cityDir, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { if (File.GetLastWriteTimeUtc(f) >= sinceUtc) n++; }
                    catch { }
                }
            }
            return n;
        }

        static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        static string TruncateTail(string s, int max)
        {
            s = s.Trim();
            if (s.Length <= max) return s;
            return "…" + s.Substring(s.Length - max);
        }
    }
}
