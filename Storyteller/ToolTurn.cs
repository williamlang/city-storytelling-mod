using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Turns one assistant turn's tool calls into the tool results to send
    // back. Split out of AgentLoop so the "what is safe to execute" rule is
    // unit-testable without the logging and provider plumbing around it.
    public static class ToolTurn
    {
        // Sent in place of running a tool call that was cut off by the output
        // cap. Names the recovery so the model changes approach rather than
        // re-emitting the same oversized call.
        public const string TruncatedCallMessage =
            "Error: your response hit the output-token limit, so this tool call was cut off and was NOT executed. "
            + "Retry with less output per call: for a long file, write the first part with write_file and add the rest "
            + "with append_file; to change part of an existing file, use edit_file instead of rewriting the whole file.";

        // Runs every call in the turn and returns one result per call, in
        // order — providers require a reply for each call even when it failed.
        //
        // When the turn stopped on the output cap, the last call is answered
        // with TruncatedCallMessage instead of being run: its arguments were
        // cut off mid-generation and can still parse as a valid, shorter
        // object, so executing it would (for example) save half a file as if
        // it were the whole thing. Calls before it were emitted in full and
        // run normally.
        //
        // A tool that throws becomes an is_error result so the model can
        // correct itself rather than the whole run failing.
        public static List<ToolResult> Execute(
            AssistantTurn turn,
            Func<string, JObject, string> execute,
            Action<string> warn = null)
        {
            IReadOnlyList<ToolCall> calls = turn.ToolCalls;
            List<ToolResult> results = new List<ToolResult>(calls.Count);
            int cutOffIndex = turn.Stop == TurnStop.MaxTokens ? calls.Count - 1 : -1;

            for (int i = 0; i < calls.Count; i++)
            {
                ToolCall call = calls[i];
                string content;
                bool isError = false;

                if (i == cutOffIndex)
                {
                    content = TruncatedCallMessage;
                    isError = true;
                    warn?.Invoke($"Tool '{call.Name}' not executed: the response was cut off at the output-token limit.");
                }
                else
                {
                    try
                    {
                        content = execute(call.Name, call.Input);
                    }
                    catch (Exception ex)
                    {
                        content = $"Error: {ex.Message}";
                        isError = true;
                        warn?.Invoke($"Tool '{call.Name}' failed: {ex.Message}");
                    }
                }

                results.Add(new ToolResult { ToolUseId = call.Id, Content = content, IsError = isError });
            }
            return results;
        }
    }
}
