using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CityStoryMod.Storyteller
{
    // What one `claude -p` process came to.
    public struct ClaudeAttempt
    {
        public RunResult Result;
        public bool Cancelled;
        public string SessionId;   // as reported by the CLI, or null
        public bool Answered;      // at least one assistant event arrived
        public string ErrorKind;   // the CLI's category for a failed request, or null
    }

    // Keeps the player's chat on one Claude Code session across CLI runs. Only
    // chat prompts go through here: autonomous runs start sessions of their own,
    // and because the chat is resumed by id rather than with `--continue`, those
    // never get in its way. Pure .NET, unit-tested.
    public static class ClaudeChat
    {
        // Failures that say nothing about the session itself. The chat can go on
        // once the plan limit resets or the player has signed in again.
        static readonly HashSet<string> s_SessionIsFine = new HashSet<string>
        {
            "authentication_failed", "oauth_org_not_allowed", "account_on_hold",
            "billing_error", "cloud_credential_error", "rate_limit", "overloaded",
            "server_error", "model_not_found",
        };

        // `attempt` runs the prompt, resuming the given session id when it isn't
        // null. It is called a second time, without one, if the stored session
        // couldn't be resumed.
        public static async Task<RunResult> RunAsync(
            SessionSlot<string> chat, string key,
            Func<string, Task<ClaudeAttempt>> attempt, Action<string> log)
        {
            string resumeId = chat.Take(key, out int generation);
            ClaudeAttempt run = await attempt(resumeId);

            // Ended before the model said anything, so nothing was done yet and
            // running the prompt again can't repeat work. The usual cause is a
            // transcript that Claude Code has deleted or can't read.
            if (resumeId != null && !run.Result.Success && !run.Cancelled && !run.Answered)
            {
                log($"Claude CLI chat session {resumeId} could not be resumed ({run.Result.Message}). Starting a new one.");
                resumeId = null;
                run = await attempt(null);
            }

            // Any other failure forgets the session as well: if the transcript
            // is what the provider rejects, every later prompt would fail too.
            string next = null;
            if (run.Result.Success) next = run.SessionId;
            else if (run.Cancelled || (run.ErrorKind != null && s_SessionIsFine.Contains(run.ErrorKind))) next = resumeId;

            if (next != null) chat.Store(key, next, generation);
            else log("Claude CLI chat session not kept; the next chat prompt starts a new one.");
            return run.Result;
        }
    }
}
