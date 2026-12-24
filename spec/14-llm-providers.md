# 14 — LLM providers

The wire formats behind the four API providers, and the Claude Code CLI subprocess. The loop that drives the API providers, the base class, the tool list and the retry helper are in [13](13-agent-runtime.md).

**Files to create** (namespace `CityStoryMod.Storyteller`, under `Storyteller/`): `AnthropicConversation.cs`, `AnthropicPromptCache.cs`, `OpenAiConversation.cs`, `GeminiConversation.cs`, `OllamaConversation.cs`, `ResponseParsing.cs`, `ClaudeCliRunner.cs`.

`AnthropicPromptCache.cs` and `ResponseParsing.cs` are pure C# and unit-tested. The rest use `Colossal.Logging.ILog`.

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
| Resumable chat | up to 120000 tokens | same | same | never (budget 0) | `--continue` |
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

`RunAsync` calls `RunPromptAsync` with `"/" + commandName`. Claude Code reads the city's `CLAUDE.md`, expands slash commands and runs its own Read/Write/Edit/Glob/Grep loop in the city folder. `AgentLoop`, `ToolExecutor` and the tool list aren't involved, and no key passes through the mod.

### Launch

1. City dir missing → `Failed($"City dir does not exist: {cityDir}")`. Blank prompt → `Failed("Empty prompt.")`.
2. Find the executable: `PathUtils.FindExecutable` over the `PATH` variable with the names `claude.cmd`, `claude.exe`, `claude.bat`, `claude`, in that order within each directory. Not found:

   ```
   Could not find the `claude` executable on PATH. Install Claude Code (https://claude.ai/code) and confirm `claude --version` works from the same shell CS2 was launched from.
   ```

3. Arguments, with `--continue` only when `Mod.Storyteller.ShouldContinueCliSession`:

   ```
   -p --permission-mode acceptEdits --output-format stream-json --verbose
   -p --continue --permission-mode acceptEdits --output-format stream-json --verbose
   ```

4. Start with the city dir as working directory, `UseShellExecute = false`, no window, all three streams redirected, stdout decoded as UTF-8. The environment is inherited unchanged. Failure → `Failed($"Failed to start `claude`: {message}")`.
5. Begin reading stdout and stderr by line, then write the prompt to stdin and close it. A stdin failure is only logged.

Why stdin: it avoids every Windows quoting problem with free-form text. Why `acceptEdits`: print mode has nobody to ask, so without it canon writes are silently refused. The city's scaffolded `.claude/settings.json` ([20](20-template-commands-and-files.md)) allows the narrower git commands. Why `--verbose`: `-p` requires it for `stream-json`. Why `--continue` waits for a first success: Claude Code fails when there is no session to continue.

### Output

Each stdout line is one JSON object. A line that doesn't parse is logged and skipped. By `type`:

| `type` | Handling |
|---|---|
| `assistant` | From `message.content`: concatenate `text` blocks, collect `tool_use` blocks. Build an `AssistantTurn` (`RequiresToolResponse` = has calls, usage from `message.usage`, Anthropic field names) and pass it to `EmitAssistantTurn`. Add the usage to the run total |
| `user` | From `message.content`: each `tool_result` block becomes a `ToolResult` (`tool_use_id`, `is_error` default false). Its content is a string, or an array whose `text` parts are concatenated. If any, pass them to `EmitToolResults` |
| `result` | Remember `subtype`, and `errors[]` joined with `; `. Its usage is logged only, not added |
| other | Ignored |

```json
{"type":"assistant","message":{"content":[{"type":"tool_use","id":"toolu_01","name":"Read","input":{"file_path":"clock.json"}}],"usage":{"input_tokens":3,"output_tokens":41}}}
{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_01","content":"{...}"}]}}
{"type":"result","subtype":"success","is_error":false,"usage":{"input_tokens":9,"output_tokens":620}}
```

### Finish

Wait for exit on a worker. Then, in order:

1. Cancelled → `RunResult.Cancelled()`. Cancellation kills the process.
2. Exit code not 0 → `Failed($"claude -p exited with code {exit}: {tail}")`, `tail` being the last 400 characters of trimmed stderr, prefixed `…` when cut, or `(empty)`.
3. A `result` subtype other than `success` → `Failed($"claude -p result: {subtype} — {errors}")` with errors cut to 400 characters, or without the dash part when there are none. The CLI can exit 0 after such an error, and the player would otherwise see a silent success with no files.
4. Otherwise call `MarkCliSessionStarted()` and return `Ok(filesWritten)`.

Cases 2 to 4 carry the token total. `filesWritten` is the number of files under `canon`, `characters`, `companies`, `places`, `factions`, `events`, `sessions`, `stories` and `secrets` (recursive) whose last write time is at or after the start of the run. `snapshots/` is excluded because the mod writes it.

Because `--continue` depends only on that flag, every CLI run after the first success continues the latest session in the folder, autonomous runs included.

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

The conversation classes have no automated tests. Check each in-game: a chat prompt that reads and writes a file, a follow-up that depends on it, a wrong key (visible error, no retries), and Cancel mid-run.

## Known issues

- **CLI: cancelling may not stop the work.** npm installs `claude` as a `.cmd`, so the process killed is `cmd.exe`; the Node process under it can keep running and writing files. It also holds the output pipe, so the wait for exit, and with it the run slot, may last until it finishes.
- **CLI: non-ASCII prompts can be garbled.** Stdin uses the default console encoding. A comment says UTF-8 is set after start, but nothing does it.
- **CLI: token totals are probably too high.** Claude Code emits one `assistant` event per content block, each repeating the same message's usage, and all are summed. The `result` event's total is the accurate one and is only logged.
- **CLI: autonomous runs share the player's chat session** through `--continue`, unlike the API path. They grow that transcript and inherit its context.
- **CLI: no reset guard.** A `ResetSession` that lands as a run is finishing can be undone by its `MarkCliSessionStarted`. The API path has the generation counter for this.
