# 03 — Lifecycle, settings, locale

Covers `Mod.cs`, `Settings.cs` and `Locale.cs`, all in namespace `CityStoryMod`.

Related: [04](04-export-system.md), [13](13-agent-runtime.md), [15](15-active-events.md), [16](16-panel-bridge.md).

## `Mod`

The entry point: `public class Mod : IMod` (`Game.Modding`). It holds the state every other part shares.

### Public API

```csharp
public static readonly ILog Log;                          // LogManager.GetLogger("CityStoryMod").SetShowsErrorsInUI(true)
public static Settings Settings { get; private set; }
public static StorytellerDispatcher Storyteller { get; private set; }
public static readonly LoadedCity City;                  // which loaded game this is; see 05
public static string LastExportedCityDir => City.Dir;    // absolute path; null after every load until an export succeeds
public static string SessionId { get; private set; }      // "session-<unix seconds>"
public static DateTime SessionStartedAtUtc { get; private set; }

public void OnLoad(UpdateSystem updateSystem);
public void OnDispose();
```

- `SetShowsErrorsInUI(true)` means every `Log.Error` opens an error dialog in the game. Use `Error` only for things the player should see and `Warn` for the rest.
- `LastExportedCityDir` is the "current city" for the whole mod. `ExportSystem` drives `City` ([04](04-export-system.md), [05](05-city-folder.md)). Everything that needs the city folder reads `LastExportedCityDir` and does nothing when it is null. It never names the city that was loaded before.
- `SessionId` is set once per game launch, so the agent can group snapshots by play session without guessing from time gaps. It has nothing to do with the storyteller's `sessions/` files.

### `OnLoad`, in order

1. Set `SessionStartedAtUtc` and `SessionId` from the current UTC time.
2. Create `Settings`, call `RegisterInOptionsUI()`, then `AssetDatabase.global.LoadSettings("CityStoryMod", Settings, new Settings(this))`. Without `RegisterInOptionsUI()` the mod runs but never appears in Options.
3. Set `Settings.RevealApiKey = false`, whatever was saved.
4. Create the `StorytellerDispatcher` with `Log`. This comes before the systems because `PromptUISystem` subscribes to its events when it is created.
5. `GameManager.instance.localizationManager.AddSource("en-US", new Locale(Locale.EnglishEntries()))`.
6. Register four systems, in this order, each with `updateSystem.UpdateBefore<T>(SystemUpdatePhase.UIUpdate)`: `ExportSystem`, `PromptUISystem`, `ActiveEventsSystem`, `CameraNavSystem`.

Why `UIUpdate`: it keeps ticking while the game is paused; `GameSimulation` does not. Why `UpdateBefore`: `UpdateAt` creates the system but its `OnUpdate` was observed never to run.

### `OnDispose`

Call `Storyteller.Shutdown()` ([13](13-agent-runtime.md)), which cancels any run and waits briefly for it to end, and clear `Storyteller`; call `Settings.UnregisterInOptionsUI()` and clear `Settings`. Other code therefore treats both as nullable.

## `LlmProvider`

```csharp
public enum LlmProvider { AnthropicAPI, AnthropicCLI, OpenAI, Gemini, Ollama }
```

`AnthropicCLI` runs the player's installed Claude Code with its own login. The other four use the mod's own HTTP agent loop.

## `Settings`

```csharp
[FileLocation("ModsSettings/" + nameof(CityStoryMod) + "/" + nameof(CityStoryMod))]
public class Settings : ModSetting
{
    public Settings(IMod mod) : base(mod) { SetDefaults(); }
}
```

The game saves it as `<user data>\ModsSettings\CityStoryMod\CityStoryMod.coc`, in plain text, API key included.

### Properties

In declaration order, which is the order Options shows them. All have public getters and setters unless noted.

| Property | Type | Default | Control and attributes | Shown when |
|---|---|---|---|---|
| `IntervalMinutes` | int | `5` | Slider 0–60, step 1. 0 turns interval exports off | always |
| `MapRefreshEnabled` | bool | `false` | Toggle | always |
| `MapRefreshMinutes` | int | `30` | Slider 5–120, step 5. `HideByCondition(MapRefreshDisabled)` | `MapRefreshEnabled` |
| `AutoSessionStartOnSaveLoad` | bool | `false` | Toggle | always |
| `ActiveEventsEnabled` | bool | `false` | `[SettingsUIHidden]`. Saved here, switched from the panel | never |
| `ActiveEventsIntervalMinutes` | int | `10` | Slider 1–60, step 1 | always |
| `Provider` | `LlmProvider` | `AnthropicAPI` | Dropdown | always |
| `RevealApiKey` | bool | `false` | Toggle. `HideByCondition(IsCliProvider)` | provider isn't the CLI |
| `ApiKeyStatus` | string | computed | Text input, `DisableByCondition(AlwaysTrue)`, `HideByCondition(ApiKeyStatusHidden)` | not CLI and key not revealed |
| `ApiKey` | string | `""` | Text input. `HideByCondition(ApiKeyEditorHidden)` | not CLI and key revealed |
| `Model` | string | `"claude-opus-5-5"` | Text input | always |
| `OllamaBaseUrl` | string | `"http://localhost:11434"` | Text input. `HideByCondition(IsOllamaProvider, invert: true)` | provider is Ollama |
| `OllamaContextTokens` | int | `65536` | Slider 8192–262144, step 8192. `HideByCondition(IsOllamaProvider, invert: true)` | provider is Ollama |
| `ShowToolCalls` | bool | `false` | Toggle | always |
| `OpenStoryFolder` | bool, set only | — | `[SettingsUIButton]`. The setter ignores its value and opens the folder | always |

The attributes come from `Game.Settings`: `SettingsUISlider(min, max, step, scalarMultiplier = 1, unit = "")`, `SettingsUITextInput`, `SettingsUIHidden`, `SettingsUIButton`, `SettingsUIHideByCondition(typeof(Settings), nameof(X))` and `SettingsUIDisableByCondition(typeof(Settings), nameof(X))`. Defaults are assigned in `public override void SetDefaults()`.

Get-only condition properties, all `[SettingsUIHidden] public bool`:

| Property | Value |
|---|---|
| `MapRefreshDisabled` | `!MapRefreshEnabled` |
| `IsOllamaProvider` | `Provider == LlmProvider.Ollama` |
| `IsCliProvider` | `Provider == LlmProvider.AnthropicCLI` |
| `ApiKeyEditorHidden` | `IsCliProvider \|\| !RevealApiKey` |
| `ApiKeyStatusHidden` | `IsCliProvider \|\| RevealApiKey` |
| `AlwaysTrue` | `true` |

### API key masking

The key must not show up on a stream or in a screenshot. `ApiKeyStatus` and `ApiKey` share one slot, and exactly one is visible for non-CLI providers.

`ApiKeyStatus` getter, on the trimmed `ApiKey`:

- empty or null → `(no key set)`
- otherwise eight asterisks, a space, and the last four characters (the whole key if it has four or fewer): `******** abcd`

Its setter does nothing, because the Options UI writes values back. Options has no "lost focus" event to hide the key on, which is why `OnLoad` resets `RevealApiKey`.

`ApiKey` and `Model` are deliberately not provider-specific: changing provider means pasting a different key and model id into the same fields.

### Open story folder

Opens `Mod.LastExportedCityDir`, or `<EnvPath.kUserDataPath>\ModsData\CityStoryMod` when no city has been exported. Creates the directory if needed and opens it with `Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })`. A failure is logged as an error.

### Who reads what

| Setting | Read by |
|---|---|
| `IntervalMinutes`, `MapRefreshEnabled`, `MapRefreshMinutes`, `AutoSessionStartOnSaveLoad` | `ExportSystem` |
| `ActiveEventsEnabled`, `ActiveEventsIntervalMinutes` | `ActiveEventsSystem`; `PromptUISystem` also sets `ActiveEventsEnabled` |
| `Provider`, `ApiKey`, `Model`, `OllamaBaseUrl`, `OllamaContextTokens` | `StorytellerRun`; `PromptUISystem`, to warn when the provider isn't fully configured |
| `ShowToolCalls` | `PromptUISystem` |

Settings are read at the moment of use, so changes apply without a restart.

## `Locale`

```csharp
public class Locale : IDictionarySource
{
    public Locale(Dictionary<string, string> entries);
    public IEnumerable<KeyValuePair<string, string>> ReadEntries(
        IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts);   // returns the entries
    public void Unload();                                                             // nothing to do
    public static Dictionary<string, string> EnglishEntries();
}
```

English only, defined in code.

### Key formats

The game derives option keys from the settings asset id, which is `<assembly>.<namespace>.<mod class>` = `CityStoryMod.CityStoryMod.Mod`.

| For | Key |
|---|---|
| Section title | `Options.SECTION[CityStoryMod.CityStoryMod.Mod]` |
| Option label | `Options.OPTION[CityStoryMod.CityStoryMod.Mod.Settings.<Property>]` |
| Option description | `Options.OPTION_DESCRIPTION[CityStoryMod.CityStoryMod.Mod.Settings.<Property>]` |
| Enum value in a dropdown | `Options.CityStoryMod.CityStoryMod.Mod.<ENUMTYPE IN CAPITALS>[<Value>]` |

The enum format differs from the other three. With the wrong key the dropdown shows the raw key as its label.

### English text

Section title: `Ghostwriter`

Provider dropdown, `Options.CityStoryMod.CityStoryMod.Mod.LLMPROVIDER[...]`:

- `AnthropicAPI`: `Anthropic (API key)`
- `AnthropicCLI`: `Anthropic (Claude Code CLI)`
- `OpenAI`: `OpenAI`
- `Gemini`: `Google Gemini`
- `Ollama`: `Ollama (local)`

Options (label, then description). Backticks inside a description are part of the string.

**`IntervalMinutes`** — Auto-export interval (minutes)

> Wall-clock minutes between automatic exports. Set to 0 to disable interval exports; the hotkey still works.

**`MapRefreshEnabled`** — Auto-refresh spatial map

> When on, the mod periodically regenerates the spatial map (terrain, water, roads, zoning, and service buildings) so it tracks the city as you build and terraform. Off by default — the map refresh is heavier than a snapshot and runs on the main thread, so it can briefly hitch on large cities. The Refresh-map button in the Ghostwriter window always works regardless of this setting.

**`MapRefreshMinutes`** — Spatial map refresh interval (minutes)

> Wall-clock minutes between automatic spatial-map refreshes. Kept separate from (and usually longer than) the snapshot interval because regenerating the map is more expensive. Hidden when auto-refresh is off.

**`AutoSessionStartOnSaveLoad`** — Auto-start session on save load

> When on, the mod writes an open session stub into the city's sessions folder the moment a save is loaded. The next Claude conversation lands in a live session without needing /session-start. Skipped if a prior session is still open. Off by default — when off, the agent prompts you to run /session-start yourself.

**`ActiveEventsEnabled`** — Active events (autonomous storyteller)

> When on, the Ghostwriter periodically proposes new story events while you play — open threads with 2-4 in-world response options for you to act on in-game — and auto-resolves them when the snapshot shows you've acted (or when their in-world deadline passes). Off by default. Continuous LLM activity costs real provider tokens; the storyteller is paused when the sim is paused or you've been idle for several minutes so it doesn't run into a void. The agent caps open events at 3-5 to keep the inbox manageable.

**`ActiveEventsIntervalMinutes`** — Active events interval (minutes)

> Wall-clock minutes between autonomous /story-driven runs. The actual gap can be longer — if you're idle when the interval elapses, the storyteller waits until you're active again. Lower values mean more frequent proposals (and higher token spend); higher values mean a slower-paced inbox. Only used while active events are on.

**`Provider`** — LLM provider

> Which LLM service drives the in-game ghostwriter. Anthropic (API) uses a direct key against api.anthropic.com — paste a key below and you're done. Anthropic (Claude Code CLI) shells out to the `claude` command on your PATH and uses whatever credentials you've logged into the CLI with (including a Max subscription) — requires Claude Code to be installed and `claude --version` to work in the same shell CS2 was launched from. OpenAI / Gemini / Ollama use their respective HTTP APIs.

**`RevealApiKey`** — Show / edit API key

> Reveal the editable API key field. Off by default — the key shows masked (last 4 characters only) so it can't be caught on a stream or screenshot. Turn this on to paste or change the key, then off again to re-hide it. Always resets to off the next time the mod loads, so a revealed key never carries into a new session.

**`ApiKeyStatus`** — API key

> Masked view of the configured API key — only the last 4 characters are shown. Turn on "Show / edit API key" above to reveal and edit the full value.

**`ApiKey`** — API key

> API key for the LLM provider selected above. Stored in this mod's settings file in plain text — anyone with access to your AppData can read it. Get a key from your provider's console (e.g. console.anthropic.com for Claude). Not required when Provider is Anthropic (Claude Code CLI) — the CLI carries its own credentials.

**`Model`** — Model id

> Model id passed to the selected provider. Defaults to claude-opus-5-5 (matches Anthropic default). When you switch providers, paste a matching model id (e.g. gpt-5 for OpenAI, gemini-2.5-pro for Google, llama3.3 for Ollama).

**`OllamaBaseUrl`** — Ollama base URL

> Base URL of your Ollama server. Defaults to http://localhost:11434. Change if you run Ollama on a different host or port (e.g. a beefier home server). Only used when Provider is Ollama.

**`OllamaContextTokens`** — Ollama context size (tokens)

> How much text the Ollama model can keep in view at once. The Ghostwriter needs about 40,000 tokens to found a city and more once it has grown; with less, Ollama cuts off its instructions without any error. Larger values need more memory (RAM or VRAM) and can make replies much slower if the model no longer fits on your graphics card. Only used when Provider is Ollama.

**`ShowToolCalls`** — Show tool calls in Ghostwriter output

> When on, every file the Ghostwriter reads or writes, every grep, and every tool result appear as their own rows in the chat. Useful for debugging an agent that isn't behaving. Off by default — leaves the chat clean for normal play.

**`OpenStoryFolder`** — Open story folder

> Opens the current city's story folder in your file explorer (or the parent folder if no city has been exported yet). Read snapshots, canon, and session files there.

`ActiveEventsEnabled` has text although it is hidden from Options, so it is ready if the toggle ever moves there.

## Known issues

- `ApiKeyStatus` is written to the settings file along with the real properties. It is harmless, since the key is there in full and the setter ignores what is read back.
