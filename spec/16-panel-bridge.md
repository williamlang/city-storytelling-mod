# 16 — Panel bridge (C# side of the Ghostwriter panel)

The bridge between the React panel and the mod: value bindings the panel reads, triggers it fires, the scans that feed the canon browser and the events inbox, direct `settings.json` editing, camera navigation, and the text block that carries the quickstart form to the agent.

| Rebuilt file | Contents |
|---|---|
| `Systems/PromptUISystem.cs` | `PromptUISystem`, `ChatMessage`, `SlashCommand` |
| `Systems/CameraNavSystem.cs` | `CameraNavSystem` |
| `Storyteller/QuickstartConfig.cs` | `QuickstartConfig` (pure C#, unit-tested) |
| `Storyteller/ChatEpoch.cs` | `ChatEpoch` (pure C#, unit-tested) |
| `Storyteller/CitySettings.cs` | `CitySettings` (pure C#, unit-tested) |

Depends on: [03](03-lifecycle-settings-locale.md) (`Mod`, `Settings`), [04](04-export-system.md) (`ExportSystem`), [05](05-city-folder.md) (`TextUtils`, `OpenEvents`), [09](09-peer-mod-bridges.md) and [10](10-carto-export.md) (`IsAvailable` probes), [12](12-raster-and-map-image.md) (`MapCoords`), [13](13-agent-runtime.md) (`StorytellerDispatcher`, `StorytellerRun`, `ToolExecutor`), [15](15-active-events.md) (`ActiveEventsSystem`). The other side of every binding is in [17](17-panel-ui.md).

## Public API

```csharp
namespace CityStoryMod.Systems
{
    public partial class PromptUISystem : UISystemBase
    {
        public override GameMode gameMode => GameMode.Game | GameMode.Editor | GameMode.MainMenu;

        public void ClearChatHistory(string reason);   // ExportSystem: save-load edge, city rename
        public void ShowAlert(string message);         // ExportSystem, CartoExportRunner
        public void NotifySaveLoadEdge();              // ExportSystem: save-load edge
        public void SetCartoExporting(bool exporting); // CartoExportRunner
        public void CartoExportFinished(bool success); // CartoExportRunner; ends the export and publishes cartoResult
    }

    public partial class CameraNavSystem : GameSystemBase
    {
        public void FlyTo(double worldX, double worldZ);
    }

    [Serializable] public class ChatMessage  { public string role; public string text; }
    [Serializable] public class SlashCommand { public string name; public string description; public int order; }
}

namespace CityStoryMod.Storyteller
{
    public static class QuickstartConfig
    {
        public const string BeginMarker = "<<QUICKSTART_CONFIG>>";
        public const string EndMarker   = "<<END_CONFIG>>";
        public static string BuildConfigBlock(string configJson);
        public static string NormalizeWizardDone(JObject input);
    }

    public sealed class ChatEpoch
    {
        public void Cleared();               // the chat was wiped
        public void RunStarted();            // the run keeps the current epoch
        public int RunStamp { get; }         // epoch of the latest run
        public bool IsCurrent(int stamp);
        public bool RunIsCurrent { get; }    // false from a clear until the next run starts
    }

    public static class CitySettings
    {
        public static JObject Read(string cityDir, Action<string> warn = null);
        public static bool TryReadForUpdate(string cityDir, out JObject settings, out string error);
        public static bool IsBootstrapped(JObject settings);
        public static string GetString(JObject settings, string key);
    }
}
```

`ChatMessage` and `SlashCommand` have lowercase field names because they are serialized as is and read by TypeScript.

Both systems are registered with `UpdateBefore<T>(SystemUpdatePhase.UIUpdate)`, so they run while the game is paused.

## Bindings

Everything is in binding group `"CityStoryMod"`. Value bindings are `Colossal.UI.Binding.ValueBinding<T>`, triggers are `TriggerBinding` / `TriggerBinding<T>`, all added with `AddBinding` in `OnCreate`.

Two rules shape the types:

- **No 64-bit integers.** The game has no value writer for `Int64`; a `ValueBinding<long>` throws at construction. The failure shows up elsewhere as a misleading "system state is not initialized", and the real cause is in `Modding.log`. Times are therefore whole seconds in an `int`.
- **Structured data travels as one JSON string**, in both directions. This avoids custom writers and multi-argument triggers.

### Values (C# → UI)

| Name | Type | Initial | Meaning |
|---|---|---|---|
| `messages` | string | `[]` | JSON array of `{ "role": "user" \| "assistant", "text": string }`, whole history, oldest first |
| `isRunning` | bool | `false` | An agent run is in flight. Includes autonomous runs, not only chat prompts |
| `tokenSummary` | string | `""` | Token usage line, see [Token summary](#token-summary) |
| `lastError` | string | `""` | Last run's failure message, an alert, or why a run was refused. Empty means none |
| `lastNotice` | string | `""` | `RunResult.Message` of the last successful run (hop cap reached, final reply cut off). Empty means none |
| `runName` | string | `""` | Name of the run in flight, `""` when idle |
| `availableCommands` | string | `[]` | JSON array of `{ name, description, order }`, see [Slash commands](#slash-commands) |
| `canonTree` | string | `{}` | JSON object `{ "<subdir>": [ { name, path, content } ] }`, see [Canon tree](#canon-tree) |
| `openEvents` | string | `[]` | JSON array of `{ path, title, date, in_world_deadline }`, see [Open events](#open-events) |
| `cartoExporting` | bool | `false` | A Carto export is queued or running |
| `cartoResult` | string | `""` | How the last requested map refresh ended: `ok:<n>` or `failed:<n>`, where `<n>` goes up by one each time so a repeated outcome is still a change |
| `cartoAvailable` | bool | `false` | `CartoBridge.IsAvailable` |
| `setupNeeded` | bool | computed | No usable LLM provider is configured, see [Provider setup](#provider-setup) |
| `activeEventsEnabled` | bool | from settings | `Settings.ActiveEventsEnabled` |
| `nextEventAtUtcSec` | int | `0` | Unix seconds of the next eligible autonomous event; `0` when the loop is off |
| `activeEventsPaused` | bool | `false` | The autonomous loop is frozen (game paused or no city loaded) |
| `quickstartAvailable` | bool | `false` | The city has not been founded and the player has not dismissed the offer |
| `wizardDone` | string | `""` | JSON `{ city_name, region, founded, premise }` once founding reports; empty otherwise |
| `electionsAvailable` | bool | `false` | `ElectionsBridge.IsAvailable` |
| `infoloomAvailable` | bool | `false` | `InfoLoomBridge.IsAvailable` |
| `customChirpsAvailable` | bool | `false` | `CustomChirpsBridge.IsAvailable` |
| `storySettings` | string | `{}` | JSON of the editable `settings.json` fields, see [Story settings](#story-settings) |

The three peer-mod flags must not be read in `OnCreate`. The probes latch their first answer, and at that point the mod manager may not have loaded the peer mod yet.

### Triggers (UI → C#, main thread)

| Name | Argument | Effect |
|---|---|---|
| `submitPrompt` | string | Starts a run from the typed prompt |
| `cancelRun` | — | `Mod.Storyteller?.Cancel()` |
| `clearMessages` | — | `ClearChatHistory`: cancels any run, forgets the conversation and empties the chat |
| `refreshGeography` | — | `ExportSystem.RequestCartoExport(automatic: false)`; the explicit request that bypasses the crash guard |
| `uiLog` | string | Writes `[UI] <message>` to the mod log. The in-game UI has no console a player can reach |
| `setActiveEventsEnabled` | bool | Writes `Mod.Settings.ActiveEventsEnabled` and updates the binding; no-op when unchanged or settings are null |
| `mapGoto` | string `"x,y"` | Flies the camera, see [Camera navigation](#camera-navigation) |
| `startQuickstart` | — | The player opened the wizard, see [Quickstart](#quickstart) |
| `dismissQuickstart` | — | Hides the offer until the next save load |
| `foundCity` | string (JSON) | Runs the founding |
| `saveSettings` | string (JSON) | Writes preference fields to `settings.json` |

## Threading

The dispatcher raises `RunStarted` (inside `Start`) and `RunFinished` (inside `Tick`) on the main thread, and `AssistantTurn` and `ToolResults` on the run's worker thread. Bindings may only be touched on the main thread. The two run events are applied at once. The two worker events only enqueue to a `ConcurrentQueue`, add to a usage accumulator and set a flag; `OnUpdate` applies them.

`OnCreate` subscribes to the four events on `Mod.Storyteller`. If that is null it logs a warning and continues without them.

### Stale runs

Clearing the chat only asks the run in flight to cancel, so that run goes on producing events, possibly after another city has loaded. `ChatEpoch` recognises them: each clear starts a new epoch, a run keeps the one it started in, and every queued message is stamped with its run's epoch. From a run whose epoch has passed, nothing reaches `messages`, `lastError`, `lastNotice`, `tokenSummary` or `wizardDone`; its end still resets `isRunning` and `runName`. A run started afterwards is in the new epoch and is unaffected.

### Event handlers

- **RunStarted**: note the run's epoch, reset the usage accumulator, set `runName` and `isRunning = true`, and clear `lastError`, `lastNotice` and `tokenSummary`.
- **AssistantTurn**: enqueue an `assistant` message with `turn.TextContent` when it is not blank. When the text is blank, `Settings.ShowToolCalls` is on, and there are tool calls, enqueue a summary line instead. Always add `turn.Usage` and flag a usage update.
- **ToolResults**: ignored unless `ShowToolCalls` is on. Each result becomes an `assistant` message `[tool result] <content>`, or `[tool error] <content>`. Content over 1500 characters is cut to 1500 and followed by `\n… [+<n> chars truncated]`, where `<n>` is the dropped count formatted `N0`.
- **RunFinished**: force a rescan of commands, canon tree, open events, quickstart state and story settings, since the run may have changed any of them. Drain queued messages and any pending founding summary, then set `isRunning = false` and `runName = ""`. For a stale run, stop there. Otherwise, if the result's input + output tokens are above 0, publish `tokenSummary` from the result's total. On success `lastError` is `""` and `lastNotice` is the result message (or `""`); on failure `lastError` is the result message, else `Run failed`, and `lastNotice` is `""`.

Tool summary line: `[tool calls: Name(arg), Name(arg)]`. `arg` is the first of the input fields `file_path`, `path`, `command`, `pattern`, `url` that is present and not null, cut to 77 characters plus `…` when longer than 80. With none present the parentheses are omitted. A null name prints `?`.

## OnUpdate

Runs every UI tick, in this order. Each scan is cached against the city dir it last ran for, so an idle tick costs a few comparisons and no disk access. `cityDir` is `Mod.LastExportedCityDir`, which is null until the first export of the game session.

1. Drain queued messages, dropping stale ones; if any were added, publish `messages`.
2. If `cityDir` changed (or the cache was invalidated): rescan `availableCommands`.
3. If quickstart is dirty or `cityDir` changed: recompute `quickstartAvailable`. It starts dirty.
4. If `cityDir` changed (or invalidated): rebuild `storySettings`.
5. `ToolExecutor.TakePendingWizardDone()`; if non-empty and the run is not stale, publish `wizardDone` and mark quickstart dirty.
6. If `cityDir` changed: rebuild the file watcher.
7. For each of the watcher's two stamps, if it is set and 250 ms have passed since its latest write: clear it and invalidate what depends on it. The canon stamp invalidates the canon tree and open events. The settings stamp invalidates commands, canon tree, quickstart and story settings.
8. If invalidated or `cityDir` changed: rescan `canonTree`, then `openEvents`.
9. Mirror `cartoAvailable`, `electionsAvailable`, `infoloomAvailable`, `customChirpsAvailable`, `setupNeeded`, `nextEventAtUtcSec` (`ActiveEventsSystem.NextFireUtcSec`) and `activeEventsPaused` (`ActiveEventsSystem.IsActiveEventsPaused`), publishing each only when it differs from the last published value.
10. Usage flag: publish `tokenSummary`, unless the run is stale.

### Token summary

`in <input> • out <output>`, followed by ` • cache r<read>/w<write>` when either cache number is above 0. Empty when input + output is 0. Example: `in 4823 • out 1102 • cache r12300/w800`.

### Provider setup

`setupNeeded` is true when `Mod.Settings` is null, or a required field is blank for the selected provider:

| Provider | Required |
|---|---|
| `AnthropicCLI` | `Model` |
| `Ollama` | `OllamaBaseUrl`, `Model` |
| `AnthropicAPI`, `OpenAI`, `Gemini` | `ApiKey`, `Model` |

The CLI's own login can't be checked from here.

## Runs

All runs started from the panel go through one helper, `StartRun(runName, runFunc, displayText, cartoCommand)`:

1. If `Mod.Storyteller` is null, warn, set `lastError` to say the storyteller isn't ready, and return false.
2. Drain queued messages, so that what came before stays above the prompt.
3. `dispatcher.Start(runName, runFunc)`. It refuses when a run is in flight; then set `lastError` to say the storyteller is still busy and return false, with nothing added to the chat and no Carto refresh.
4. If `displayText` is not blank, add it as a `user` message and publish `messages`. The run's replies are queued and only the main thread drains them, so the prompt comes first.
5. If `cartoCommand` is `new-city` or `session-end`, call `RequestCartoExport(automatic: true)`. Carto takes a few hundred milliseconds, so its files are fresh before the model's first tool call.

| Source | Run name | Run function | Shown in chat | Carto command |
|---|---|---|---|---|
| `submitPrompt` | `ui-prompt` | `StorytellerRun.BuildFreeForm(prompt, log)` | the prompt | the prompt's slash command, if any |
| `foundCity` | `quickstart-found` | `StorytellerRun.BuildCommandWithSuffix("new-city", block, log)` | `/new-city` | `new-city` |

A blank prompt is ignored. The slash command of a prompt is the run of non-whitespace characters after a leading `/` (leading whitespace allowed), lowercased; `/` alone is not a command. The bridge does not expand slash commands. A chat-typed one is sent as text; see [13](13-agent-runtime.md).

### Clearing and alerts

- **`ClearChatHistory(reason)`** cancels any run, calls `Mod.Storyteller.ResetSession()` so the next prompt doesn't continue a conversation the player can no longer see (failures of these two are swallowed), starts a new chat epoch, empties the list and the pending queue, sets `messages` to `[]`, clears `tokenSummary`, `lastError` and `lastNotice`, and logs the reason. The `clearMessages` trigger calls it.
- **`ShowAlert(message)`** publishes a non-blank message to `lastError` and logs a warning. It stays until a run starts or finishes, or the chat is cleared.

## City folder scans

### Slash commands

For each `<cityDir>/.claude/commands/*.md` (no recursion): `name` is the file stem; `description` and `order` come from the frontmatter through `TextUtils.GetFrontmatterField`. A missing description is `""`; a missing or non-integer order is `int.MaxValue`. Sort by order ascending, then name ordinal. A file that can't be read is still listed, with those defaults.

`new-city` is left out when `settings.json` has `bootstrapped: true`. No other command is filtered.

Returns `[]` when the city dir is empty or the commands folder is missing.

### Canon tree

Subdirectories, in output order: `canon`, `characters`, `companies`, `places`, `factions`, `events`, `stories`, `sessions`, `secrets`.

- `secrets` is included only when `settings.json` has `secrets_visibility` exactly equal to `shown`.
- Only `*.md` directly inside each folder, sorted by path, ordinal ignoring case. Empty and missing folders are omitted. Key order in the JSON object is the order above.
- Entry: `name` = file stem, `path` = `<subdir>/<file name>` with a forward slash, `content` = file text.
- Content over 20000 characters is cut there and followed by `\n\n*[truncated — file is larger than 20KB]*`. A read failure gives `*[error reading file: <message>]*`.
- Above 500 files in total, every `content` is `""` (names and paths only) and a warning is logged. This keeps a runaway folder from stalling the game.

Contents are sent with the tree so any number of files can be open at once without a request per file. The UI never asks for a file by path, so there is no read endpoint to guard.

### Open events

`OpenEvents.Scan` ([05](05-city-folder.md)) decides which files are open and how they are ordered, so the inbox agrees with the autonomous loop's cap. The bridge publishes four of its fields:

```json
[{ "path": "events/2026-07-28-mill-restart.md", "title": "…", "date": "2026-07-28", "in_world_deadline": "2027-03-01" }]
```

### File watcher

One `FileSystemWatcher` on the city dir: `IncludeSubdirectories = true`, `NotifyFilter = FileName | LastWrite | DirectoryName`, `InternalBufferSize = 65536` (the maximum; the default overflows when an agent writes a dozen files at once). Created, changed, deleted and renamed all go to one handler.

The handler runs on a thread-pool thread. It takes the changed path relative to the city dir and writes `DateTime.UtcNow.Ticks` with `Interlocked.Exchange` to one of two fields: the settings stamp for the root `settings.json`, or the canon stamp when the first segment is one of the nine canon subdirectories (both ignoring case). Nothing else happens there. Changes under `snapshots/`, `carto/` and the other root files, including the 10-second `clock.json` rewrite, are ignored.

The watcher is replaced when the city dir changes and disposed in `OnDestroy`. If it can't be created, log a warning; the canon tree and settings-dependent views then refresh only when a run finishes, on Save, or (story settings) on a save-load edge.

## Story settings

`storySettings` carries the preference fields of `<cityDir>/settings.json`, with a default for each missing one:

| Key | Default | Values |
|---|---|---|
| `secrets_visibility` | `"hidden"` | `hidden`, `shown` |
| `levelup_storylines` | `true` | bool |
| `cast_density` | `"balanced"` | `tight`, `balanced`, `sprawling` |
| `content_maturity` | `"pg-13"` | `cozy`, `pg-13`, `gritty` |
| `storyteller_proactivity` | `"on-request"` | `on-request`, `proactive` |
| `git_versioning` | `false` | bool |
| `integrations` | `[]` | array of `elections`, `infoloom`, `customchirps`, or unknown ids |

Every read of `settings.json` goes through `CitySettings`, which never throws. A missing or unparseable file reads as empty, so every field takes its default. `bootstrapped` counts only as the boolean `true` or the string `"true"`, and `secrets_visibility` only as a string. A non-array `integrations` reads as `[]`. Values are passed through without checking them against the lists above.

**`saveSettings`** writes the file directly, with no model call:

1. No city dir, or a payload that isn't a JSON object: warn and stop. A blank payload is treated as `{}`.
2. Load the current file with `TryReadForUpdate`; a missing file starts from `{}`. If the file is there but can't be read or parsed, warn, explain in `lastError` and stop. Writing would drop `bootstrapped` and every other key.
3. Copy each of the six scalar keys present in the payload, and `integrations` if it is an array. Leave every other key alone, in particular `bootstrapped` and `cs2_mod_output_dir`.
4. Write it back indented (`Formatting.Indented`). On failure, warn and stop.
5. Publish `storySettings` rebuilt from disk, and invalidate the canon tree so that `secrets/` appears or disappears.

## Quickstart

The wizard offers to found a city whose story hasn't been written yet. `bootstrapped: true` in `settings.json` is the authoritative sign that it has.

- **Availability**: `quickstartAvailable = cityDir is set && bootstrapped is not true && not dismissed`. A missing file counts as not founded.
- **`startQuickstart`**: if a city dir is set, `<cityDir>/carto/processed` doesn't exist and Carto is available, call `RequestCartoExport(automatic: true)`. No model call.
- **`dismissQuickstart`**: set the in-memory dismissed flag and publish false.
- **`NotifySaveLoadEdge`**: clear the dismissed flag, mark quickstart and story settings dirty, and clear `wizardDone`.
- **`foundCity`**: ignore a blank payload. Clear `wizardDone`, build the config block, and start the founding run. The block is appended to the command so it is honoured on every provider, while the chat shows only `/new-city`.
- **Completion**: either the agent calls the `wizard_done` tool, whose payload reaches `wizardDone` in step 5 of `OnUpdate`, or the run finishes having set `bootstrapped: true`, which turns `quickstartAvailable` off. The Claude Code CLI provider can't call the tool, so the second must be enough on its own.

### Config block

`BuildConfigBlock` turns the form's JSON into a block with `\n` line endings, no trailing newline, and every field in this fixed order:

```
<<QUICKSTART_CONFIG>>
region: Europe
name: Selkirk Falls
tone: noir
focus: citizens, civic
player_role: character
player_character_name: Mara Vance
real_world_refs: fictional
cast_density: balanced
content_maturity: pg-13
secrets_visibility: hidden
levelup_storylines: true
storyteller_proactivity: on-request
git_versioning: false
integrations: elections, infoloom
<<END_CONFIG>>
```

Each line is `<key>: <value>`, with the space after the colon kept when the value is blank. Values:

| Input | Output |
|---|---|
| missing or null | blank |
| `name` missing, null or whitespace | `(suggest)` — the agent picks a name |
| string, number | trimmed text |
| boolean | `true` / `false` |
| array | trimmed non-empty, non-null items joined with `, `; blank when none |

Keys not in the list are dropped. The form never sends objects or text with line breaks, and neither gets special handling. Null, blank or unparseable input, or JSON that isn't an object, gives a complete block with everything blank except `name: (suggest)`. A blank field means the agent decides or asks; see the `new-city` command in [20](20-template-commands-and-files.md). There is no `era` field: the agent derives the era from the in-game date.

### Founding result

`NormalizeWizardDone(input)` returns compact JSON with exactly `city_name`, `region`, `founded`, `premise`. Each is the trimmed text of that field, or `""` when missing or null. Null input gives four empty strings. `ToolExecutor` calls it for the `wizard_done` tool.

## Camera navigation

`mapGoto` receives `"x,y"` in the agent's coordinate frame: metres from the map centre, x east, y north. Split at the first comma, parse both halves as invariant floats (trimmed), and warn and stop if the comma is missing or first, or either half doesn't parse. Convert with `MapCoords.RecenteredToWorld(x, y, out worldX, out worldZ)` and call `CameraNavSystem.FlyTo`.

The game has no animated "go to". `Game.Rendering.CameraController` applies whatever is written to `pivot` (the ground point it orbits) and `zoom` at once, so the system eases them itself.

| Constant | Value |
|---|---|
| Duration | 0.6 s |
| Zoom on arrival | 400 (about street level; the controller clamps it) |
| Arrival distance | 2 m |

- **`FlyTo`**: get `CameraUpdateSystem.gamePlayController`; warn and stop when null (no city loaded). Record the current pivot and zoom, set the target pivot to `(worldX, 0, worldZ)`, reset the elapsed time and start. A new call replaces a flight in progress.
- **Each update while flying**: if the controller is gone, stop. Set `CameraUpdateSystem.activeCameraController` to the gameplay controller, since the player may be following a citizen and writes to an inactive controller show nothing. Advance by `max(0, UnityEngine.Time.unscaledDeltaTime)`, which keeps moving while the game is paused. With `t` the clamped fraction of the duration and `e = SmoothStep(0, 1, t)`, set pivot x and z to the interpolation from start to target and zoom to the interpolation towards 400. Leave pivot y as the controller has it, because it follows the terrain. Stop when `t` reaches 1 or the pivot is within 2 m, setting x and z exactly on the target.

`UnityEngine.Time` must be fully qualified; `ComponentSystemBase.Time` shadows it.

## Acceptance

`QuickstartConfigTests`, with a full payload like the example above:

| Input | Expected |
|---|---|
| Full payload | Starts with `<<QUICKSTART_CONFIG>>\n`, ends with `\n<<END_CONFIG>>`, contains each `key: value` line |
| `"focus": ["citizens","civic"]` | `focus: citizens, civic` |
| `"levelup_storylines": true`, `"git_versioning": false` | `levelup_storylines: true`, `git_versioning: false` |
| `"integrations": []` | contains `integrations: \n`, no `integrations: [` |
| `{"integrations":["elections"]}` | `integrations: elections` |
| `{"name":""}`, `{"name":"   "}`, `{}` | `name: (suggest)` |
| `{"name":"  Port Haldane  "}` | `name: Port Haldane` |
| `null`, `""`, `not json {{{` | complete block, `name: (suggest)`, `region: \n` |
| `{"region":"Asia"}` | `region: Asia`, `tone: \n` |
| `NormalizeWizardDone` with four fields | same four values |
| … without `founded` | `founded` present and `""` |
| … with null | `city_name` and `premise` are `""`, no exception |

`ChatEpochTests`: a run is current until the chat is cleared; its stamp and anything stamped after the clear are then stale; a run started afterwards is current while the old stamp stays stale.

`CitySettingsTests`:

| Input | Expected |
|---|---|
| `bootstrapped` is `true` or `"true"` | bootstrapped |
| `false`, `"false"`, `"yes"`, `1`, null, an object, an array, missing, no settings | not bootstrapped, no exception |
| `GetString` on an array, object, boolean, null or missing key | null |
| `Read` of a missing file / a file that isn't a JSON object | null, warning only for the second |
| `TryReadForUpdate` of a missing file / a truncated file / a valid one | true with `{}` / false with an error / true with every key |

In the game: loading a save while a run is in flight leaves the new city's chat empty with no error and the panel idle; editing `secrets_visibility` in `settings.json` or saving it in Story settings shows or hides `secrets/` within about a second; a prompt appears as a user row at once and the reply streams in; editing a canon file on disk updates the browser within about a second; clicking a coordinate moves the camera even while paused; Save in Story settings changes only the listed keys of `settings.json`.

## Known issues

None.
