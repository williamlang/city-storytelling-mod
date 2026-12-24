# 13 — Agent runtime

How a storyteller run is started, routed, looped, retried and reported. The per-provider wire formats and the Claude Code CLI subprocess are in [14](14-llm-providers.md); the autonomous triggers are in [15](15-active-events.md).

**Files to create** (all in namespace `CityStoryMod.Storyteller`, all under `Storyteller/`):

| File | Contents | Pure C#? |
|---|---|---|
| `StorytellerDispatcher.cs` | `StorytellerDispatcher` | no (`ILog`) |
| `RunSlot.cs` | The one running task and its result | yes |
| `RunResult.cs` | `RunResult` | yes |
| `RunError.cs` | Turns an exception into the panel's error line | yes |
| `SessionSlot.cs` | The parked chat session, one per kind of provider | yes |
| `StorytellerRun.cs` | Provider routing, chat resume | no |
| `AgentLoop.cs` | The hop loop for the API providers | no (`ILog`) |
| `Conversation.cs` | `Conversation` base, `AssistantTurn`, `TurnStop`, `ToolCall`, `ToolResult`, `TokenUsage`, `ToolSchema` | yes |
| `ToolSchemas.cs` | The tool list sent to the model | yes |
| `ToolExecutor.cs` | Runs the tools against the city folder | yes |
| `ToolTurn.cs` | Decides which calls of a turn are safe to run | yes |
| `CommandPrompt.cs` | Builds the user prompt for an inlined slash command | yes |
| `HttpRetry.cs` | `HttpRetry`, `HttpResult` | yes |

"Pure" files are compiled straight into the test project ([02](02-build-and-packaging.md)). They must not reference `Colossal.*`, `Game.*`, `Unity.*` or `UnityEngine.*`; that is why they take logging callbacks instead of an `ILog`. JSON is `Newtonsoft.Json.Linq` throughout.

**Depends on:** `Settings` and `Mod` statics ([03](03-lifecycle-settings-locale.md)), `QuickstartConfig.NormalizeWizardDone` ([16](16-panel-bridge.md)). **Used by:** `PromptUISystem` ([16](16-panel-bridge.md)), `ActiveEventsSystem` ([15](15-active-events.md)), `ExportSystem` ([04](04-export-system.md)), which calls `Tick()`.

## Run paths at a glance

```
panel prompt ─────► StorytellerRun.BuildFreeForm ──────────┐
quickstart form ──► StorytellerRun.BuildCommandWithSuffix ─┤ RunFunc
active events ────► StorytellerRun.Build ──────────────────┘
                                   │
              StorytellerDispatcher.Start (one run at a time, Task.Run)
                                   │
                 Settings.Provider │
          ┌────────────────────────┴───────────────┐
     AnthropicCLI                      AnthropicAPI / OpenAI / Gemini / Ollama
   ClaudeCliRunner                     AgentLoop + Conversation subclass
   (own tool loop)                     + ToolExecutor
          └───── AssistantTurn / ToolResults events ──► panel (worker thread)
                                   │
              StorytellerDispatcher.Tick (main thread) ─► RunFinished
```

## Threading

- `Start`, `Cancel`, `Tick` and `ResetSession` are called on the main thread. The run itself executes in `Task.Run`.
- `RunStarted` fires synchronously inside `Start` (main thread). `RunFinished` fires inside `Tick` (main thread).
- `AssistantTurn` and `ToolResults` fire on the worker thread, or on the process-output reader thread for the CLI. Subscribers queue and marshal.
- A run never touches Unity or ECS state. It reads `Mod.Settings`, `Mod.LastExportedCityDir` and `Mod.Storyteller` from the worker thread, once the task has begun.

## `Conversation.cs`

### Public API

```csharp
public abstract class Conversation
{
    public TokenUsage TotalUsage { get; private set; }
    public event Action<AssistantTurn> AssistantTurnCompleted;
    public event Action<IReadOnlyList<ToolResult>> ToolResultsRecorded;

    public abstract Task<AssistantTurn> SendInitial(
        string system, string userPrompt, IReadOnlyList<ToolSchema> tools, CancellationToken ct);
    public abstract Task<AssistantTurn> SendToolResults(
        IReadOnlyList<ToolResult> results, CancellationToken ct);
    public abstract Task<AssistantTurn> SendUserMessage(
        string userPrompt, CancellationToken ct);

    public bool Started { get; private set; }
    public int LastContextTokens { get; private set; }
    public virtual int MaxResumeContextTokens => 120000;
    public bool CanResume { get; }

    protected AssistantTurn BuildTurn(
        string textContent, IReadOnlyList<ToolCall> toolCalls, bool requiresToolResponse,
        TokenUsage usage, TurnStop stop = TurnStop.Normal, string stopDetail = null);

    public void NotifyToolResults(IReadOnlyList<ToolResult> results);
}

public class AssistantTurn          // public fields
{
    public string TextContent;
    public IReadOnlyList<ToolCall> ToolCalls;
    public bool RequiresToolResponse;
    public TokenUsage Usage;
    public TurnStop Stop;
    public string StopDetail;       // the provider's reason, set when Stop is Failed
}

public enum TurnStop { Normal, MaxTokens, Refusal, Failed }

public class ToolCall   { public string Id; public string Name; public JObject Input; }
public class ToolResult { public string ToolUseId; public string Content; public bool IsError; }
public class ToolSchema { public string Name; public string Description; public JObject InputSchema; }

public struct TokenUsage
{
    public int InputTokens;       // fresh input, cache hits excluded
    public int CacheReadTokens;
    public int CacheWriteTokens;
    public int OutputTokens;
    public static TokenUsage operator +(TokenUsage a, TokenUsage b);  // field-wise sum
}
```

### Behaviour

Subclasses hold the provider's native message history and never build an `AssistantTurn` themselves. They call `BuildTurn` once per parsed response. `BuildTurn`, in order:

1. adds `usage` to `TotalUsage`;
2. sets `Started = true`;
3. remembers `requiresToolResponse` and `stop` as the last turn's state;
4. sets `LastContextTokens` to the sum of all four usage fields of this turn;
5. creates the `AssistantTurn`, raises `AssistantTurnCompleted` with it, and returns it.

`CanResume` is true only when all of these hold: `Started`; the last turn did not require a tool response; the last stop was `TurnStop.Normal`; `LastContextTokens <= MaxResumeContextTokens`. It therefore follows the most recent turn, and a budget of 0 disables resuming.

`NotifyToolResults` raises `ToolResultsRecorded`. `AgentLoop` calls it; subclasses don't.

`TurnStop` meanings: `Normal` is a finished turn or a hand-off to tools. `MaxTokens` means the output cap cut generation off, so the last tool call may hold incomplete arguments that still parse as JSON. `Refusal` means the provider declined or blocked, and none of the turn's tool calls may run. `Failed` means the provider produced no usable reply, and none may run either.

`TotalUsage` spans the conversation's whole life. A resumed chat therefore reports the running total of the chat, not of the latest prompt.

Why there is a resume budget: the transcript is re-sent on every hop, so an unbounded chat gets steadily dearer and finally overflows the model's window. Canon files on disk are the durable memory, so dropping the transcript loses the conversational thread, not world state.

## `StorytellerDispatcher.cs`

### Public API

```csharp
public class StorytellerDispatcher
{
    public delegate Task<RunResult> RunFunc(CancellationToken ct);
    public StorytellerDispatcher(ILog log);

    public bool IsRunning { get; }                 // from Start until Tick has drained the result
    public TimeSpan? RunDuration { get; }          // elapsed while running, else null
    public RunResult LastResult { get; private set; }
    public DateTime? LastResultAtUtc { get; private set; }

    public event Action<string> RunStarted;        // run name
    public event Action<AssistantTurn> AssistantTurn;
    public event Action<IReadOnlyList<ToolResult>> ToolResults;
    public event Action<RunResult> RunFinished;

    public bool Start(string runName, RunFunc func);
    public void Cancel();
    public void Tick();

    public Conversation AttachConversation(Conversation conv);
    public void EmitAssistantTurn(AssistantTurn turn);
    public void EmitToolResults(IReadOnlyList<ToolResult> results);

    public readonly SessionSlot<Conversation> ApiSession;
    public readonly SessionSlot<string> CliSession;
    public void ResetSession();
    public void Shutdown();
}

public sealed class RunSlot
{
    public bool IsBusy { get; }
    public TimeSpan? Elapsed { get; }
    public bool Start(Func<CancellationToken, Task<RunResult>> run, Action<Exception> onError);
    public void Cancel();
    public bool CancelAndWait(TimeSpan timeout);   // false when the run outlasts it
    public bool TryFinish(out RunResult result);
}

public sealed class SessionSlot<T> where T : class
{
    public T Take(string key, out int generation);
    public void Store(string key, T session, int generation);
    public bool Reset();                           // true when a session was held
}

public static class RunError { public static string Describe(Exception ex); }

public struct RunResult
{
    public bool Success; public string Message; public int FilesWritten;
    public TimeSpan Duration; public TokenUsage TotalUsage;
    public static RunResult Ok(int filesWritten);     // Success = true
    public static RunResult Failed(string err);       // Success = false, Message = err
    public static RunResult Cancelled();              // Success = false, Message = "Cancelled"
    public RunResult WithDuration(TimeSpan d);        // these four set one field on the copy
    public RunResult WithFilesWritten(int n);         // and return it
    public RunResult WithMessage(string m);
    public RunResult WithUsage(TokenUsage u);
}
```

One instance exists, `Mod.Storyteller`, created in `Mod.OnLoad` before the systems are registered. `Mod.OnDispose` calls `Shutdown()`, which cancels the run and waits up to 3 s for it to end: worker threads die with the game, and a CLI run still has its process tree to kill.

### One run at a time

The gate is the in-process `Task` reference in `RunSlot`, not a lock file: one CS2 process owns the city folder, and a crash takes the task with it, so there is no stale lock to clean up. The run starts on a thread of its own, not on a thread pool worker: the pool is shared with the game and can be busy for many seconds ([14](14-llm-providers.md#threads)).

| State | `IsRunning` | Leaves by |
|---|---|---|
| Idle | false | `Start` |
| Running | true | the task completing |
| Completed, not drained | true | `Tick` |

A completed run keeps the slot until `Tick` has drained it. A second run let in during that gap would replace the first one's result, and its `RunFinished` would never fire. Nobody is turned away by this: the panel shows the run as active until `RunFinished`, and the autonomous loop tries again on its next tick.

`Start(runName, func)`:

1. If `IsRunning`, log and return `false`. Nothing is queued.
2. Raise `RunStarted(runName)`.
3. Create a `CancellationTokenSource`, record the UTC start time, and start a wrapper (`LongRunning`, unwrapped) that awaits `func(token)` and stamps the duration. An `OperationCanceledException` becomes `RunResult.Cancelled()` if the token was cancelled; without that it is a timeout from inside the run and counts as a failure. Any other exception becomes `RunResult.Failed(RunError.Describe(ex))`, and the full exception with its stack is logged as a warning. The task itself never faults.
4. Return `true`.

`Cancel()` does nothing when idle, otherwise it cancels the token. The run ends when the awaited HTTP call or process notices.

`Tick()` is called every frame at the top of `ExportSystem.OnUpdate`, before any of that system's in-game gates, so completions drain at the main menu too. When the task has completed it takes the result out of the slot (`RunSlot.TryFinish`, which hands out each result once and disposes the token source), stores `LastResult` and `LastResultAtUtc`, unsubscribes from the active conversation and forgets it, then raises `RunFinished`.

`AttachConversation(conv)` returns null for null. Otherwise it unsubscribes from any previously active conversation, makes `conv` active, forwards its two events to `AssistantTurn` and `ToolResults`, and returns `conv`. Unsubscribing first matters because a resumed conversation is attached once per run and would otherwise fire twice. `EmitAssistantTurn` and `EmitToolResults` raise the same events for the CLI path, which has no `Conversation`.

### Error messages

`RunError.Describe` gives the one line the panel shows. The first rule that matches decides, after unwrapping an `AggregateException`:

| Exception | Message |
|---|---|
| `HttpRequestException` | `Could not reach the model provider. Check your internet connection and try again. (<message of the innermost exception>)` |
| message of the form `<Name> API <status>: <body>` | `<Name> API <status>: <reason>` plus the advice below. The reason is `error.message` or a string `error` from a JSON body, else the body as it is |
| exactly `Exception`, a `TimeoutException`, or a type of the mod's own | its message, which was written for the player |
| anything else | `The run stopped on an unexpected error: <message> Details are in CityStoryMod.log.` |

Each quoted text becomes one line: whitespace runs collapse to a space, more than 300 characters are cut with `…`, and a missing full stop is added. Advice by status:

- 401, 403: `Check the API key in Options.`
- 404: `Check the model name in Options.`
- 429: `The provider's rate limit or quota is used up. Wait a while, or check your plan.`
- 500 and above: `The provider is having trouble. Try again later.`

### Session continuity

Two `SessionSlot`s let a follow-up prompt see the previous one: `ApiSession` parks the `Conversation` object, `CliSession` the Claude Code session id ([14](14-llm-providers.md#chat-session)). A slot holds a session with a string key and a generation counter, under one lock (take and store run on the worker, reset on the main thread).

- `Take(key, out generation)` outputs the current generation, returns the session if its key equals `key`, else null. The slot is emptied either way, so a run that doesn't store anything forgets the chat.
- `Store(key, session, generation)` stores only if `generation` still equals the current one. A reset that lands while a run is in flight therefore wins, and the cleared chat stays cleared.
- `Reset()` increments the generation and empties the slot.

`ResetSession()` resets both. It is called from `PromptUISystem.ClearChatHistory`, which runs on the save-load edge and on a city rename.

## `StorytellerRun.cs`

```csharp
public static class StorytellerRun
{
    public static StorytellerDispatcher.RunFunc Build(string commandName, ILog log);
    public static StorytellerDispatcher.RunFunc BuildFreeForm(string userPrompt, ILog log);
    public static StorytellerDispatcher.RunFunc BuildCommandWithSuffix(
        string commandName, string promptSuffix, ILog log);
}
```

Each returns a function that reads its inputs when it runs, not when it is built. Common prologue:

- `Mod.Settings` null → `Failed("Settings not initialized.")`
- `Mod.LastExportedCityDir` null or empty → `Failed("No exported city yet — trigger an export (Ctrl+Shift+E) first.")`

Then route on `Settings.Provider`:

| Entry point | Used by | `AnthropicCLI` | API providers | Part of the chat? |
|---|---|---|---|---|
| `Build(name)` | active events | `ClaudeCliRunner.RunAsync(name)`: prompt `/<name>` | command file inlined, new conversation | no |
| `BuildFreeForm(text)` | panel prompt box and command menu | `RunPromptAsync(text)` | `<text>` as the user message | yes |
| `BuildCommandWithSuffix(name, suffix)` | quickstart founding | `RunPromptAsync("/<name>\n\n<suffix>")` | command file inlined, then suffix, new conversation | CLI only |

A run that is part of the chat continues the previous one and is continued by the next. The others neither take nor replace the parked session.

**Slash commands.** Claude Code expands `/name` natively. The API providers don't, so `Build` and `BuildCommandWithSuffix` inline the command file (see `RunCommandAsync`). A slash command the player types or picks in the panel goes through `BuildFreeForm`, so on an API provider the model receives the literal text `/session-start` and has to open `.claude/commands/session-start.md` itself, which the city's `CLAUDE.md` tells it about.

Why the quickstart block is inlined and not left to the model: weaker API models don't think to read the command file, and the founding answers must be honoured on every provider.

**New conversations** are constructed from settings:

| `Provider` | Constructor |
|---|---|
| `AnthropicAPI` | `new AnthropicConversation(ApiKey, Model, log)` |
| `OpenAI` | `new OpenAiConversation(ApiKey, Model, log)` |
| `Gemini` | `new GeminiConversation(ApiKey, Model, log)` |
| `Ollama` | `new OllamaConversation(OllamaBaseUrl, Model, log)` |
| other | throw `InvalidOperationException($"Unknown provider: {provider}")` |

They are passed through `Mod.Storyteller.AttachConversation` when a dispatcher exists.

**Chat resume (API providers, `BuildFreeForm` only):**

1. `key` = these four joined by `|`: provider name, model (or empty), `OllamaBaseUrl` when the provider is Ollama else empty, `Path.GetFullPath(cityDir)`.
2. `ApiSession.Take(key, out generation)`. If the result isn't null but `CanResume` is false, log it and discard it.
3. Create a new conversation if there is none. Attach it.
4. Run `AgentLoop.RunPromptAsync`.
5. If the result succeeded and `conv.CanResume`, `ApiSession.Store(key, conv, generation)`.

A run that failed, was cancelled, hit the hop cap with calls outstanding, or was cut off is not parked, because its transcript may be one the provider would reject. The next prompt starts fresh. Autonomous runs don't take or replace the parked chat: they fire every few minutes and would re-send an ever-growing history.

If `Mod.Storyteller` is null the prompt runs on a new conversation with no parking.

## `AgentLoop.cs`

```csharp
public static class AgentLoop
{
    public static Task<RunResult> RunCommandAsync(
        Conversation conv, string cityDir, string commandName, ILog log, CancellationToken ct);
    public static Task<RunResult> RunCommandAsync(
        Conversation conv, string cityDir, string commandName, string promptSuffix, ILog log, CancellationToken ct);
    public static Task<RunResult> RunPromptAsync(
        Conversation conv, string cityDir, string userPrompt, ILog log, CancellationToken ct);
}
```

| Constant | Value | Meaning |
|---|---|---|
| `MaxHops` | 50 | tool rounds per run, so at most 51 requests |
| `MaxTruncatedInARow` | 3 | consecutive cut-off responses before giving up |

### Command prompts

`RunCommandAsync` reads `<cityDir>/.claude/commands/<commandName>.md`. If it doesn't exist: `Failed($"Missing command file: {fullPath}")`. The user prompt is the whole file, YAML frontmatter included, followed by a snapshot hint and the optional suffix. `CommandPrompt.Compose(command, arguments, snapshotHint, suffix)` builds it, replacing every `$ARGUMENTS` in the command text with the arguments. Claude Code does that itself when it expands a command; here the mod has to. `AgentLoop` passes no arguments, so the placeholder is removed, and command files must read sensibly without it. The suffix is not substituted.

```
<command file text>

---

<snapshot hint>

---

<suffix>
```

The last `---` block is present only when the suffix isn't blank. All separators are `\n`. The snapshot hint is one of:

- `No snapshots have been exported yet for this city.` when `<cityDir>/snapshots` is missing or has no `snapshot-*.json`.
- `Latest snapshot: snapshots/snapshot-<ts>.json\nUse the read_file tool to load it.` using the last file by default array sort, city-relative, with `/` separators.

### The loop

Preconditions, checked in this order and returned as failures:

- city dir blank or missing: `City dir not found: <cityDir>`
- prompt blank: `Empty prompt.`
- no `CLAUDE.md` in the city dir: `Missing CLAUDE.md: <fullPath>`

The system prompt is the full text of `<cityDir>/CLAUDE.md` and nothing else. One `ToolExecutor` is created per run.

```
turn = conv.Started ? SendUserMessage(prompt) : SendInitial(system, prompt, ToolSchemas.Default)
hop = 0; truncatedInARow = 0
for (;; hop++)
    throw if cancelled
    if turn.Stop == Refusal:   return Failed(REFUSED)  + files written + usage
    if turn.Stop == Failed:    return Failed(UNUSABLE) + files written + usage
    if turn.Stop == MaxTokens:
        truncatedInARow++
        if truncatedInARow >= 3: return Failed(CUT_OFF) + files written + usage
    else truncatedInARow = 0
    if !turn.RequiresToolResponse or hop >= 50: break
    results = ToolTurn.Execute(turn, tools.Execute, warn)
    conv.NotifyToolResults(results)
    turn = conv.SendToolResults(results)
capped = turn.RequiresToolResponse
```

The reply to the 50th round gets the same checks as any other. Only a reply that still asks for tools counts as capped.

A resumed conversation already carries the system prompt and tool list, so edits to `CLAUDE.md` don't reach a chat until it starts fresh.

Results, all carrying `conv.TotalUsage` and `tools.FilesWritten`:

| Ending | Result |
|---|---|
| Normal | `Ok`, no message |
| Final text reply cut off (`MaxTokens`, no tool calls) | `Ok`, message `The last reply was cut off because it reached the model's length limit.` |
| Capped: the 51st response still asks for tools | `Ok`, message `The run stopped after 50 rounds of file work, so it may be unfinished. Files written up to then were kept.` Its tool calls are logged, not run |
| `Failed` turn | `Failed`, `The model didn't return a usable reply (<StopDetail>), so the run stopped. Files written before that point were kept.` |
| Refusal | `Failed`, `The model declined this request, so the run stopped. Files written before that point were kept.` |
| 3 cut-offs in a row | `Failed`, `The model's output was cut off at the output-token limit 3 times in a row, so the run stopped. Files written before that point were kept.` |
| Exception from the provider | propagates to the dispatcher, which turns it into `Failed` |

Why a refusal runs none of its tools: it can cut a tool call off mid-argument. Why three: a model that keeps hitting the cap won't recover by being asked again, and each attempt is a full-price maximum-length response.

Logging, useful for debugging but free in wording: per hop, the four token counts; per tool round, each call as `name(firstScalarField=value)` with the value cut to 57 characters plus `…` when longer than 60; token totals and files written at the end.

## `ToolSchemas.cs`

```csharp
public static class ToolSchemas { public static IReadOnlyList<ToolSchema> Default { get; } }
```

Seven tools, in this order. `InputSchema` is a `JObject` with keys in the order `type`, `properties`, `required`. Keep names, order and text exact: the list is part of the cached prompt prefix, and the descriptions steer the model.

```json
[
  {
    "name": "read_file",
    "description": "Read a UTF-8 text file inside the city dir. Returns the file contents.",
    "input_schema": {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "Path relative to the city dir, starting with a subdirectory name (e.g. 'canon/city.md', 'sessions/2026-01-12-session-start.md'). No leading slash." }
      },
      "required": ["path"]
    }
  },
  {
    "name": "write_file",
    "description": "Write a UTF-8 text file inside the city dir. Overwrites existing files. Creates parent directories as needed. Use this for new files; to change part of an existing file use edit_file, and to add to the end of one use append_file. A very long file should be written in parts: write_file for the first part, then append_file for the rest.",
    "input_schema": {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "Path relative to the city dir, starting with a subdirectory name (e.g. 'canon/city.md', 'sessions/2026-01-12-session-start.md'). No leading slash." },
        "content": { "type": "string", "description": "UTF-8 text to write." }
      },
      "required": ["path", "content"]
    }
  },
  {
    "name": "edit_file",
    "description": "Replace one exact passage in an existing file inside the city dir, leaving the rest untouched. Use this instead of write_file whenever you are changing part of a file (updating a canon entry, closing a session stub, adding a line to an index). old_string must appear exactly once in the file; if it appears more than once, include more surrounding text.",
    "input_schema": {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "Path relative to the city dir (e.g. 'canon/INDEX.md'). No leading slash." },
        "old_string": { "type": "string", "description": "The exact text to replace, copied from the file including whitespace and line breaks." },
        "new_string": { "type": "string", "description": "The text to put in its place. Use an empty string to delete the passage." }
      },
      "required": ["path", "old_string", "new_string"]
    }
  },
  {
    "name": "append_file",
    "description": "Append UTF-8 text to the end of a file inside the city dir, creating the file (and parent directories) if it does not exist. Nothing is added automatically, so start the content with a line break if the file's last line should stay separate. Use this for log-style files (session notes, timelines) and for continuing a long file started with write_file.",
    "input_schema": {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "Path relative to the city dir (e.g. 'sessions/S03-2026-01-12-open.md'). No leading slash." },
        "content": { "type": "string", "description": "UTF-8 text to add at the end of the file." }
      },
      "required": ["path", "content"]
    }
  },
  {
    "name": "list_dir",
    "description": "List entries in a directory inside the city dir. Returns one entry per line, with 'dir:' or 'file:' prefix.",
    "input_schema": {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "Path relative to the city dir, e.g. 'canon' or 'sessions'. Use '.' for the city root. No leading slash." }
      },
      "required": ["path"]
    }
  },
  {
    "name": "glob",
    "description": "Find files matching a wildcard pattern (e.g. 'canon/*.md', 'sessions/**/*.md') inside the city dir. Returns matching paths one per line.",
    "input_schema": {
      "type": "object",
      "properties": {
        "pattern": { "type": "string", "description": "Wildcard pattern relative to the city dir." }
      },
      "required": ["pattern"]
    }
  },
  {
    "name": "wizard_done",
    "description": "Call once at the end of a quickstart founding to report the result to the native UI. Only call this when a <<QUICKSTART_CONFIG>> block was present in the prompt.",
    "input_schema": {
      "type": "object",
      "properties": {
        "city_name": { "type": "string", "description": "The founded city's name." },
        "region": { "type": "string", "description": "The pinned region (one of the canon region enum values)." },
        "founded": { "type": "string", "description": "Founding year or era phrase, if one was written." },
        "premise": { "type": "string", "description": "One-sentence playthrough premise." }
      },
      "required": ["city_name", "region", "premise"]
    }
  }
]
```

## `ToolExecutor.cs`

```csharp
public class ToolExecutor
{
    public ToolExecutor(string cityDir);                       // stores Path.GetFullPath(cityDir)
    public int FilesWritten { get; private set; }
    public string Execute(string toolName, JObject input);     // result text, or throws
    public static string TakePendingWizardDone();              // pops the payload, or null
}
```

`Execute` returns text for the model. Bad input throws an `Exception` whose message is written for the model; `ToolTurn` turns that into an error result. `FilesWritten` counts successful write, append and edit calls, so two edits of one file count twice.

### Path guard

This is the boundary that keeps the model inside the city folder. Every `path` argument goes through these checks, in order, and each failure is a plain `Exception` with a message for the model:

1. Null or empty → throw `Path is empty.`
2. Starts with two separators (`/` or `\` in any mix): a UNC share or a `\\?\` / `\\.\` device path → throw `Path must be relative to the city dir.`
3. Strip leading `/` and `\`. Empty now → throw `Path is empty.`
4. Contains `:` → throw. This covers drive paths, drive-relative `C:foo` and NTFS alternate data streams.
5. Contains a control character or `< > " | * ?` → throw.
6. Split on both `/` and `\`; empty and `.` segments are skipped. A segment that is exactly `..` → throw `Path may not contain '..' segments.` A segment ending in a dot or a space → throw, because Windows strips them and `.. ` would mean something else than it says. A segment whose part before the first dot (trailing spaces ignored) is a device name (`CON`, `PRN`, `AUX`, `NUL`, `CONIN$`, `CONOUT$`, `COM0`–`COM9`, `LPT0`–`LPT9`, superscript digits included) → throw. `wait..md` is allowed.
7. `full = Path.GetFullPath(Path.Combine(cityDir, relative))`. Unless `IsInside(cityDir, full)` → throw `Path escapes the city dir.` `IsInside` (public, static) is true when `full` equals the folder or starts with it plus a separator, ordinal, so a sibling such as `<city>-old` is outside. The stored city dir has no trailing separator.

A single leading slash is forgiven because small local models write `/sessions/foo.md` as if the city folder were the root.

`content`, `old_string` and `new_string` must be present and be JSON strings, otherwise throw `Missing required string argument '<name>'.` An empty string is valid. Without this check a call with no `content` would save an empty file over real canon.

### Tools

`<path>` in results is the argument as the model gave it. Files are read and written as UTF-8 without a byte-order mark (`File.ReadAllText` / `WriteAllText` / `AppendAllText` defaults).

| Tool | Does | Returns |
|---|---|---|
| `read_file` | Reads the whole file, no size cap | the text, or `File not found: <path>` (a normal result, not an error) |
| `write_file` | Creates parent dirs, overwrites | `Wrote <path>` |
| `append_file` | Creates parent dirs, appends | `Appended <n> characters to <path>`, n = `content.Length` |
| `edit_file` | Replaces one exact passage | `Edited <path>` |
| `list_dir` | Immediate children, directories first | one line each, `dir:  <name>` (two spaces) or `file: <name>` (one space); `(empty)`; or `Directory not found: <path>` (a normal result) |
| `glob` | See below | city-relative paths with `/`, one per line; or `(no matches)` |
| `wizard_done` | Stores the payload for the panel | `Founding summary recorded; the player's result card will show it.` |
| anything else | | throw `Unknown tool: <name>` |

Every line of `list_dir` and `glob`, the last included, ends with `Environment.NewLine`; `(empty)` and `(no matches)` have none. Entries keep the order the file system returns.

**`edit_file`**, in order: resolve `path`; require both strings; then

1. `old_string` empty → throw `old_string is empty.`
2. equal strings → throw `old_string and new_string are identical; nothing to change.`
3. file missing → throw `File not found: <path>`
4. If the file contains `\r\n` and `old_string` contains no `\r`, convert `\n` to `\r\n` in `old_string`, and normalise `new_string` to `\r\n` throughout. The model sees and writes `\n`; scaffolded files on Windows can carry `\r\n`, and the file keeps its own convention.
5. No ordinal match → throw `old_string was not found in <path>. Read the file and copy the text exactly, including whitespace.`
6. A second match, searching from the end of the first → throw `old_string matches more than one place in <path>. Include more surrounding text so it is unique.`
7. Replace and save. A failed edit leaves the file and `FilesWritten` untouched.

**`glob`**: the pattern can't be passed to `GetFullPath`, so it is split and guarded in parts. In order:

1. `pattern` missing or not a string → `Missing required string argument 'pattern'.`
2. Starts with two separators → throw. Turn `\` into `/` and strip leading slashes.
3. If it contains `**`, search all directories, else only the named one. Remove every `**/`, then turn any remaining `**` into `*`.
4. Split at the last `/` into a directory and a name. Empty name → throw. `*` or `?` in the directory → throw, naming `**/` as the alternative.
5. The name may not contain `:`, control characters or `< > " |`, and passes the segment checks of path-guard step 6.
6. The directory, when there is one, goes through the whole path guard. A directory that doesn't exist gives `(no matches)`.
7. `Directory.GetFiles(directory, name, option)`.

So `sessions/**/*.md` searches `*.md` recursively under `sessions`.

**`wizard_done`**: `QuickstartConfig.NormalizeWizardDone(input)` returns compact JSON with exactly the keys `city_name`, `region`, `founded`, `premise`, each the trimmed string value or `""` when missing or null. The result goes into a static slot with `Interlocked.Exchange`; `TakePendingWizardDone` exchanges it back to null. It is static because the executor is per run and the panel holds no reference to it; one slot is enough because runs don't overlap. The panel drains it every frame. This is the fast path only: `bootstrapped: true` in the city's `settings.json` is the authoritative completion signal, and on the CLI path this tool doesn't exist.

## `ToolTurn.cs`

```csharp
public static class ToolTurn
{
    public const string TruncatedCallMessage = "...";
    public static List<ToolResult> Execute(
        AssistantTurn turn, Func<string, JObject, string> execute, Action<string> warn = null);
}
```

Returns one result per call, in order, because providers need a reply to every call. `ToolUseId` is the call's `Id`.

- When `turn.Stop == TurnStop.MaxTokens`, the **last** call isn't run. Its result is `TruncatedCallMessage` with `IsError = true`, and `warn` gets a message naming the tool. Earlier calls were emitted in full and run normally.
- A call that throws gives `Error: <exception message>` with `IsError = true`, `warn` gets a message naming the tool, and later calls still run.
- Otherwise the result is the returned text with `IsError = false`.

`TruncatedCallMessage`, one line:

```
Error: your response hit the output-token limit, so this tool call was cut off and was NOT executed. Retry with less output per call: for a long file, write the first part with write_file and add the rest with append_file; to change part of an existing file, use edit_file instead of rewriting the whole file.
```

Why: arguments cut off mid-generation can still parse as a valid shorter object, and running it would save half a file as if it were the whole.

## `HttpRetry.cs`

```csharp
public struct HttpResult
{
    public int StatusCode;
    public string Body;
    public bool IsSuccess { get; }     // 200–299
}

public static class HttpRetry
{
    public const int DefaultMaxRetries = 4;
    public static Task<HttpResult> SendAsync(
        HttpClient http,
        Func<HttpRequestMessage> buildRequest,
        CancellationToken ct,
        Action<string> onRetry = null,
        int maxRetries = DefaultMaxRetries,
        Func<TimeSpan, CancellationToken, Task> delay = null);   // null → Task.Delay
    public static bool IsRetryableStatus(int status);
}
```

Used by the Anthropic, OpenAI and Gemini conversations. Ollama calls it with `maxRetries: 0`, only for the timeout handling ([14](14-llm-providers.md)). A run is dozens of sequential requests, so one 429 would otherwise throw away every hop before it.

Each attempt (`attempt` starts at 0, at most `maxRetries` + 1 requests):

1. Throw `OperationCanceledException` if `ct` is cancelled, before sending.
2. Build a **new** request with `buildRequest` (a message can't be sent twice), send it, read the body.
3. If attempts are used up, or the response isn't retryable, return its status and body. Non-2xx is returned, never thrown.
4. Otherwise wait and go again.

**Retryable:** 408, 409, 429 and anything ≥ 500 (which includes Anthropic's 529). A response header `x-should-retry` of `true` or `false`, case-insensitive, overrides the status either way; other values are ignored. This is checked for every response, so a 200 carrying `x-should-retry: true` is retried too.

**Connection errors** (`HttpRequestException`) are retried the same way. When attempts are used up the last exception propagates.

**Timeouts** aren't retried. `HttpClient` reports its own timeout as a cancellation, so an `OperationCanceledException` while `ct` is not cancelled becomes `TimeoutException($"The request timed out after {http.Timeout.TotalMinutes:0.#} min without a response.")`. Left alone, the dispatcher would tell the player "Cancelled" when they cancelled nothing.

**Wait length.** A server-requested wait is used when it is greater than zero and at most 60 s:

- header `retry-after-ms`, parsed as an invariant-culture float in milliseconds; else
- header `retry-after`, as delta seconds or as an HTTP date minus now.

If `retry-after-ms` parses, `retry-after` isn't consulted, even when the first is out of range. In every other case, including all connection errors, back off: `min(30 s, 1 s × 2^attempt)`, reduced by a random 0–25% so clients that failed together don't return together. Nominal waits are 1, 2, 4 and 8 s. A wait longer than 60 s is ignored because a visible failure beats a run that looks hung.

**`onRetry`** is called before each wait with `$"{why}; retry {attempt + 1}/{maxRetries} in {wait.TotalSeconds:0.#}s"`, where `why` is `HTTP <status>` or `connection error (<exception message>)`.

## Acceptance

`RunSlot`:

- A finished run's result comes out of `TryFinish` once; after that the slot is free and `Elapsed` is null.
- `Start` after the task has ended but before `TryFinish` returns false, and `TryFinish` still gives the first run's result.
- `Cancel` on a waiting run gives `Cancelled`; on an idle slot it does nothing.
- A run that throws gives a failure with `RunError`'s message, and `onError` gets the exception itself. That includes a `TaskCanceledException` nobody asked for.
- `CancelAndWait` returns true once a cancelled run has cleaned up, or when idle, and false when the run ignores the cancel past the timeout.

`RunError.Describe`:

| Exception | Expect |
|---|---|
| `Anthropic API 401: {"type":"error","error":{"message":"invalid x-api-key"}}` | `Anthropic API 401: invalid x-api-key. Check the API key in Options.` |
| `Ollama API 404: {"error":"model 'nope' not found"}` | `Ollama API 404: model 'nope' not found. Check the model name in Options.` |
| `Gemini API 503: <html>\n  busy\n</html>` | `Gemini API 503: <html> busy </html>. The provider is having trouble. Try again later.` |
| `Anthropic API 400: …` with a message | the message, no advice |
| `HttpRequestException` around a DNS failure | starts with `Could not reach the model provider.` and names the host |
| `NullReferenceException` | starts with `The run stopped on an unexpected error:`, ends with the pointer to the log, no stack |
| a 5000-character body | under 350 characters, one line |

`SessionSlot`: a stored session comes back once and only for its key; asking with another key discards it. A `Reset` between `Take` and `Store` makes the store a no-op, and the next `Take` starts a new generation that can store again.

`HttpRetry`, with a scripted `HttpMessageHandler` and a `delay` that records and returns at once:

| Script | Expect |
|---|---|
| 200 `{"ok":true}` | success, that body, 1 call, no delays |
| each of 408, 409, 429, 500, 503, 529, then 200 `done` | body `done`, 2 calls, one retry message containing `HTTP <status>` |
| each of 400, 401, 403, 404 with `nope` | that status and body, 1 call |
| 529 ×3 (bodies 1, 2, 3), `maxRetries: 2` | 529, body `3`, 3 calls, 2 delays |
| 500 ×3, 200 | delays within 0.75–1.0, 1.5–2.0 and 3.0–4.0 s |
| 429 with `retry-after: 7`, 200 | exactly one delay of 7 s |
| 429 with `retry-after: 7` and `retry-after-ms: 1500`, 200 | exactly 1.5 s |
| 429 with `retry-after: 3600`, 200 | one delay, 0.75–1.0 s |
| 429 with `x-should-retry: false` | 429, 1 call |
| 400 with `x-should-retry: true`, 200 | success, 2 calls |
| throws `HttpRequestException("connection reset")`, 200 | success, retry message contains `connection reset` |
| throws `down` then `still down`, `maxRetries: 1` | throws `HttpRequestException` with message `still down`, 2 calls |
| throws `TaskCanceledException`, token live | `TimeoutException`, 1 call |
| token already cancelled | `OperationCanceledException`, 0 calls |
| 500, 200 | `buildRequest` called twice |

`ToolExecutor`, against a real temp directory:

- `edit_file` on `# Harrow\n\nPopulation: 1200\nFounded: 1911\n` changes only the matched line; `FilesWritten` is 1.
- An empty `new_string` deletes the passage: `keep\ndrop\nkeep too\n` minus `drop\n` gives `keep\nkeep too\n`.
- No match throws a message containing `not found`; two matches, `more than one`; missing file, `File not found`; empty `old_string`, `empty`; equal strings, `identical`. The file is unchanged each time.
- LF input against a CRLF file matches and keeps CRLF: `line one\r\nline two\r\nline three\r\n` with `line one\nline two` → `first\nsecond` gives `first\r\nsecond\r\nline three\r\n`.
- `edit_file` on `../outside.md` throws.
- `write_file` accepts `wait..md`, `stories/and then...there.md`, `/canon/city.md` and `./canon/city.md`.
- `write_file` throws a plain `Exception` and writes nothing for: `..`, `../outside.md`, `canon\..\..\outside.md`, `/../outside.md`, `.. /outside.md`, `canon/.../outside.md`, `canon./city.md`, `canon/city.md ` (trailing space), `C:\Windows\win.ini`, `C:outside.md`, `canon/city.md:hidden`, `\\server\share\a.md`, `//server/share/a.md`, `\\?\C:\a.md`, `\\.\pipe\a`, `NUL`, `canon/con.md`, `COM1 .txt`, `canon/a*.md`, a name with a NUL character.
- `IsInside` accepts the folder and its files and rejects `<folder>-old\a.md`.
- `glob` finds `canon/city.md` for `canon/*.md`, `/canon/*.md`, `canon\*.md`, `canon/**/*.md` and `**/*.md`; `nope/*.md` gives `(no matches)`; `../*`, `canon/../../*`, `.**/./*`, `..`, `C:/*`, `C:*`, `//server/share/*`, `canon/*/a.md`, `canon/`, `a|b`, an empty and a missing pattern all throw a plain `Exception`.
- `CommandPrompt.Compose` replaces `$ARGUMENTS` with the arguments, or removes it when there are none, and leaves the suffix alone.
- `append_file` adds to an existing file, and creates a missing file with its directories. `write_file` then `append_file` builds one file.
- `write_file` without `content` throws a message containing `content` and leaves the existing file alone. `content: ""` writes an empty file.
- Every name in `ToolSchemas.Default`, run with an empty input object, either succeeds or throws something not containing `Unknown tool`.

`ToolTurn`: a normal turn runs every call in order with ids preserved. A `MaxTokens` turn with calls a and b runs a only, returns two results, b's content equals `TruncatedCallMessage`, and there is one warning naming b's tool. A `MaxTokens` turn with one call runs nothing. `TruncatedCallMessage` mentions `append_file` and `edit_file`. A throwing first call gives `Error: <message>` and the second still runs.

`Conversation`, through a minimal subclass whose `Send*` methods call `BuildTurn`: not resumable before the first turn. Resumable after a clean one. Not resumable while tool calls are outstanding, after `MaxTokens`, `Refusal` or `Failed`, over the budget, or with a budget of 0. It becomes resumable again once a later turn closes cleanly. Usage 100 + 5000 + 300 + 40 gives `LastContextTokens` 5440.

## Known issues

None known.
