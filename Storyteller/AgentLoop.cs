using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Logging;

namespace CityStoryMod.Storyteller
{
    // Provider-agnostic hop loop. Given a Conversation (whichever provider it
    // wraps), this loads the city's CLAUDE.md as the system prompt and runs
    // the agent loop:
    //
    //   SendInitial → assistant turn → execute tools → SendToolResults → repeat
    //
    // until the assistant returns RequiresToolResponse=false or the hop cap is
    // hit. Token usage and files-written counters are aggregated and logged.
    // A conversation that already ran (see Conversation.CanResume) skips
    // SendInitial and continues with SendUserMessage instead.
    //
    // Abnormal stops are handled here rather than treated as "done": a refusal
    // or an unusable reply ends the run as a failure without running that
    // turn's tools, and an output-cap cutoff has its incomplete tool call
    // answered with an error (ToolTurn) so the model retries in smaller pieces.
    //
    // Two entry points: RunCommandAsync loads the user prompt from a slash
    // command file under .claude/commands/, while RunPromptAsync uses a raw
    // string (used by the in-game prompt panel for free-form input).
    public static class AgentLoop
    {
        const int MaxHops = 50;

        // A model that keeps running into the output cap isn't going to
        // recover by being asked again, and each attempt is a full-price
        // maximum-length response.
        const int MaxTruncatedInARow = 3;

        public static Task<RunResult> RunCommandAsync(
            Conversation conv,
            string cityDir,
            string commandName,
            ILog log,
            CancellationToken ct)
            => RunCommandAsync(conv, cityDir, commandName, null, log, ct);

        // Overload with an extra block appended after the command + snapshot
        // hint. Used by the quickstart wizard to deliver the
        // <<QUICKSTART_CONFIG>> block alongside /new-city on the API path —
        // where there's no native slash-command expansion, so the command file
        // has to be inlined rather than left for the model to read.
        public static Task<RunResult> RunCommandAsync(
            Conversation conv,
            string cityDir,
            string commandName,
            string promptSuffix,
            ILog log,
            CancellationToken ct)
        {
            string cityDirFull = Path.GetFullPath(cityDir ?? "");
            string commandPath = Path.Combine(cityDirFull, ".claude", "commands", commandName + ".md");
            if (!File.Exists(commandPath))
                return Task.FromResult(RunResult.Failed($"Missing command file: {commandPath}"));

            string command = File.ReadAllText(commandPath);
            string snapshotHint = DescribeLatestSnapshot(cityDirFull);
            // Commands run from here take no arguments.
            string userPrompt = CommandPrompt.Compose(command, "", snapshotHint, promptSuffix);
            return RunPromptAsync(conv, cityDir, userPrompt, log, ct);
        }

        public static async Task<RunResult> RunPromptAsync(
            Conversation conv,
            string cityDir,
            string userPrompt,
            ILog log,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(cityDir) || !Directory.Exists(cityDir))
                return RunResult.Failed($"City dir not found: {cityDir}");
            if (string.IsNullOrWhiteSpace(userPrompt))
                return RunResult.Failed("Empty prompt.");

            string cityDirFull = Path.GetFullPath(cityDir);
            string systemPath = Path.Combine(cityDirFull, "CLAUDE.md");
            if (!File.Exists(systemPath)) return RunResult.Failed($"Missing CLAUDE.md: {systemPath}");

            string system = File.ReadAllText(systemPath);
            ToolExecutor tools = new ToolExecutor(cityDirFull);

            // A conversation handed back from an earlier run already carries the
            // system prompt, tool list and transcript — just add the new turn.
            bool resumed = conv.Started;
            if (resumed) log.Info($"Resuming conversation (~{conv.LastContextTokens} tokens of context).");
            AssistantTurn turn = resumed
                ? await conv.SendUserMessage(userPrompt, ct)
                : await conv.SendInitial(system, userPrompt, ToolSchemas.Default, ct);
            LogHop(log, 0, turn.Usage);

            int hop = 0;
            int truncatedInARow = 0;
            for (; ; hop++)
            {
                ct.ThrowIfCancellationRequested();

                if (turn.Stop == TurnStop.Refusal)
                {
                    // Never run a refused turn's tools — a refusal can cut a
                    // tool call off mid-argument.
                    log.Warn($"Hop {hop}: the model declined the request; ending run.");
                    return RunResult.Failed("The model declined this request, so the run stopped. Files written before that point were kept.")
                        .WithFilesWritten(tools.FilesWritten)
                        .WithUsage(conv.TotalUsage);
                }

                if (turn.Stop == TurnStop.Failed)
                {
                    log.Warn($"Hop {hop}: no usable reply ({turn.StopDetail}); ending run.");
                    return RunResult.Failed($"The model didn't return a usable reply ({turn.StopDetail}), so the run stopped. Files written before that point were kept.")
                        .WithFilesWritten(tools.FilesWritten)
                        .WithUsage(conv.TotalUsage);
                }

                if (turn.Stop == TurnStop.MaxTokens)
                {
                    truncatedInARow++;
                    log.Warn($"Hop {hop}: response cut off at the output-token limit ({truncatedInARow} in a row).");
                    if (truncatedInARow >= MaxTruncatedInARow)
                    {
                        return RunResult.Failed($"The model's output was cut off at the output-token limit {truncatedInARow} times in a row, so the run stopped. Files written before that point were kept.")
                            .WithFilesWritten(tools.FilesWritten)
                            .WithUsage(conv.TotalUsage);
                    }
                }
                else
                {
                    truncatedInARow = 0;
                }

                // The reply to the last allowed round still gets the checks
                // above before the loop ends.
                if (!turn.RequiresToolResponse || hop >= MaxHops) break;

                List<ToolResult> results = ToolTurn.Execute(turn, tools.Execute, msg => log.Warn(msg));

                LogToolCalls(log, hop, turn.ToolCalls);
                conv.NotifyToolResults(results);
                turn = await conv.SendToolResults(results, ct);
                LogHop(log, hop + 1, turn.Usage);
            }
            // Log any final-turn tool calls too (rare — usually a final
            // turn is pure text, but the model can request tools then stop).
            if (turn.ToolCalls != null && turn.ToolCalls.Count > 0)
                LogToolCalls(log, hop, turn.ToolCalls);

            // Token totals come straight from the conversation — each provider's
            // BuildTurn() call accumulates into conv.TotalUsage, so we don't sum
            // here and risk drifting from the per-turn values.
            TokenUsage totalUsage = conv.TotalUsage;
            log.Info($"Token totals: input={totalUsage.InputTokens} (cache read={totalUsage.CacheReadTokens}, write={totalUsage.CacheWriteTokens}), output={totalUsage.OutputTokens}");
            // Only a reply still asking for tools was stopped by the cap.
            if (turn.RequiresToolResponse)
            {
                log.Warn($"Hop cap ({MaxHops}) reached; ending run.");
                return RunResult.Ok(tools.FilesWritten)
                    .WithMessage($"The run stopped after {MaxHops} rounds of file work, so it may be unfinished. Files written up to then were kept.")
                    .WithUsage(totalUsage);
            }
            log.Info($"Run complete: {tools.FilesWritten} file(s) written across {hop + 1} hop(s).");
            RunResult done = RunResult.Ok(tools.FilesWritten).WithUsage(totalUsage);
            return turn.Stop == TurnStop.MaxTokens
                ? done.WithMessage("The last reply was cut off because it reached the model's length limit.")
                : done;
        }

        static void LogHop(ILog log, int hop, TokenUsage u)
        {
            log.Info($"Hop {hop}: input={u.InputTokens} (cache read={u.CacheReadTokens}, write={u.CacheWriteTokens}), output={u.OutputTokens}");
        }

        // Summarizes each tool call in `name(input-preview)` form so the log
        // shows what the model is actually doing without dumping full tool
        // result payloads. Kept on a separate line per hop so it's easy to
        // grep for tool-call patterns across runs.
        static void LogToolCalls(ILog log, int hop, System.Collections.Generic.IReadOnlyList<ToolCall> calls)
        {
            if (calls == null || calls.Count == 0) return;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < calls.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(calls[i].Name);
                string preview = PreviewInput(calls[i].Input);
                if (preview != null) sb.Append('(').Append(preview).Append(')');
            }
            log.Info($"Hop {hop} tools: {sb}");
        }

        // First scalar field of the tool input, truncated. Keeps the log
        // single-line — most tools have a `path` or `query` first arg that's
        // the useful identifier.
        static string PreviewInput(Newtonsoft.Json.Linq.JObject input)
        {
            if (input == null) return null;
            foreach (var prop in input.Properties())
            {
                if (prop.Value.Type == Newtonsoft.Json.Linq.JTokenType.String
                    || prop.Value.Type == Newtonsoft.Json.Linq.JTokenType.Integer
                    || prop.Value.Type == Newtonsoft.Json.Linq.JTokenType.Float
                    || prop.Value.Type == Newtonsoft.Json.Linq.JTokenType.Boolean)
                {
                    string val = prop.Value.ToString();
                    if (val.Length > 60) val = val.Substring(0, 57) + "…";
                    return $"{prop.Name}={val}";
                }
            }
            return null;
        }

        static string DescribeLatestSnapshot(string cityDirFull)
        {
            string snapDir = Path.Combine(cityDirFull, "snapshots");
            if (!Directory.Exists(snapDir)) return "No snapshots have been exported yet for this city.";
            string[] files = Directory.GetFiles(snapDir, "snapshot-*.json");
            if (files.Length == 0) return "No snapshots have been exported yet for this city.";
            Array.Sort(files);
            string latest = files[files.Length - 1];
            string rel = latest.Substring(cityDirFull.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace(Path.DirectorySeparatorChar, '/');
            return $"Latest snapshot: {rel}\nUse the read_file tool to load it.";
        }
    }
}
