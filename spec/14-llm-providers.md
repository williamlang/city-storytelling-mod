# 14 — LLM providers

The wire formats behind the four API providers, and the Claude Code CLI subprocess. The loop that drives the API providers, the base class, the tool list and the retry helper are in [13](13-agent-runtime.md).

**Files to create** (namespace `CityStoryMod.Storyteller`, under `Storyteller/`): `AnthropicConversation.cs`, `AnthropicPromptCache.cs`, `OpenAiConversation.cs`, `GeminiConversation.cs`, `OllamaConversation.cs`, `ResponseParsing.cs`, `ClaudeCliRunner.cs`, `ClaudeChat.cs`, `ClaudeStream.cs`, `ChildProcess.cs`.

`AnthropicPromptCache.cs`, `ResponseParsing.cs`, `ClaudeChat.cs`, `ClaudeStream.cs` and `ChildProcess.cs` are pure C# and unit-tested. The rest use `Colossal.Logging.ILog`.

**Depends on:** [13](13-agent-runtime.md), `Settings` ([03](03-lifecycle-settings-locale.md)), `PathUtils.FindExecutable` ([05](05-city-folder.md)).

API details are as of the baseline date in the [README](README.md). Check them against the provider's current documentation when rebuilding, but keep the described behaviour.

## Overview

| | Anthropic | OpenAI | Gemini | Ollama | Claude Code CLI |
|---|---|---|---|---|---|
| `LlmProvider` value | `AnthropicAPI` | `OpenAI` | `Gemini` | `Ollama` | `AnthropicCLI` |
| Endpoint | Messages | Chat Completions | `generateContent` | `/api/chat` | `claude -p` subprocess |
| Auth | `x-api-key` header | `Authorization: Bearer` | `key` in the query string | none | the CLI's own login |
| Output cap | 16000 | none sent | none sent | 8192 | the CLI's |
| `HttpClient.Timeout` | 10 min | 10 min | 10 min | 5 min | none |
| `HttpRetry` | yes | yes | yes | timeout only | n/a |
| Resumable chat | up to 120000 tokens | same | same | never (budget 0) | `--resume <id>` |
| Prompt caching | explicit | automatic | reported only | not reported | the CLI's |
| Uses `Settings.Model` | yes | yes | yes | yes | **no** |

`Settings.Model` defaults to `claude-opus-5-5`, passed as is. No code path validates or maps model ids.

Common to all four API classes:

- One `static readonly HttpClient` per class.
- Requests are `POST`, UTF-8, `application/json`, serialised without whitespace, and never streamed. No temperature, tool choice, thinking, effort or beta header is sent, so each model runs on its own defaults.
- The full history is re-sent on every request.
- `SendInitial` validates its settings first and throws these messages, which the player sees:
  - blank key (not Ollama): `API key is empty — paste a key into Options first.`
  - blank model: `Model id is empty — paste one into Options first.`
- A non-2xx response throws `<Name> API <status>: <body>`, where `<Name>` is `Anthropic`, `OpenAI`, `Gemini` or `Ollama`.
- The model's turn is deep-cloned into the history unchanged, so provider-specific blocks (thinking, signatures) survive the round trip.
- Token counts missing from a response count as 0. `InputTokens` always means fresh, uncached input, so providers that report a total have the cached part subtracted.
- Every response ends in one `BuildTurn` call.

### `ResponseParsing.cs`

What a hosted provider's response means is read by pure functions, so it can be tested with invented responses. The conversation classes keep the HTTP calls and the history.

```csharp
public class ParsedResponse
{ public string Text; public List<ToolCall> Calls; public bool AwaitsTools;
  public TurnStop Stop; public string StopDetail; public TokenUsage Usage; }

public static class AnthropicResponse { public static ParsedResponse Parse(JObject response); }
public static class OpenAiResponse    { public static ParsedResponse Parse(JObject response, Action<string> warn = null); }
public static class GeminiResponse    { public static ParsedResponse Parse(JObject response); }
```

`AwaitsTools` is true whenever there is at least one call, whatever the stop reason: a call left in the history without a result makes the provider reject the next request.

## Anthropic (`AnthropicConversation`)

```csharp
public class AnthropicConversation : Conversation
{ public AnthropicConversation(string apiKey, string model, ILog log); }
```

`POST https://api.anthropic.com/v1/messages` with headers `x-api-key: <key>` and `anthropic-version: 2023-06-01`.

```json
{
  "model": "claude-opus-5-5",
  "max_tokens": 16000,
  "system": [
    { "type": "text", "text": "<CLAUDE.md>", "cache_control": { "type": "ephemeral", "ttl": "1h" } }
  ],
  "messages": [
    { "role": "user", "content": "<prompt>" },
    { "role": "assistant", "content": [
      { "type": "text", "text": "Reading the snapshot." },
      { "type": "tool_use", "id": "toolu_01", "name": "read_file", "input": { "path": "clock.json" } }
    ] },
    { "role": "user", "content": [
      { "type": "tool_result", "tool_use_id": "toolu_01", "content": "{...}", "is_error": false,
        "cache_control": { "type": "ephemeral" } }
    ] }
  ],
  "tools": [ { "name": "read_file", "description": "...", "input_schema": { } } ]
}
```

Prompts are string content. All results of one turn go into a single user message.

Why 16000: thinking tokens count against the cap on models that think by default, so a low cap truncates long canon writes; and it is about the most a non-streaming request can generate inside the 10-minute timeout. Going higher needs streaming.

### Response

```json
{
  "content": [ { "type": "text", "text": "..." }, { "type": "tool_use", "id": "toolu_02", "name": "write_file", "input": { } } ],
  "stop_reason": "tool_use",
  "usage": { "input_tokens": 12, "cache_read_input_tokens": 23000, "cache_creation_input_tokens": 900, "output_tokens": 310 }
}
```

- Append the `content` array to the history as an assistant message unless it is empty; the API rejects empty content on replay. Send it back unaltered, thinking blocks included, because newer models reject a history whose earlier turns were changed.
- Text is the concatenation of `text` blocks. Tool calls come from `tool_use` blocks. Other block types are ignored.
- `stop_reason`: `max_tokens` and `model_context_window_exceeded` → `MaxTokens`, `refusal` → `Refusal`, anything else → `Normal`.
- The turn requires a tool response when there is at least one call. In the cut-off case `ToolTurn` answers the last call with an error.
- Usage maps directly: `input_tokens`, `cache_read_input_tokens`, `cache_creation_input_tokens`, `output_tokens`.

### Caching

Up to four `cache_control` breakpoints per request:

1. **System prompt**, always, with a one-hour TTL. Tools render before the system prompt, so this breakpoint covers the tool list too.
2. **Up to three on tool results**, with the default five-minute TTL. After adding a tool-result message, set `cache_control` on its last block and remember the message index. When more than three are remembered, remove `cache_control` from the oldest. Prompts are string content and are never marked.

The mix is allowed because the longer TTL comes first in the prompt. The API rejects the reverse.

Why one hour: every run sends `CLAUDE.md` (about 94 KB), but runs are rarely under five minutes apart. `/story-driven` fires every 10 minutes by default, `/events-resolve` after each export (default 5), and a player pauses for as long as they like. On the default TTL each run would rewrite the whole prompt at 1.25× the input price. A one-hour entry costs 2× once and is then read, and refreshed, by every run that starts within the hour, so the first later run that would have missed repays the extra 0.75×.

**Fallback.** When a request fails, `IsTtlRejection(status, body)` is true and `DropTtl(system)` returns true: set a static flag that makes later conversations in this game session start without the TTL, log a warning, and send the request again. The second `DropTtl` returns false, so this happens at most once per conversation.

### `AnthropicPromptCache.cs`

```csharp
public static class AnthropicPromptCache
{
    public static JArray SystemBlocks(string system, bool oneHour = true);
    public static bool IsTtlRejection(int statusCode, string body);
    public static bool DropTtl(JArray systemBlocks);
}
```

- `SystemBlocks` returns one block with keys in the order `type`, `text`, `cache_control`; `cache_control` is `{"type":"ephemeral","ttl":"1h"}`, or `{"type":"ephemeral"}` when `oneHour` is false. The cache matches on rendered bytes, so output for the same input must be identical every time.
- `IsTtlRejection` is true only for status 400 with a non-empty body matching `(?<![a-z])ttl(?![a-z])`, ignoring case, culture-invariant. Whole word, so `throttled` doesn't match.
- `DropTtl` removes `ttl` from every block's `cache_control` and returns whether it removed any. Null gives false.

## OpenAI (`OpenAiConversation`)

```csharp
public class OpenAiConversation : Conversation
{ public OpenAiConversation(string apiKey, string model, ILog log); }
```

`POST https://api.openai.com/v1/chat/completions` with `Authorization: Bearer <key>`.

```json
{
  "model": "gpt-5",
  "messages": [
    { "role": "system", "content": "<CLAUDE.md>" },
    { "role": "user", "content": "<prompt>" },
    { "role": "assistant", "content": null, "tool_calls": [
      { "id": "call_1", "type": "function", "function": { "name": "read_file", "arguments": "{\"path\":\"clock.json\"}" } }
    ] },
    { "role": "tool", "tool_call_id": "call_1", "content": "{...}" }
  ],
  "tools": [ { "type": "function", "function": { "name": "read_file", "description": "...", "parameters": { } } } ]
}
```

No `max_completion_tokens` is sent. Reasoning tokens count against it, and a value above a model's own maximum is rejected with a 400, so each model's limit applies. The 10-minute timeout leaves room for a long non-streaming reply.

One `tool` message per result. `IsError` isn't sent; the text already begins with `Error:`.

Response, read from `choices[0]`:

- `message` is appended to the history whole. Text is `message.content` when not null or empty.
- Each `message.tool_calls[]` gives id, `function.name` and `function.arguments`, which is a JSON **string**. Parse it; null or empty means `{}`, and a parse failure logs a warning and uses `{}`.
- A non-empty `message.refusal`, or `finish_reason` `content_filter`, → `Refusal`; `length` → `MaxTokens`; else `Normal`. When the content is empty the refusal text is used as the text.
- A tool response is required whenever there is at least one call.
- Usage: cached = `prompt_tokens_details.cached_tokens`; input = `max(0, prompt_tokens − cached)`; output = `completion_tokens`; cache writes 0. Caching is automatic on the server.

## Gemini (`GeminiConversation`)

```csharp
public class GeminiConversation : Conversation
{ public GeminiConversation(string apiKey, string model, ILog log); }
```

`POST https://generativelanguage.googleapis.com/v1beta/models/<model>:generateContent?key=<Uri.EscapeDataString(key)>`. This is the AI Studio API; Vertex AI is out of scope.

```json
{
  "contents": [
    { "role": "user", "parts": [ { "text": "<prompt>" } ] },
    { "role": "model", "parts": [ { "functionCall": { "name": "read_file", "args": { "path": "clock.json" } } } ] },
    { "role": "user", "parts": [ { "functionResponse": { "name": "read_file", "response": { "content": "{...}" } } } ] }
  ],
  "systemInstruction": { "parts": [ { "text": "<CLAUDE.md>" } ] },
  "tools": [ { "functionDeclarations": [ { "name": "read_file", "description": "...", "parameters": { } } ] } ]
}
```

- No `maxOutputTokens` is sent. Its default [varies by model](https://ai.google.dev/api/generate-content) with the model's `outputTokenLimit`, and thinking counts against it.
- `tools` is a one-element array holding every declaration. `parameters` is the shared JSON Schema unchanged.
- Results go into one `user` content, one `functionResponse` part each: `response` is `{"content": text}`, or `{"error": text}` when `IsError`.
- Gemini gives calls no ids. Make one per call, `gemini-call-<index in turn>-<name>`, and remember id → function name so the response part can carry the name. Forget them all once results are sent. An unknown id is sent as `unknown` with a warning.

Response, read from the first candidate:

- No candidate: `Refusal` when `promptFeedback.blockReason` is set (a prompt-level block), else `Failed` with detail `no candidates`.
- `finishReason`: missing or `STOP` → `Normal`; `MAX_TOKENS` → `MaxTokens`; `SAFETY`, `RECITATION`, `BLOCKLIST`, `PROHIBITED_CONTENT`, `SPII` → `Refusal`; anything else (`MALFORMED_FUNCTION_CALL`, `OTHER`, …) → `Failed`, with the finish reason as detail.
- No parts: a would-be `Normal` is `Failed` (detail `STOP`, or `no finish reason`). Log the finish reason and `promptFeedback`, and build an empty turn with no calls. Nothing is added to the history.
- Otherwise append `{role: "model", parts}`. For each part, a `text` field is appended to the text; else a `functionCall` becomes a call, with `args` defaulting to `{}`. Args arrive as an object, not a string.
- A tool response is required whenever there is at least one call. `finishReason` is `STOP` even when calls are present, so it can't decide this.
- Usage from `usageMetadata`: cached = `cachedContentTokenCount`; input = `max(0, promptTokenCount − cached)`; output = `candidatesTokenCount` + `thoughtsTokenCount` (thinking is billed as output but counted apart); cache writes 0, since explicit context caching is a separate API that isn't used.

## Ollama (`OllamaConversation`)

```csharp
public class OllamaConversation : Conversation
{ public OllamaConversation(string baseUrl, string model, int contextTokens, ILog log); }
```

`POST <baseUrl without trailing slashes>/api/chat`, no auth. `Settings.OllamaBaseUrl` defaults to `http://localhost:11434`.

```json
{
  "model": "llama3.3",
  "messages": [
    { "role": "system", "content": "<CLAUDE.md>" },
    { "role": "user", "content": "<prompt>" },
    { "role": "assistant", "content": "", "tool_calls": [ { "function": { "name": "read_file", "arguments": { "path": "clock.json" } } } ] },
    { "role": "tool", "content": "{...}" }
  ],
  "tools": [ { "type": "function", "function": { "name": "read_file", "description": "...", "parameters": { } } } ],
  "stream": false,
  "options": { "num_ctx": 65536, "num_predict": 8192 }
}
```

`num_ctx` is `Settings.OllamaContextTokens` ([03](03-lifecycle-settings-locale.md)). The system prompt alone is about 24k tokens, more than [Ollama's default context](https://docs.ollama.com/context-length) on most machines, and Ollama truncates without saying so.

Its own validation messages:

- blank URL: `Ollama base URL is empty — set Options → Ollama base URL.`
- blank model: `Model id is empty — paste one into Options first (e.g. llama3.3).`

Response:

- `message` at the top level. Missing → throw `Ollama response missing 'message' field. Raw: <first 500 characters>`, with `…` appended when cut. Otherwise append it to the history whole.
- `tool_calls[].function.arguments` is an object; default `{}`. A call without `function` is skipped with a warning. Use the call's `id` when present, else make `ollama-synth-<n>-<name>`, `n` counting only synthesised ids in this turn.
- On the way back, `tool_call_id` is included only for real ids; for synthesised ones Ollama matches by position.
- `done_reason` `length` → `MaxTokens`, else `Normal`. There is no refusal signal.
- A tool response is required whenever there is at least one call; some models don't set `done_reason` for tools.
- Usage from the top level: `prompt_eval_count`, `eval_count`. No cache figures.

Log a warning when output hit `num_predict`, when `prompt_eval_count + eval_count` reaches `num_ctx`, and when tools were sent but the response has no calls, no text and a `done_reason` other than `stop`. The second almost always means the model can't call functions; suggest `llama3.1`, `qwen2.5` or `mistral-nemo`. Without it the agent appears to just stop.

**Connection failure and timeout:** no retry. The request goes through `HttpRetry.SendAsync` with `maxRetries: 0`, which turns `HttpClient`'s own timeout into a `TimeoutException`, so only the player's cancel reads as "Cancelled". `HttpRequestException` becomes `Could not reach Ollama at <url>. Is the server running? (<message>)`. The first request after a model load can take 10–30 s; that isn't an error.

**Never resumed:** `MaxResumeContextTokens` is overridden to 0. Local context windows are small and Ollama silently drops the oldest tokens on overflow, so a growing transcript would eat the system prompt without any error.

## Claude Code CLI (`ClaudeCliRunner`)

```csharp
public static class ClaudeCliRunner
{
    public static Task<RunResult> RunAsync(string cityDir, string commandName, ILog log, CancellationToken ct);
    public static Task<RunResult> RunPromptAsync(string cityDir, string prompt, ILog log, CancellationToken ct);
}
```

`RunPromptAsync` runs a prompt of the player's as part of their chat (see [Chat session](#chat-session)). `RunAsync` runs `"/" + commandName` in a session of its own and leaves the chat alone. Claude Code reads the city's `CLAUDE.md`, expands slash commands and runs its own Read/Write/Edit/Glob/Grep loop in the city folder. `AgentLoop`, `ToolExecutor` and the tool list aren't involved, and no key passes through the mod.

```csharp
public static class ClaudeChat          // which session a chat prompt continues
{
    public static Task<RunResult> RunAsync(
        SessionSlot<string> chat, string key,
        Func<string, Task<ClaudeAttempt>> attempt, Action<string> log);
}
public struct ClaudeAttempt
{ public RunResult Result; public bool Cancelled; public string SessionId; public bool Answered; public string ErrorKind; }

public sealed class ClaudeStream        // the stdout parser
{
    public ClaudeStream(Action<AssistantTurn> onTurn, Action<IReadOnlyList<ToolResult>> onToolResults,
        Action<string> info, Action<string> warn);
    public void Feed(string line);
    public string SessionId { get; }  public bool Answered { get; }  public string ErrorKind { get; }
    public string ResultSubtype { get; }  public string ResultErrors { get; }  public TokenUsage Usage { get; }
}

public static class ChildProcess        // the process itself
{
    public static Task<int?> RunAsync(ProcessStartInfo psi, string input,
        Action<string> onOutput, Action<string> onError, Action<string> warn, CancellationToken ct);
}
```

### Launch

1. City dir missing → `Failed($"City dir does not exist: {cityDir}")`. Blank prompt → `Failed("Empty prompt.")`.
2. Find the executable: `PathUtils.FindExecutable` over the `PATH` variable with the names `claude.cmd`, `claude.exe`, `claude.bat`, `claude`, in that order within each directory. Not found:

   ```
   Could not find the `claude` executable on PATH. Install Claude Code (https://claude.ai/code) and confirm `claude --version` works from the same shell CS2 was launched from.
   ```

3. Arguments, the second form when there is a chat session to resume:

   ```
   -p --permission-mode acceptEdits --output-format stream-json --verbose
   -p --resume <session id> --permission-mode acceptEdits --output-format stream-json --verbose
   ```

4. Start with the city dir as working directory, `UseShellExecute = false`, no window, all three streams redirected, stdout decoded as UTF-8. The environment is inherited unchanged. Failure → `Failed($"Failed to start `claude`: {message}")`.
5. Begin reading stdout and stderr by line, then write the prompt to stdin and close it. Write UTF-8 bytes without a byte order mark to the base stream: `StandardInput` itself encodes with the console code page. A stdin failure is only logged.
6. Creating that `StandardInput` writer already emits its encoding's byte order mark, and a system set to UTF-8 has one; Claude Code would then no longer see the leading `/` of a command. .NET Framework 4.8 has no `ProcessStartInfo.StandardInputEncoding`, but the game's runtime does, so set it by reflection to UTF-8 without a mark before the start.

Why stdin: it avoids every Windows quoting problem with free-form text. Why `acceptEdits`: print mode has nobody to ask, so without it canon writes are silently refused. The city's scaffolded `.claude/settings.json` ([20](20-template-commands-and-files.md)) allows the narrower git commands. Why `--verbose`: `-p` requires it for `stream-json`. Why `--resume` and not `--continue`: the latter takes the newest session in the folder, which may be an autonomous run's or one the player had in a terminal.

### Threads

The write to stdin, the two readers, the wait for the exit and the cancel work each run on a thread of their own (`TaskCreationOptions.LongRunning`), never on a thread pool worker, and so do the continuations after them. The game and its mods share that pool. When its workers are busy and the CPU is above 80 %, Mono adds new ones only after many seconds, while Claude Code gives up on stdin after 3 s and exits with `Input must be provided either through stdin or as a prompt argument`. For the same reason the readers are plain `ReadLine` loops, not `BeginOutputReadLine`, which reads on pool workers under Mono. A reader carries on when a callback throws, because a full pipe would stop the child.

### Cancel

`ChildProcess.RunAsync` waits for the process to exit and its output pipes to close, or for the token, whichever comes first. npm installs `claude` as a `.cmd`, so the process started is `cmd.exe` and the one doing the work is its child; killing only the first would leave the second writing files. On cancel:

1. Stop passing on output.
2. Unless the process has exited, run `taskkill /PID <pid> /T /F` from the system directory, without a window, for at most 5 s. The process object still holds a handle, so Windows can't have given the pid to another process. If the process is alive 1 s later, fall back to `Process.Kill`.
3. Wait up to 3 s for the pipes to close. If something still holds them, log that and leave it; the process object is disposed once they close.
4. Return null, which the runner reports as cancelled.

`Cancel` is called on the main thread, so none of this may run inside the token's callback: it only starts a thread, which completes a `TaskCompletionSource` and carries on from there. The write to stdin isn't awaited either, because a child that never reads would block it.

### Output

Each stdout line is one JSON object. A line that doesn't parse is logged and skipped. Whatever its type, an event's `session_id` replaces the remembered one if it consists of letters, digits, `-` and `_` and doesn't start with a dash (it goes back onto a command line). By `type`:

| `type` | Handling |
|---|---|
| `assistant` | From `message.content`: concatenate `text` blocks, collect `tool_use` blocks. Build an `AssistantTurn` (`RequiresToolResponse` = has calls, usage as described below) and pass it to `EmitAssistantTurn`. Remember that the model answered, and the event's `error` if it has one |
| `user` | From `message.content`: each `tool_result` block becomes a `ToolResult` (`tool_use_id`, `is_error` default false). Its content is a string, or an array whose `text` parts are concatenated. If any, pass them to `EmitToolResults` |
| `result` | Remember `subtype`, and `errors[]` joined with `; `. Add its `usage` to the final figure |
| other | Ignored |

```json
{"type":"assistant","session_id":"0b5e…","parent_tool_use_id":null,"message":{"id":"msg_01","content":[{"type":"tool_use","id":"toolu_01","name":"Read","input":{"file_path":"clock.json"}}],"usage":{"input_tokens":3,"output_tokens":41}}}
{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_01","content":"{...}"}]}}
{"type":"result","session_id":"0b5e…","subtype":"success","is_error":false,"usage":{"input_tokens":9,"output_tokens":620}}
```

**Tokens** (Anthropic field names). Claude Code sends one `assistant` event per content block, each repeating the `usage` of the whole message. A turn's usage is therefore `message.usage` for the first event with a given `message.id` and zero for the rest, so the panel's live figure, which adds up the turns, counts each message once. Its output count stays low, because the events carry the usage known when the response began.

The final figure is the sum of the `result` events' `usage`. There is usually one; background work that ends late starts another turn with a result of its own, and each covers only its turn. If they are missing or all zero, the live sum stands in. `result.usage` leaves out subagents, so messages with a `parent_tool_use_id` aren't counted live either. `modelUsage` includes subagents, but in a resumed session it covers the earlier runs too.

### Finish

Wait for exit on a worker. Then, in order:

1. Cancelled → `RunResult.Cancelled()`.
2. Exit code not 0 → `Failed($"claude -p exited with code {exit}: {tail}")`, `tail` being the last 400 characters of trimmed stderr, prefixed `…` when cut. With stderr empty it is `stream.FailureReason` (the result event's `errors`, else its `result` text, else the assistant event's `error`), because Claude Code reports a missing sign-in or a used-up plan on stdout; failing that, `no reason given`.
3. A `result` subtype other than `success` → `Failed($"claude -p result: {subtype} — {errors}")` with errors cut to 400 characters, or without the dash part when there are none. The CLI can exit 0 after such an error, and the player would otherwise see a silent success with no files.
4. Otherwise `Ok(filesWritten)`.

Cases 2 to 4 carry the token total. `filesWritten` is the number of files under `canon`, `characters`, `companies`, `places`, `factions`, `events`, `sessions`, `stories` and `secrets` (recursive) whose last write time is at or after the start of the run. `snapshots/` is excluded because the mod writes it.

### Chat session

`ClaudeChat.RunAsync` wraps `RunPromptAsync`. It keeps the session id in the dispatcher's `CliSession` ([13](13-agent-runtime.md#session-continuity)), keyed by the full path of the city dir: Claude Code finds a session by id from any folder, so a stale id would drag one city's chat into another.

1. Take the stored id, if any, and run the prompt with it.
2. If that run was resumed, failed, wasn't cancelled, and no `assistant` event arrived, the session couldn't be resumed. Claude Code exits with code 1 and `No conversation found with session ID: …` when it has deleted the transcript. Nothing has been done yet, so forget the id and run the prompt once more in a new session.
3. Store for the next prompt:
   - after a success, the id the run reported;
   - after a cancel, or a failure with an `error` of `authentication_failed`, `oauth_org_not_allowed`, `account_on_hold`, `billing_error`, `cloud_credential_error`, `rate_limit`, `overloaded`, `server_error` or `model_not_found`, the id it resumed. These say nothing about the session, and a chat should survive a used-up plan;
   - after any other failure, nothing. If the transcript itself is what the provider rejects, every later prompt would fail too.

Prompts typed into the panel, slash commands among them, and the quickstart founding go through this. Autonomous runs don't: they fire every few minutes, would grow the transcript and would bring their own context into the player's chat.

## Acceptance

`AnthropicPromptCache`, comparing `ToString(Formatting.None)`:

| Call | Expect |
|---|---|
| `SystemBlocks("You are the ghostwriter.")` | `[{"type":"text","text":"You are the ghostwriter.","cache_control":{"type":"ephemeral","ttl":"1h"}}]` |
| `SystemBlocks("prompt", oneHour: false)` | `[{"type":"text","text":"prompt","cache_control":{"type":"ephemeral"}}]` |
| `IsTtlRejection(400, …)` with a message of `system.0.cache_control.ttl: Extra inputs are not permitted`, `TTL of 1h is not supported for this model` or `requires the extended-cache-ttl beta` | true |
| `IsTtlRejection(400, …)` with `messages.0.content: Field required`, `request was throttled`, `""` or null | false |
| `IsTtlRejection` with 429 or 200 and a body containing `ttl` | false |
| `DropTtl` on a one-hour block | true, and the JSON equals the `oneHour: false` form; a second call false; null false |

`ResponseParsing`, with invented responses:

| Response | Expect |
|---|---|
| OpenAI with `message.refusal` and null content | `Refusal`, text is the refusal; `refusal: null` is `Normal` |
| OpenAI or Anthropic with a tool call, any stop reason | `AwaitsTools`; `length`, `max_tokens`, `model_context_window_exceeded` are `MaxTokens` |
| OpenAI with arguments that don't parse | empty input, one warning |
| Gemini safety finish reason, or `blockReason` without candidates | `Refusal` |
| Gemini without parts and `MALFORMED_FUNCTION_CALL`, `OTHER` or `STOP` | `Failed`, detail is the reason |
| Gemini `{}` | `Failed` |
| Gemini `MAX_TOKENS` without parts | `MaxTokens` |
| Gemini usage 100 prompt, 30 cached, 40 candidates, 500 thoughts | input 70, output 540 |

`ClaudeStream`, fed made-up lines:

- Three events with message id `m1` and usage 3 in, 5 out, then one with `m2` and 4 in, 6 out: four turns whose usage adds up to 7 in, 11 out.
- A `result` with other numbers replaces that sum. Two results add up. A result of zeros leaves the live sum.
- An event with a `parent_tool_use_id` gives a turn and no usage.
- `FailureReason`: `errors` joined with `; `, else a non-blank `result` text, else null.
- The last valid `session_id` wins; `x & del` and `--fork-session` are ignored.
- A line that isn't JSON gives one warning, and the next line still works.

`ClaudeChat`, with scripted attempts, looking at the ids they are asked to resume:

| Prompts | Resumed ids |
|---|---|
| success `s1`, success `s2`, success | none, `s1`, `s2` |
| success `s1`; fails unanswered, then success `s2`; success | none, `s1`, none, `s2`; the second prompt reports success |
| first prompt fails unanswered, success | none, none (not repeated) |
| success `s1`; fails after an answer with no `error`, `unknown` or `invalid_request`; success | none, `s1`, none |
| success `s1`; cancelled; fails with `rate_limit`; success | none, `s1`, `s1`, `s1` |
| `Reset` during the run, success | none, none |
| success `s1` in one city, prompt in another | none, none |

`ChildProcess`, with a temporary `.cmd` as the stand-in for `claude.cmd`:

- Returns the exit code and passes on the output lines.
- A child that dumps its stdin as hex shows the UTF-8 bytes of a prompt with accents, CJK and an emoji, and no `EF-BB-BF` (outside the game, only in a console that isn't set to UTF-8).
- Cancel while the batch file's child sleeps: returns null and the child is gone, also when it never read a large input.
- Cancel when the child was detached (`cmd /c start /b …`) and still holds stdout: returns null within seconds, with a warning.
- With the thread pool capped at its minimum and every worker blocked: input, both outputs, exit code and cancel all still work. These tests may not run in parallel with others.

The conversation classes and `ClaudeCliRunner` have no automated tests. Check each in-game: a chat prompt that reads and writes a file, a follow-up that depends on it, a wrong key (visible error, no retries), and Cancel mid-run.

## Known issues

None known.
