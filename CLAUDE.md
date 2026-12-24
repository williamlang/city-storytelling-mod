# Ghostwriter (Cities: Skylines 2 — narrative mod, codename CityStoryMod)

A CS2 mod that turns a playthrough into a living narrative. It exports rich ECS state from the game and ships a per-city Claude-driven storytelling system inside the same repo. Both halves run together: the mod is the sensor *and* the workspace.

**On naming:** the user-facing display name is **Ghostwriter**. The technical identity (namespace, DLL, `ModsData/CityStoryMod/`) stays `CityStoryMod` — renaming those would break existing player data. So in code you'll see `CityStoryMod.*` everywhere; in the in-game UI, manifest, and any string a player reads, it's "Ghostwriter."

## How this fits together

Two halves, one repo:

- **Mod code** (repo root) — C# / Unity DOTS. Reads game state, writes JSON snapshots, scaffolds the per-city storytelling workspace, and runs tool-using LLM agents against it (Anthropic, OpenAI, Gemini or Ollama over HTTP, or the Claude Code CLI as a subprocess).
- **Storytelling template** (`template/`) — CLAUDE.md, `.claude/commands/`, canon templates, conventions. The mod copies this tree into each new city's data folder.

Data flow:

```
[CS2 playthrough]
      │  (ExportSystem queries ECS;
      │   CartoBridge calls peer mod for spatial data;
      │   ElectionsBridge / InfoLoomBridge read peer-mod state when installed)
      ▼
[ModsData/CityStoryMod/<city-slug>/]
   ├── snapshots/      ← snapshot-<ts>.json — city stats, per-district signals,
   │                     citizen sample, demographics, diff, and a `map.*`
   │                     block (name, theme, latitude, climate)
   ├── carto/          ← spatial geography, refreshed on demand
   │   ├── GeoJSON/    ← raw Carto output (districts, buildings, roads, map tiles)
   │   ├── GeoTIFF/    ← raw rasters (Elevation.tif, Depth.tif)
   │   └── processed/  ← storyteller-facing markdown chunks (what the agent reads)
   │       ├── index.md
   │       ├── elevation.md  ← terrain reading + stdev/relief/quadrants
   │       ├── water.md      ← water reading + coastline length + complexity
   │       ├── roads.md
   │       ├── roads.svg     ← diagram of roads.md, for the player
   │       ├── map.png       ← combined topographic image (terrain, water, roads, zoning, services)
   │       └── districts/<slug>.md
   ├── canon/          ← founding facts, premise (agent infers from spatial data)
   ├── characters/     ← people the agent has invented or the player named
   ├── companies/      ← businesses, employers
   ├── places/         ← neighborhoods, landmarks
   ├── factions/       ← teams, parties, unions
   ├── events/         ← in-world timeline
   ├── sessions/       ← real-world playthrough log (the "pid")
   ├── stories/        ← longer narrative pieces
   ├── secrets/        ← hidden facts driving the story
   ├── .claude/commands/ ← slash commands, scaffolded from template/
   ├── CLAUDE.md       ← scaffolded from template/, drives the agent
   ├── mod-effects.md  ← scaffolded; registry of how known mods change gameplay
   ├── settings.json   ← per-city config, written by /new-city (`bootstrapped`,
   │                     `integrations[]`, story preferences)
   ├── clock.json      ← mod heartbeat: in-world date + latest_snapshot /
   │                     open_session pointers
   ├── naming-requests.json / naming-results.json ← agent → mod civic-building
   │                     renames, and the mod's reply
   ├── chirp-requests.json / chirp-results.json   ← agent → mod Chirper posts
   │                     (Custom Chirps peer mod), and the mod's reply
   └── .template-manifest.json ← hashes of scaffolded files, for template sync
```

The story flows player → city; the mod flows city → story. Together they close the loop.

Also in the repo: [`spec/`](spec/README.md), a rebuild specification of the whole mod; `site/`, the project website (deployed to GitHub Pages); and `tools/`, developer scripts.

**A code change updates its spec file in the same commit** ([`spec/01-overview.md`](spec/01-overview.md) maps source files to spec files). Each spec file ends in `## Known issues`, which is the bug list.

## Stack

- **Language:** C#
- **Runtime (inside CS2):** Unity 2022.3.62f2 with Mono (the toolchain reports it in `CSII_UNITYVERSION`). Target framework is set by `Mod.props` from the Paradox toolchain — **do not override it** in csproj.
- **Build SDK:** .NET 8 or 9 SDK works. The CS2 toolchain's own setup screen explicitly accepted .NET 9.0.311 on this machine, despite older Paradox docs saying .NET 8. Trust whatever the toolchain installer says when it checks prerequisites.
- **IDE:** Visual Studio 2022 Community (free) is the documented path (and gets a "CS2 Mod" project template). Rider also works. **VS Code + `dotnet build` from the CLI is also fine** — there's no IDE-only step, you just have to hand-author the csproj from a reference like Carto.
- **ECS:** Unity DOTS — Entities, Burst, Collections, Mathematics packages.

## Toolchain setup (Windows-only)

The CS2 Modding Toolchain is the foundation. It's installed from **inside CS2**:

1. Launch CS2 → **Options → Modding → enable modding tools.** Big download (Unity Editor 2022.3.x, SDKs, MSBuild integration, Mod.props/targets). Takes a while.
2. **The installer asks you to accept a Unity Personal license** mid-flow — it's bundling the Unity Editor. Click through that and it continues.
3. After install, **open a fresh PowerShell window** (existing shells won't see the new env var). `$env:CSII_TOOLPATH` should print a path like `C:\Users\<you>\AppData\LocalLow\Colossal Order\Cities Skylines II\.cache\Modding`. That folder contains `Mod.props` and `Mod.targets`, which every CS2 mod imports.
4. Visual Studio gets a new project template: **File → New → CS2 Mod**. (Skip this if using VS Code/CLI.)

Build output is auto-copied to (note: **`LocalLow`**, not `Local` — the wiki and many tutorials get this wrong):
```
%LOCALAPPDATA%\..\LocalLow\Colossal Order\Cities Skylines II\Mods\<ModName>\<ModName>.dll
```

Logs land at:
```
%LOCALAPPDATA%\..\LocalLow\Colossal Order\Cities Skylines II\Logs\<ModName>.log
```

## Reference mods to study before writing code

| Repo | Why |
|---|---|
| [taipei-native/Carto](https://github.com/taipei-native/Carto) | **Closest analog.** Exports spatial data (buildings, districts, zones, roads) to GeoJSON/Shapefile/GeoTIFF. Study its `Carto.csproj`, `Mod.cs`, and `Systems/`. |
| [Infixo/CS2-InfoLoom](https://github.com/Infixo/CS2-InfoLoom) | Demographics / population extraction — overlaps heavily with what we want. The maintained fork ([bruceyboy24804/InfoLoom](https://github.com/bruceyboy24804/InfoLoom), assembly `InfoLoomTwo`) is also read at runtime by `InfoLoomBridge`. |
| [krzychu124/SceneExplorer](https://github.com/krzychu124/SceneExplorer) | Runtime ECS browser. Useful for *discovering* what components exist on a given entity before writing queries. |
| VehicleCounter ([Thunderstore source](https://thunderstore.io/c/cities-skylines-ii/p/CaptainOfCoit/VehicleCounter/source/)) | Minimal "hello world" — one EntityQuery, no UI. Read first if just starting. |
| [River-Mochi/CS2-Templates](https://github.com/River-Mochi/CS2-Templates) | Maintained starter template with QuickStart.md. Useful for project layout and the standard Options UI pattern. |

## What we want to export (data targets, rough priority)

1. **Demographics** — population, age distribution, education, wealth tiers, happiness, immigration/emigration. *Shipped in part:* `demographics` (flag counts, average wellbeing/health, employed), `city.churn` (births, deaths, move-ins, move-aways by reason), and `labor` (workforce by education level + age bands, InfoLoom only). Wealth tiers are not exported.
2. **Districts** — name, area, density, dominant zone type, growth trend. *Shipped:* geometry and area in the Carto chunks; per-district zone counts, pollution, land value, crime and tourists in the snapshot.
3. **Companies** — name, sector, headcount, profitability, imports/exports. *Not shipped as a roster:* employers only appear as workplace names on sampled citizens and as named buildings.
4. **Citizens (sampled)** — named individuals with jobs, homes, families. CS2 already simulates a "Lifepath" for Chirper; tap that for character seed material. *Shipped:* `citizens_sample` (up to 30 residents); wealth tier, families and Lifepath are not in it.
5. **Trade flows** — per-resource imports/exports, partner ratios. *Shipped via InfoLoom:* per-resource imports/exports with daily amounts and buy/sell costs; empty without InfoLoom. No partner ratios.
6. **Service coverage** — gaps in police, fire, healthcare, education (where political pressure originates). *Shipped in part:* `services.education` (enrollment vs. capacity). Coverage gaps are not exported.
7. **Recent construction** — new buildings since last snapshot, especially services/landmarks. *Shipped:* `diff.building_churn` (per-district construction + demolition counts) and `diff.named_buildings`.

The ghostwriter agent (running inside each city folder via `StorytellerDispatcher`) consumes these and synthesizes characters, companies, events, and stories into the same folder.

## How to read game state (high-level)

CS2 uses Unity DOTS / ECS. Standard pattern:

1. Subclass `Game.GameSystemBase`.
2. In `OnCreate`, build an `EntityQuery` using `GetEntityQuery(ComponentType.ReadOnly<Whatever>(), ...)`.
3. In `OnUpdate`, either call `query.CalculateEntityCount()` for a count, or `query.ToComponentDataArray<T>(Allocator.Temp)` to get a NativeArray and iterate.
4. **Register the system in `IMod.OnLoad`** via `updateSystem.UpdateBefore<YourSystem>(SystemUpdatePhase.UIUpdate)` (or another phase). Use `UpdateBefore` rather than `UpdateAt` — `UpdateAt` exists but did not reliably cause OnUpdate to tick in testing.
5. **Throttle.** Don't query every frame. Three options: gate on wall-clock elapsed (works under pause), on an in-game-day boundary (won't tick while paused), or behind a hotkey. We use wall-clock + hotkey.

Key game namespaces:

- `Game.Citizens` — citizens, lifepath, jobs
- `Game.Companies` — businesses, employment, production
- `Game.Areas` — districts, zoning
- `Game.Buildings` — all structures
- `Game.Economy` — production, trade resources
- `Game.Common.TimeData` — sim time, useful for cadence

**The wiki is incomplete.** Plan to decompile `Game.dll` (in `<CS2 install>\Cities2_Data\Managed\`) with ILSpy to find exact component names and shapes. Every serious CS2 modder does this.

## Output format

Two surfaces, both file-based, plus a few small side-channel files. The agent's working directory is the city folder; the mod and the agent communicate purely through files there.

### Surface 1 — JSON snapshots

`snapshots/snapshot-<unix-ts>.json`, one per export. Full state (not deltas — the agent diffs successive files). Schema contract lives in [`docs/snapshot-schema.md`](docs/snapshot-schema.md); currently **v0.13** (`SchemaVersion` in `Systems/ExportSystem.cs`). The summary below is orientation only — the schema doc is the contract. Carries:

- **`map.*`** — world identity: `name`, `theme`, `latitude`, `longitude`, `temperature_min_c`/`max_c`, `cloudiness`, `precipitation`, `ground_water_availability`, `surface_water_availability`. Pulled reflectively from `Game.UI.MapMetadataSystem`. Drives the storyteller's founding-prompt sense of climate and region.
- **`city.*`** — name, three population figures (`population_hud`, `population_with_move_in`, `citizens_total`), money, happiness, health, tourists, attractiveness, danger, milestone, XP, zone counts by type. Also `churn` (births/deaths/move-ins/move-aways, plus `moved_away_by_reason`), `social` (homeless/unemployed/crime) and `budget` (daily income and expenses, each broken down by source; money, not tax rates).
- **`pollution`, `land_value`, `crime`, `tourists`** — per-district + city-wide signals. Pollution is air/ground/noise with a residential split and located noise hotspots/sources; crime is active resident criminals by home district; tourists is visitor counts by the district they are in.
- **`citizens_sample`** — `{ sampled, eligible_total, followed_count, citizens[] }`; the list is every `Followed` citizen plus a timestamp-seeded random fill up to 30. Name, age band, education, gender, happiness, home district, workplace, school, followed/criminal flags. No wealth tier yet.
- **`services`** — `education` (per-school enrollment vs. capacity + city rollup by tier) and `civic_buildings` (the namable city-service roster that backs `naming-requests.json`).
- **`outside_connections[]`, `water_sources[]`** — named entities Carto doesn't surface.
- **`district_zones`** — per-district building-type counts (subdivision-growth signal).
- **`demographics`** — city-wide citizen flag counts, average wellbeing/health, employed count.
- **`mods.loaded[]`** — enabled code mods, which the storyteller cross-references against the scaffolded `mod-effects.md`.
- **Peer-mod blocks** — `politics` (Elections mod; `null` when absent), `trade` (InfoLoom; empty arrays when absent) and `labor` (InfoLoom; `null` when absent). The storyteller only acts on them when the matching id is in the city's `settings.json` `integrations[]` (see "Peer-mod integration gate" in `template/CLAUDE.md`).
- **`diff`** — change-since-last-snapshot block: zone deltas, district zone deltas, per-district `building_churn` (construction + demolition), named-building churn (added/removed/renamed), outside-connection and water-source diffs, `politics` transitions, in-game days elapsed. Computed from in-memory state; `null` on the first snapshot after a save load, because the baseline is reset on that edge.

### Surface 2 — Carto spatial chunks

`carto/processed/` markdown produced by `CartoProcessor` from Carto's raw GeoJSON + GeoTIFF output. The agent reads these chunks, not the raw files:

- **`index.md`** — city spatial index. Map footprint (size in km), districts table, adjacency graph, road network summary, terrain + water teaser lines, named-buildings + decoration list (deduped with `× N` counts).
- **`elevation.md`** — terrain reading driven by stdev/relief: *Mostly flat / Gently rolling / Hilly / Rugged*, with a "localized high point" suffix when an outlier peak sits on an otherwise flat map. Includes range, mean, stdev, highest/lowest quadrant.
- **`water.md`** — water reading driven by coverage + complexity + distribution: archipelago vs. river system vs. major lake vs. open sea, with a named dominant quadrant when one stands out. Includes coastline cells, approximate shoreline length (km), shoreline complexity index (~1 = round basin, > 2 = fragmented), and per-quadrant coastline distribution.
- **`roads.md`** — named roads/bridges with combined length and per-segment breakdown.
- **`roads.svg`** — road-network diagram of the same data, for the player; `roads.md` is what the agent trusts.
- **`districts/<slug>.md`** — per-district detail: centroid, bounding box, area, neighbors with compass directions, Carto's resident/employee counts, named buildings inside.
- **`map.png`** — one combined image of the same data: terrain in hypsometric tints, depth-shaded water, district outlines, roads, zoning fills inferred from building data, and color-coded service markers. Names are not drawn on it. Rendered by `CartoProcessor` with the in-repo `PngWriter` / `Raster`.

The raw `GeoJSON/` and `GeoTIFF/` files stay on disk as the source of truth, but the agent ignores them — the processed chunks are the contract.

### Side channels (not part of the snapshot schema)

Small files at the city root, all handled on the ~10 s clock heartbeat in `ExportSystem.OnUpdate`:

- **`clock.json`** — written by the mod: live in-world date plus `latest_snapshot`, `open_session` and `bootstrapped` (see Status).
- **`naming-requests.json` → `naming-results.json`** — the agent asks for civic buildings to be renamed (`{ id, name }` matching `services.civic_buildings[].id`); the mod applies each through `NameSystem.SetCustomName`, writes the results file and deletes the request.
- **`chirp-requests.json` → `chirp-results.json`** — the agent asks for in-game Chirper posts; the mod posts up to 6 per drain through `CustomChirpsBridge`, or reports them skipped when Custom Chirps isn't installed.

A request file that can't be parsed is renamed to `*.invalid.json` so it isn't re-read on every heartbeat.

### First-Carto-on-new-city auto-trigger

When `ExportSystem` detects a new city (no `<cityDir>/carto/processed/` directory yet) on a save-load edge, it auto-fires `RequestCartoExport` so the storyteller has spatial context the first time the player opens Claude Code against the dir. Without this the agent's first run would see only the snapshot's empty city stats. See `ExportSystem.Export` for the latch.

Every automatic Carto export (this one, the map auto-refresh interval, slash-command refreshes) goes through `Storyteller/CartoExportGuard.cs` first. Carto ships precompiled Burst code, and a build older than the current game can crash CS2 natively inside its export, so the guard holds automatic exports back when Carto's DLL predates `Game.dll` or when the last export with this Carto + game pairing never returned (marker in `ModsData/CityStoryMod/carto-guard.json`). The Refresh map button always runs, and one export that returns clears the pairing.

## Testing

CS2 mod code is glued to `Unity.Entities` and `Game.dll` types that aren't easily mockable, and there's no headless ECS world. So tests live in the `tests/CityStoryMod.Tests` project, which targets net48 and **does not reference Game.dll** — it covers only the pure-C# subset.

Test what we can without mocking Unity:
- String/text helpers (`TextUtils.Slugify`, frontmatter parsing)
- Executable lookup (`PathUtils.FindExecutable`, which backs `ClaudeCliRunner.ResolveClaudeExe`, against temp PATH directories)
- The agent-loop pieces that need no game types: `ToolExecutor` (file tools and the city-dir path guard), `ToolTurn` (cut-off tool calls), `Conversation` resume rules through a fake subclass, `HttpRetry` with a scripted handler, `ResponseParsing` (stop reasons and usage of provider responses), `CommandPrompt`
- Run control and the CLI path: `RunSlot`, `SessionSlot`, `RunError`, `ClaudeStream`, `ClaudeChat`, and `ChildProcess` with a stand-in `.cmd`
- `ActiveEventsCadence`, `OpenEvents`, `ChatEpoch`, `CitySettings`, and the collectors' game-free parts (`BudgetBlock`, `DemographicsTally`, `TradePrice`)
- Snapshot logic that doesn't touch the ECS (`Snapshot/SnapshotDiff`, retention, calendar, labels) — assert on the serialized JSON, since that is the contract the agent reads
- The Carto pipeline: `CartoProcessor`, `GeoTiffReader`, `PngWriter` / `Raster`, `MapCoords`, `CartoExportGuard`
- City-folder logic: `TemplateScaffolder`, `LoadedCity`, `SessionStub`, `CityRename`, `CityPointers`, `QuickstartConfig`

The per-provider `Conversation` subclasses (request bodies, HTTP) are not linked into the test project and have no tests.

Don't try to test Unity-coupled code (`ExportSystem.Export`, anything `EntityManager`-bound, save-load detection, ECS query construction) — the mock infrastructure is more code than the SUT and breaks on every CS2 patch. In-game verification (edit → quit CS2 → build → relaunch → load save) carries that load.

If a useful helper sits inside a `GameSystemBase` subclass, extract it to its own file (e.g. `TextUtils.cs`) so the test project can `<Compile Link>` it without dragging Unity in. Run tests with `dotnet test` in `tests/CityStoryMod.Tests/`.

The React panel has its own vitest suite (`npm test` in `UI/`) and a browser harness with mocked CS2 bindings (`npm run dev:web`, sources in `UI/dev/`). The harness is Chromium, not the game's Cohtml runtime — see [`UI/coherent.md`](UI/coherent.md) for where the two differ.

## Status

Working end-to-end. Schema **v0.13**. Mod and agent together produce a city's founding context on the first export of a fresh save, and the agent runs from inside the game through the Ghostwriter panel.

What's wired up:
- Project structure: `CityStoryMod.csproj`, `Mod.cs` (IMod), `Settings.cs`, `Properties/PublishConfiguration.xml`, `Systems/ExportSystem.cs`. Builds via the Paradox toolchain; auto-deploys to the local Mods folder.
- **Export pipeline layout.** `Systems/ExportSystem.cs` owns only the *when* (triggers, gates, clock heartbeat) and the snapshot assembly + city-folder handling. Each snapshot block is read by a collector in `Systems/Collectors/` (they share ECS access through `CityContext`; `DistrictIndex` resolves a building's district name once per export). The storyteller's write-back channels (`naming-requests.json`, `chirp-requests.json`) live in `Systems/Requests/`, and the deferred Carto run in `Systems/CartoExportRunner.cs`. Everything that needs no game types is pure C# and unit-tested: `Snapshot/` (the `diff` block, retention, in-game calendar, label mappings), `SessionStub.cs`, `CityRename.cs`. New snapshot fields go in a collector; new comparison logic goes in `Snapshot/SnapshotDiff.cs` with a test.
- Mod registers a Settings sidebar entry in CS2 Options with localized labels (en-US). Settings: `IntervalMinutes` (0 turns the interval trigger off), `MapRefreshEnabled` + `MapRefreshMinutes`, `AutoSessionStartOnSaveLoad`, `ActiveEventsIntervalMinutes`, `Provider`, `ApiKey` (masked behind `RevealApiKey`, which resets to off on every mod load), `Model`, `OllamaBaseUrl`, `OllamaContextTokens`, `ShowToolCalls`, and an Open story folder button. `ActiveEventsEnabled` is persisted with them but hidden from Options — its toggle is in the Ghostwriter panel.
- Four systems, all registered with `UpdateBefore<T>(SystemUpdatePhase.UIUpdate)` in `Mod.OnLoad` (so they tick under pause): `ExportSystem`, `PromptUISystem`, `ActiveEventsSystem`, `CameraNavSystem`. Three export triggers: **Ctrl+Shift+E** hotkey, wall-clock interval, and save-load edge (the first tick of a loaded save or new city, tracked by `LoadedCity.cs`).
- **Snapshot v0.13** — emits `map.*`, `city.*` (with `churn` / `social` / `budget`), `pollution`, `land_value`, `crime`, `tourists`, `citizens_sample`, `services`, `demographics`, `district_zones`, `outside_connections`, `water_sources`, `mods`, the peer-mod blocks `politics` / `trade` / `labor`, and a full `diff` block. See [`docs/snapshot-schema.md`](docs/snapshot-schema.md).
- **Template sync.** `template/` is embedded in the DLL as resources. `TemplateScaffolder.Sync` runs on every export and moves unmodified template files forward when the template changes; files the player edited are left alone. It tracks what it wrote in `<cityDir>/.template-manifest.json`.
- **Peer-mod bridges** in `Storyteller/`, all reflective with no compile-time reference, each disabling itself when its mod is missing or its API has drifted: `ElectionsBridge` (reads the Elections mod's `ElectionState` singleton into `politics`), `InfoLoomBridge` (reads InfoLoomTwo's trade, workforce and demographics systems into `trade` / `labor`, forcing a recalculation first because those systems only update while their panel is open), and `CustomChirpsBridge` (outbound: posts storyteller-written chirps to the in-game Chirper).
- **Carto peer-mod integration** via `Storyteller/CartoBridge.cs` (reflective, no compile-time dependency on Carto.dll). Requests `Area + Building + Network + Raster` systems → `District + Building + MapTile + Road` features, plus `Elevation + Depth` GeoTIFFs.
- **`CartoProcessor`** turns the raw GeoJSON + GeoTIFF output into storyteller-facing markdown chunks (see "Output format" above). Includes a minimal Int16 TIFF reader (`Storyteller/GeoTiffReader.cs`), stdev-based terrain classifier, coastline extractor with complexity ratio, and per-quadrant water/coast distribution analysis.
- **First-Carto-on-new-city auto-trigger.** New city detected via `!Directory.Exists("<dir>/carto/processed")` on the save-load edge → `RequestCartoExport()` queued before the agent ever opens the folder.
- **Founding flow on the agent side** — `template/.claude/commands/new-city.md` reads spatial data first (snapshot.map.* + carto/processed/*) as the primary anchor, and reads `carto/processed/map.png` (the mod-generated combined topographic image — a raster the agent can actually see, replacing the former multi-MB SVG that came back as XML text) as its secondary visual signal. No player-supplied screenshot needed. Premise inference in `template/CLAUDE.md` lists spatial signals as priority-2 inputs.
- **In-game storyteller runtime** (`Storyteller/`). `Settings.Provider` picks one of five paths. Four go through the mod's own loop: `AnthropicConversation`, `OpenAiConversation`, `GeminiConversation` and `OllamaConversation` each hold their provider's wire format behind the `Conversation` base, and `AgentLoop` drives them (city `CLAUDE.md` as system prompt, up to 50 hops) with the file tools in `ToolSchemas` / `ToolExecutor` — `read_file`, `write_file`, `edit_file`, `append_file`, `list_dir`, `glob`, all confined to the city dir, plus `wizard_done`. `HttpRetry` retries 408/409/429/5xx and connection failures. The fifth, `AnthropicCLI`, is `ClaudeCliRunner`: it spawns `claude -p --permission-mode acceptEdits --output-format stream-json --verbose` in the city dir with the prompt on stdin, and Claude Code runs its own tool loop. `StorytellerRun` routes between the two; `StorytellerDispatcher` allows one run at a time and drains completion onto the main thread.
- **Chat continuity.** A prompt typed into the panel continues the previous one (autonomous runs don't share that session): API providers park the `Conversation` on the dispatcher (keyed by provider, model and city dir, dropped above ~120k tokens of context; Ollama never resumes), and the CLI path passes `--resume <session id>` (`ClaudeChat`). Slash-command and autonomous runs always start cold. The panel's clear-chat control resets both, and the save-load edge and a city rename clear the chat.
- **Active events** (`Systems/ActiveEventsSystem.cs`, off by default). When enabled it fires `/story-driven` every `ActiveEventsIntervalMinutes` of wall clock, skipping while the sim is paused, the player has been idle for 5 minutes, or 3 events are already open (`type: election` events don't count); and it runs `/events-resolve` after each export when any event is still open.
- **Quickstart wizard.** On an un-bootstrapped city the panel offers a native founding form (`QuickstartWizard.tsx`). `QuickstartConfig` turns its answers into a `<<QUICKSTART_CONFIG>>` block appended to `/new-city`, so founding is a single run with no questions; the agent reports back through the `wizard_done` tool, and `settings.json`'s `bootstrapped: true` is the authoritative completion signal. Spec in [`docs/quickstart-wizard.md`](docs/quickstart-wizard.md).
- **Ghostwriter panel UI** (`Systems/PromptUISystem.cs` + `UI/src/mods/storyteller/`): chat with a slash-command menu, a canon browser kept live by a `FileSystemWatcher`, a file viewer, an open-events inbox, the Story Settings editor (writes the preference fields of `settings.json` directly, no model call), the Refresh map button, and the active-events toggle. Map coordinates in chat text are clickable and fly the camera there through `CameraNavSystem`. `/new-city` and `/session-end` also queue a Carto refresh when started from the panel.
- **`clock.json` heartbeat + instance pointers.** `ExportSystem.WriteClockFile` rewrites `<cityDir>/clock.json` every ~10 s with the live in-world date *and* the two paths the agent would otherwise glob for — `latest_snapshot`, `open_session` (null when none is open) — plus `bootstrapped`. Resolvers live in `Storyteller/CityPointers.cs` (pure C#, unit-tested); the template docs point every opener at them so a cold `claude -p` response costs ~2 batched round-trips instead of ~6 sequential ones. Not part of the snapshot schema — no version bump.

Known caveats / open questions:
- **Raw `Citizen` count ≠ HUD population.** The `Citizen` ECS component is broader: includes tourists, commuters, and transient/spawning entities. For a sensor mod this is more useful than the HUD number, but it surprises people who compare. The snapshot now carries both (`city.population_hud` and `city.citizens_total`), and `tourists` counts visitors separately; there is still no commuter breakdown.
- **Peer-mod blocks depend on other people's internals.** `politics`, `trade` and `labor` are read by name through reflection, so a rename in Elections or InfoLoom yields a missing value or a null block, not a crash — check the log when one goes quiet after a peer-mod update.
- **`city.budget` is money, not rates.** Tax income moves with the size of the tax base as well as the rate, so it can't be read as a tax rate.
- **Localization is en-US only** and lives in code (`Locale.cs`) rather than embedded JSON. Fine for one language; if we add more, switch to embedded `Locale/*.json` like Carto.
- **Carto's elevation TIFF doesn't render visibly in basic image viewers** (data sits in a narrow band of Int16 with no NoData mask, so naive viewers see all-black). Use QGIS/GIMP/IrfanView for visual inspection. Data is correct; only display is affected.
- **Carto exports map-generated default roads** alongside player-laid ones in `Network_Centerline.json`. Even t=0 cities show ~270+ road segments. The storyteller shouldn't treat every named road as player intent — highways especially are almost always map-generated.

## Next-up tasks

Trade flows and the workforce/age aggregates shipped in v0.12 through InfoLoom. Still open (items 2–4 match "Implementation order" in the schema doc):

1. **`companies[]` standalone array** — name, sector, headcount, district. Today only surfaced via renamed buildings; the storyteller can't see the full employer roster except through whichever citizens happen to roll into `citizens_sample`.
2. **Citizen wealth tier** — completes `citizens_sample`. Needs `CitizenHappinessParameterData` singleton + household `Resources` buffer join.
3. **InfoLoom per-district demographics + workplaces by sector** — the deferred half of the InfoLoom bridge; InfoLoom holds these on heavier `NativeList<Entity>` structures than the flat buffers `labor` reads today.
4. **Service coverage gaps** — depends on building service-area data; advanced. Drives the "where political pressure originates" storytelling.
5. **Classifier tuning as more maps surface** — the terrain and water classifiers are calibrated against Lakeland (boreal lake district), Archipelago (heavy archipelago), and Verdant Vale (mid-water valley). Edge cases (Sunbelt desert, alpine, dense coastal) will need threshold tweaks.

## Gotchas

- **The Unity version is the toolchain's choice** (2022.3.62f2 at present; `CSII_UNITYVERSION` says which). Don't install a different one by hand.
- **No hot-reload for mods.** Once CS2 (Mono) loads your DLL, Windows memory-maps it and holds an exclusive lock until the process exits. `dotnet build`'s post-deploy step will fail with `MSB3231: Access to the path '...' is denied` until you fully quit CS2. The dev loop is **edit → quit CS2 → `dotnet build` → relaunch → load save**. Quicksave (F5) before quitting and quickload (F9) after launching makes the cycle bearable.
- **`Settings.RegisterInOptionsUI()` is required for the mod to appear in the Options sidebar.** Without it, the mod loads and runs fine but is invisible in the UI. Easy to mistake for "the mod didn't load" — check `Logs/<ModName>.log` first.
- **`SystemUpdatePhase.GameSimulation` doesn't tick while the game is paused.** For input handling or wall-clock cadence, register your system at `SystemUpdatePhase.UIUpdate` instead — it keeps ticking under pause and is also the right phase for input-related work.
- **Use `updateSystem.UpdateBefore<T>(phase)` to schedule OnUpdate.** `updateSystem.UpdateAt<T>(phase)` exists but in testing did not cause `OnUpdate` to fire (system was created but never ticked). All known-working mods use `UpdateBefore`.
- **`UnityEngine.Input` (legacy) needs `UnityEngine.InputLegacyModule` referenced, not just `UnityEngine.CoreModule`.** Unity 2022+ split legacy input out of CoreModule.
- **F12 is reserved for CS2's screenshot.** Don't bind it. We use Ctrl+Shift+E for the export hotkey.
- **Don't query ECS on the main thread every frame.** Throttle to a wall-clock interval, in-game-day cadence, or behind a hotkey. `CalculateEntityCount` and `ToComponentDataArray` with `Allocator.Temp` are fine for occasional dumps, pathological per-frame.
- **Patches break mods.** Mods that hook internals (Harmony patches) break frequently. Mods that just query well-known components survive better. Favor the official "register your own system" pattern over patching.
- **Mod manifest matters.** The csproj plus `Properties\PublishConfiguration.xml` is what makes CS2 recognize the mod. The toolchain template handles this — don't fight it.
- **Author identity in commits.** If keeping the GitHub author out of history matters for sharing, set a per-repo override before the first commit: `git config user.name "..."` and `git config user.email "..."`.
- **Watching `gameMode` and the City entity misses some loads.** Loading a save from inside a running game (pause menu, quickload) never leaves `GameMode.Game`, and the City entity is replaced within one tick. `ExportSystem` therefore also overrides `OnGamePreload` / `OnGameLoaded` and hands all of it to `LoadedCity`. Until an export of the new load succeeds, `Mod.LastExportedCityDir` is null: the previous city's folder standing there would be taken for a rename and moved.
- **Trade flows aren't a single component.** In vanilla they're assembled from `Game.Economy` components + building connections. We don't assemble them ourselves — `trade` comes from InfoLoom's `TradeCostsSystem` through `InfoLoomBridge`, and is empty when InfoLoom isn't installed.

## Useful links

- [Cities Skylines Modding Discord](https://discord.gg/HTav7ARPs2) — the real community hub. Plug in here for tribal knowledge the wiki lacks.
- [CS2 Modding Wiki](https://cs2.paradoxwikis.com/Modding) — official, incomplete
- [Modding Toolchain page](https://cs2.paradoxwikis.com/Modding_Toolchain) — install steps
- [Dev Diary #3 (Code Modding)](https://www.paradoxinteractive.com/games/cities-skylines-ii/modding/dev-diary-3-code-modding) — official philosophy
- [ECS pattern guide](https://cs2.paradoxwikis.com/ECS_-_Entity_Component_System)
- [Common ECS Components](https://cs2.paradoxwikis.com/Common_ECS_Components) — WIP wiki page
- [ps1ke API reference (generated)](https://ps1ke.github.io/Cities-Skylines-2-Modding-Guide/) — class index for `Game.dll`
- [CitiesSkylinesModding GitHub org](https://github.com/CitiesSkylinesModding)

## How to use this file

When opening a fresh Claude Code session in this repo, point it at this file. It contains the orientation needed to pick up cold: stack, conventions, reference mods, gotchas, first tasks. The agent-side playbook for the storytelling content lives at [`template/CLAUDE.md`](template/CLAUDE.md) — that's what gets scaffolded into each city folder and drives the in-game agent.
