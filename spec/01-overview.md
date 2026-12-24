# 01 — Overview

Ghostwriter is a code mod for Cities: Skylines II (CS2). While the player builds, it exports the state of the city to files, and a language model reads those files and writes the city's story: characters, companies, factions, events and longer pieces, kept as Markdown the player owns. The player talks to it through a panel in the game.

## Terms

| Term | Meaning |
|---|---|
| **City folder** | `ModsData/CityStoryMod/<slug>/` under the game's user data folder. One per city name. Everything the mod and the agent share is in it |
| **Snapshot** | A JSON file with the full state of the city at one moment |
| **Export** | Taking a snapshot and writing it, with the folder upkeep that goes with it |
| **Agent**, **storyteller** | The language model working in the city folder, following the folder's `CLAUDE.md` |
| **Run** | One prompt to the agent and everything it does before it stops |
| **Canon** | The story files the agent maintains: `canon/`, `characters/`, `companies/`, `places/`, `factions/`, `events/`, `sessions/`, `stories/`, `secrets/` |
| **Founding** | The first run for a city, `/new-city`, which writes its premise and first characters. A founded city has `"bootstrapped": true` in its `settings.json` |
| **Template** | The files the mod copies into every city folder: the agent's instructions, slash commands and canon stubs |
| **Peer mod** | Another player's mod that this one reads or drives by reflection: Carto, Elections, InfoLoom, Custom Chirps |
| **Panel** | The in-game React window |

## How it fits together

```
┌──────────────────────────── CS2 process ────────────────────────────┐
│                                                                      │
│  ECS world ──► collectors ──► ExportSystem ──► SnapshotDiff          │
│                                   │                                  │
│  Carto ◄── CartoExportRunner ◄────┤        ActiveEventsSystem        │
│    │                              │                │                 │
│    ▼                              │                ▼                 │
│  CartoProcessor                   │      StorytellerDispatcher ──► model
│    │                              │         ▲      │ (worker thread) │
│    │        PromptUISystem ───────┼─────────┘      │                 │
│    │          ▲    ▲              │                │                 │
│    │   React panel │              │                │                 │
└────┼───────────────┼──────────────┼────────────────┼─────────────────┘
     ▼               │ file watcher ▼                ▼
   carto/processed/  └──────────  city folder  ◄── canon files, requests
```

Two rules shape the design:

1. **Files are the interface.** The agent never calls the game and the game never parses prose. The mod writes snapshots, map chunks and `clock.json`; the agent writes canon. When the agent wants something done in the game, it leaves a request file and the mod answers with a results file. This is why the same city folder works with four HTTP providers, the Claude Code CLI, or a person in a text editor.
2. **The sensor doesn't interpret.** Collectors report numbers and names. What they mean for the story is decided in the template, which can change without touching C#.

### What happens when

| Moment | Effect |
|---|---|
| CS2 starts | `Mod.OnLoad` creates a session id, loads settings and registers four systems ([03](03-lifecycle-settings-locale.md)) |
| A city loads | The chat clears. An export runs, creating or updating the city folder. A city without map data also gets a Carto export ([04](04-export-system.md), [10](10-carto-export.md)) |
| Every `IntervalMinutes`, or Ctrl+Shift+E | An export |
| Every 10 seconds | `clock.json` is rewritten and request files are processed |
| The player submits a prompt or command | A run ([13](13-agent-runtime.md)) |
| The player founds a city in the wizard | A `/new-city` run with the form's answers attached ([16](16-panel-bridge.md)) |
| Active events is on | A `/story-driven` run on its own interval, and `/events-resolve` after exports while events are open ([15](15-active-events.md)) |
| Canon files change | The panel's browser and event list refresh |

## City folder

```
<slug>/
├── snapshots/snapshot-<unix>.json     mod     7 days kept
├── carto/
│   ├── GeoJSON/, GeoTIFF/             Carto   raw output, not read by the agent
│   └── processed/                     mod     index.md, elevation.md, water.md, roads.md,
│                                              districts/<slug>.md, map.png, roads.svg
├── clock.json                         mod     live date and pointers
├── naming-requests.json, chirp-requests.json   agent → mod
├── naming-results.json, chirp-results.json     mod → agent
├── CLAUDE.md, mod-effects.md, .claude/, …      template, updated until the player edits a file
├── .template-manifest.json            mod     hashes behind that rule
├── settings.json                      agent at founding; panel and player afterwards
└── canon/ characters/ companies/ places/ factions/ events/ sessions/ stories/ secrets/
                                       agent and player
```

Next to the city folders, `ModsData/CityStoryMod/carto-guard.json` holds the Carto crash guard's state for all cities.

| File | Format in |
|---|---|
| Snapshots | [06](06-snapshot-schema.md) |
| `clock.json`, request and results files | [04](04-export-system.md) |
| `carto/processed/*` | [11](11-carto-processor.md), [12](12-raster-and-map-image.md) |
| `.template-manifest.json`, open-session stub | [05](05-city-folder.md) |
| `settings.json`, canon files and their frontmatter | [19](19-template-playbook.md), [20](20-template-commands-and-files.md) |
| `carto-guard.json` | [10](10-carto-export.md) |

## Threads

| Thread | What runs there |
|---|---|
| Main (Unity) | All four systems, every ECS read, the Carto export (which blocks the game while it runs), snapshot writing, all panel binding updates, `StorytellerDispatcher.Tick` |
| Worker (`Task.Run`) | A storyteller run: HTTP calls, tool execution, the CLI subprocess. Never touches Unity or ECS |
| File watcher | Only stamps the time of a change; the main thread does the rescan after a debounce |

Results cross back to the main thread through queues drained on the next tick. Only one run exists at a time.

All four systems are registered with `UpdateBefore<T>(SystemUpdatePhase.UIUpdate)`, in this order: `ExportSystem`, `PromptUISystem`, `ActiveEventsSystem`, `CameraNavSystem`. That phase keeps ticking while the game is paused; `GameSimulation` does not. Use `UpdateBefore`: with `UpdateAt` the systems were created but never ticked.

## Rules for the whole codebase

- **Every peer mod is optional at compile time.** Bridges find types by name, check what they need, and switch themselves off with one log line when something is missing. No project reference to a peer mod.
- **One failure costs one block.** A collector or bridge that fails logs and returns null; the export continues.
- **`Log.Error` opens a dialog in the game.** Use it for failures the player should know about, and `Warn` for the rest.
- **No ECS queries per frame.** Reads happen during an export only.
- **No game types in shared logic.** Anything that can be written without `Game.*`, `Unity.*` or `Colossal.*` is its own file, so the test project can compile it. Such code takes a logging callback instead of an `ILog`.
- **Never lose the player's writing.** The template sync skips edited files, a rename moves the folder but never merges, and the agent's tools can't leave the city folder.
- **C# 9 on .NET Framework 4.8**, with `partial` system classes ([02](02-build-and-packaging.md)).

## Source map

| Path | Spec |
|---|---|
| `CityStoryMod.csproj`, `Properties/`, `tests/…csproj`, `UI/webpack.config.js` | [02](02-build-and-packaging.md) |
| `Mod.cs`, `Settings.cs`, `Locale.cs` | [03](03-lifecycle-settings-locale.md) |
| `Systems/ExportSystem.cs`, `Systems/Requests/` | [04](04-export-system.md) |
| `TextUtils.cs`, `PathUtils.cs`, `TemplateScaffolder.cs`, `LoadedCity.cs`, `CityRename.cs`, `SessionStub.cs`, `Storyteller/CityPointers.cs`, `Storyteller/OpenEvents.cs` | [05](05-city-folder.md) |
| `Systems/Collectors/`, including the game-free `BudgetBlock.cs`, `DemographicsTally.cs`, `TradePrice.cs` | [07](07-snapshot-collectors.md) |
| `Snapshot/` | [08](08-snapshot-diff.md) |
| `Storyteller/ElectionsBridge.cs`, `InfoLoomBridge.cs`, `CustomChirpsBridge.cs` | [09](09-peer-mod-bridges.md) |
| `Storyteller/CartoBridge.cs`, `CartoExportGuard.cs`, `Systems/CartoExportRunner.cs` | [10](10-carto-export.md) |
| `Storyteller/CartoProcessor.cs` | [11](11-carto-processor.md) |
| `Storyteller/GeoTiffReader.cs`, `PngWriter.cs`, `Raster.cs`, `MapCoords.cs` | [12](12-raster-and-map-image.md) |
| `Storyteller/StorytellerDispatcher.cs`, `RunSlot.cs`, `RunResult.cs`, `RunError.cs`, `SessionSlot.cs`, `StorytellerRun.cs`, `CommandPrompt.cs`, `AgentLoop.cs`, `Conversation.cs`, `ToolSchemas.cs`, `ToolExecutor.cs`, `ToolTurn.cs`, `HttpRetry.cs` | [13](13-agent-runtime.md) |
| `Storyteller/*Conversation.cs`, `AnthropicPromptCache.cs`, `ResponseParsing.cs`, `ClaudeCliRunner.cs`, `ClaudeChat.cs`, `ClaudeStream.cs`, `ChildProcess.cs` | [14](14-llm-providers.md) |
| `Systems/ActiveEventsSystem.cs`, `ActiveEventsCadence.cs` | [15](15-active-events.md) |
| `Systems/PromptUISystem.cs`, `CameraNavSystem.cs`, `Storyteller/QuickstartConfig.cs`, `ChatEpoch.cs`, `CitySettings.cs` | [16](16-panel-bridge.md) |
| `UI/src/` | [17](17-panel-ui.md), [18](18-panel-styling-and-cohtml.md) |
| `UI/dev/`, UI tests | [18](18-panel-styling-and-cohtml.md) |
| `template/` | [19](19-template-playbook.md), [20](20-template-commands-and-files.md) |

## Build order

Each step ends with something that can be checked before the next one starts.

1. **Pure C# with its tests**: 05, 08, 10 (guard only), 11, 12, 13 (the files marked pure), 14 (`AnthropicPromptCache`), 16 (`QuickstartConfig`). Check: `dotnet test` on the test project, with the tests from each file's Acceptance section. No game needed.
2. **A mod that loads**: 02, 03. Check: Ghostwriter appears in the game's Options with its texts.
3. **Snapshots**: 04, 06, 07, with an empty template folder. Check: Ctrl+Shift+E in a loaded city writes a snapshot that matches 06, and a second one has a `diff`.
4. **Template**: 19, 20. Check: the files appear in the city folder. Running Claude Code there by hand and typing `/new-city` founds the city. From here the product works without the panel.
5. **Map data**: 10, 11, 12 in the game, with Carto installed. Check: `carto/processed/` fills on the first load of a new city.
6. **Agent runtime**: 13, 14, one provider first.
7. **Panel**: 16, 17, 18. Build the UI against the browser harness before the game. Check: founding a city from the wizard, chatting, stopping a run, and opening a file.
8. **The rest**: 09 (each peer mod), 15.

## Checking it in the game

The tests don't reach code that touches the game. After any change there, quit CS2, build, start it again and load a save; the DLL is locked while the game runs. Then:

| Check | Expect |
|---|---|
| Load a founded city | Empty chat, a new snapshot without `diff`, `clock.json` updating every 10 seconds, also while paused |
| Load a new, named city | City folder with the template, a Carto export, and the founding banner in the panel |
| Rename the city, export | The folder is renamed and nothing is left at the old name |
| Load a different save | Its own folder; the first city's folder is untouched |
| Edit a template file, update the mod | The edit survives; unedited files are updated |
| Uninstall each peer mod in turn | Its block is null or empty, one log line, no error dialog |
| Send a prompt with a wrong API key | The provider's error in the panel, and the next prompt works after fixing the key |
