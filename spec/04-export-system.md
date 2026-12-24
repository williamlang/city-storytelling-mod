# 04 — Export system

Covers `Systems/ExportSystem.cs` and `Systems/Requests/` (`NamingRequests.cs`, `ChirpRequests.cs`, `RequestFiles.cs`).

`ExportSystem` decides when a snapshot is taken, puts it together from the collectors, and manages the city folder it is written into. It also runs three things on its tick: the `clock.json` heartbeat, the request files the storyteller writes back through, and the deferred Carto export.

Related: [05](05-city-folder.md) for the folder helpers, [06](06-snapshot-schema.md) for the JSON contract, [07](07-snapshot-collectors.md) for the collectors, [08](08-snapshot-diff.md) for `SnapshotDiff`, `SnapshotRetention` and `IngameCalendar`, [09](09-peer-mod-bridges.md), [10](10-carto-export.md).

## Public API

```csharp
namespace CityStoryMod.Systems
{
    public partial class ExportSystem : GameSystemBase
    {
        public void RequestCartoExport(bool automatic);   // forwards to CartoExportRunner.Request
    }
}
```

Callers of `RequestCartoExport`:

| Caller | `automatic` |
|---|---|
| Refresh map button (`PromptUISystem`) | `false` |
| A `/new-city` or `/session-end` run started from the panel (`PromptUISystem`) | `true` |
| Opening the quickstart wizard with no processed map data (`PromptUISystem`) | `true` |
| First export of a new city, map auto-refresh (`ExportSystem` itself) | `true` |

`ExportSystem` calls these on other parts: `PromptUISystem.ClearChatHistory(string reason)`, `.NotifySaveLoadEdge()` and `.ShowAlert(string message)`; `ActiveEventsSystem.QueueResolveRun()`; `StorytellerDispatcher.Tick()`.

Everything here runs on the main thread.

## Creation (`OnCreate`)

### Entity queries

A query belongs to the system that creates it, so `ExportSystem` creates them all and hands them to the collectors through `CityContext` ([07](07-snapshot-collectors.md)). All components are read-only.

| `CityContext` field | All | Any | None |
|---|---|---|---|
| `Citizens` | `Game.Citizens.Citizen` | | |
| `Districts` | `Game.Areas.District` | | `Deleted`, `Temp` |
| `Buildings` | `Game.Buildings.Building` | | `Deleted`, `Temp`, `PrefabData` |
| `NamedBuildings` | `Building` | `Game.UI.CustomName`, `Game.City.CityServiceUpkeep`, `Game.Buildings.ExtractorProperty` | `Deleted`, `Temp`, `PrefabData` |
| `Schools` | `Game.Buildings.School`, `Building` | | `Deleted`, `Temp`, `PrefabData`, `Game.Objects.OutsideConnection` |
| `ServiceBuildings` | `Building`, `Game.City.CityServiceUpkeep` | | `Deleted`, `Temp`, `PrefabData`, `Game.Buildings.ServiceUpgrade`, `Game.Objects.OutsideConnection` |
| `CustomNamed` | `Game.UI.CustomName` | | `Deleted`, `Temp`, `PrefabData` |

`Deleted` is `Game.Common.Deleted`, `Temp` is `Game.Tools.Temp`, `PrefabData` is `Game.Prefabs.PrefabData`.

Why these filters:

- `NamedBuildings` takes service buildings and extractors as well as `CustomName`, because the game can leave `CustomName` off a new civic building for some time after it is finished.
- `Schools` and `ServiceBuildings` require `Building` and exclude `OutsideConnection`, because the game puts school components on the access points for out-of-city education, each with a "capacity" of around 10,000.
- `PrefabData` marks prefab templates, not placed objects.

### Systems and collaborators

Get with `World.GetOrCreateSystemManaged<T>()`: `Game.City.CityConfigurationSystem`, `Game.Simulation.CitySystem`, `Game.Simulation.TimeSystem`, `Game.UI.NameSystem`, `Game.Prefabs.PrefabSystem` and `PromptUISystem`.

Build the `CityContext`, then `ExportDiagnostics`, `PollutionCollector`, `LandValueCollector`, `CityStatisticsReader`, `MapMetadataReader`, `CityStatsReader`, `BuildingCollector`, `NamedEntityCollector`, `CitizenCollector`, `ServiceCollector`, `NamingRequests` and `CartoExportRunner`. Each resolves what it needs from the game in its constructor. If that fails it logs, and its snapshot block is null; the export still works.

Set the export and map-refresh timers to the current UTC time.

## Tick (`OnUpdate`)

In this order:

1. **Finish storyteller runs.** `Mod.Storyteller?.Tick()`. Every tick, in game or not.
2. **Stop if `Mod.Settings` is null.**
3. **Which city is this?** `Mod.City.Tick(ready)` ([05](05-city-folder.md#loadedcity)), where `ready` means `GameManager.instance.gameMode == GameMode.Game` and `CitySystem.City != Entity.Null`. The answer is `NoCity`, `JustLoaded` or `Running`.
4. **Run or drop a queued Carto export.** `CartoExportRunner.DrainPending()` when `Running`, otherwise `CancelPending()`: Carto exports whatever city is in the ECS, so a request must not outlive the city it was made for. A request queued on one tick runs on the next, which gives the panel a frame to show its "exporting" state before Carto blocks the main thread.
5. **In-game gate.** On `NoCity`, set both timers to now and return. Reading ECS state in the main menu, during a load or in the editor can crash the game. Holding the timers makes the first interval export come a full interval after loading.
6. **Save-load edge.** `JustLoaded`: the first tick of a loaded save or a new city. `Mod.LastExportedCityDir` is null from here until an export succeeds. On the edge:
   - `ClearChatHistory("save-load edge")`: the conversation was about a different city or state.
   - `NotifySaveLoadEdge()`: brings back the quickstart prompt for an unfounded city.
   - Reset the diff baseline, so the first snapshot after a load has no `diff`.
7. **Export if triggered.** Any of these triggers one export. The label is the first that applies, in this order:

   | Label | Condition |
   |---|---|
   | `save-load` | The save-load edge. After a failed first export the next one, whatever triggers it, still carries this label (`LastExportedCityDir` is null), so the session stub and a new city's first map aren't skipped |
   | `hotkey` | `Input.GetKeyDown(KeyCode.E)` with either Ctrl and either Shift held |
   | `interval` | `IntervalMinutes > 0` and at least that many minutes since the last export |

   Set the export timer to now, call `Export(label)`, and write `clock.json` straight away so it names the new snapshot. An exception anywhere in this step is caught and logged as an error `Export failed.`, followed by an info line with the trigger, when the next attempt is due and which city folder is in use. The timer is set first so that a failed export uses up the interval like a successful one: every failure is an error dialog, and retrying each tick would bury the player in them.
8. **Heartbeat.** When 10 seconds have passed since the last heartbeat: write `clock.json`, process naming requests, process chirp requests. This comes after the export so that on a save-load tick `LastExportedCityDir` already points at the new city. If that export failed it is null, and all three do nothing.
9. **Map auto-refresh.** When `MapRefreshEnabled`, `MapRefreshMinutes > 0` and that many minutes have passed since the last refresh: set the timer to now, then `RequestCartoExport(automatic: true)`. The timer advances even if the request is ignored.

All timers use wall-clock UTC, so they run while the game is paused. The hotkey is Ctrl+Shift+E because F12 is the game's screenshot key.

### Noticing a load

Override two hooks of `GameSystemBase`, which the game calls before and after it replaces the world, for the main menu as well:

- `OnGamePreload`: `Mod.City.LoadStarted()`. The old city is still in the ECS, but `CityConfigurationSystem.cityName` is already the new one's, so an export now would put the old city under the new name.
- `OnGameLoaded`: `Mod.City.LoadFinished()`. The new city has been read.

The in-game gate alone is not enough. Loading a save from the pause menu, or with quickload, never leaves `GameMode.Game`, and the old City entity is replaced by the new one within one tick, so the gate passes throughout. `GameManager.onGameSaveLoad` is no help: it is raised when saving, not when loading.

## Export sequence

`Export(string triggeredBy)`. The order matters where noted.

1. One-time diagnostics: `ExportDiagnostics.RunOnce()` and `MapMetadataReader.LogOnce()`. Logging only.
2. Build the snapshot (next section).
3. Work out the folder: `<EnvPath.kUserDataPath>\ModsData\CityStoryMod\<slug>`, where the slug is `TextUtils.Slugify(cityName)`, or `_unnamed` when that is null. One city is one folder, whichever save file it came from.
4. Handle an in-game rename (below).
5. Latch `isNewCity`: true when `<dir>\carto\processed` does not exist. After the rename step, so a renamed city still counts as known. Tests `processed` and not `carto`, because Carto creates `carto` before doing any work and an export that died would otherwise look finished.
6. Create the folder and sync the template into it (below).
7. If the trigger is `save-load` and `AutoSessionStartOnSaveLoad` is on: `SessionStub.EnsureOpen(dir, DateTime.Now, warn)`. Uses local time, because the date is the player's.
8. Write `snapshots\<snapshot id>.json`, creating `snapshots` if needed.
9. Only after the write succeeds: `SnapshotDiff.SetBaseline(facts)`, and remember that file as the latest snapshot for this folder. The next `diff` names its baseline by id, so that snapshot has to exist. After a failed write the old baseline stays, and the next diff covers the lost export's changes too.
10. `SnapshotRetention.Prune(snapshotsDir, SnapshotRetention.DefaultRetentionDays, DateTime.UtcNow, warn)`: deletes snapshots older than 7 days.
11. `Mod.City.Exported(dir)`, which sets `Mod.LastExportedCityDir`.
12. If the trigger is `save-load`, `isNewCity` is true and `CartoBridge.IsAvailable`: `RequestCartoExport(automatic: true)`. The founding prompt needs spatial data. After step 11, because the request uses `LastExportedCityDir`.
13. `ActiveEventsSystem.QueueResolveRun()`, if that system exists. It decides for itself whether to run.

Regular exports never trigger Carto: it is synchronous, bound to the main thread, and slower the bigger the city.

### Building the snapshot

The schema version constant is `"0.13"`. Values are collected first and then serialized as one object with `Formatting.Indented`. Top-level keys, in order:

| Key | Source |
|---|---|
| `schema_version` | `"0.13"` |
| `mod_version` | Version of the mod assembly |
| `snapshot_id` | `snapshot-<unix seconds, UTC>` |
| `session_id`, `session_started_at_utc` | `Mod.SessionId`, `Mod.SessionStartedAtUtc` |
| `captured_at_utc` | Now |
| `captured_at_ingame` | In-game date, `yyyy-MM-dd` |
| `mods` | `{ loaded: LoadedModsCollector.Collect() }` |
| `politics` | `ElectionsBridge.TryRead(EntityManager, e => names.GetRenderedLabelName(e), log)?.Block` |
| `map` | `MapMetadataReader.Read()` |
| `city` | See below |
| `pollution` | `PollutionCollector.Collect(districts)` |
| `land_value` | `LandValueCollector.Collect(districts)` |
| `crime` | `CitizenCollector.CollectCrimeByDistrict(districts)` |
| `tourists` | `CitizenCollector.CollectTourists(districts)` |
| `outside_connections`, `water_sources` | `NamedEntityCollector.Collect()` |
| `citizens_sample` | `CitizenCollector.CollectCitizensSample(districts, seed)`, seed = current unix seconds as `int` |
| `district_zones` | `BuildingCollector.CollectDistrictZones(districts)` |
| `demographics` | `CitizenCollector.CollectDemographics()` |
| `diff` | `SnapshotDiff.CompareToBaseline(facts)` |
| `trade` | `InfoLoomBridge.TryRead(World, log)?.Trade`, or `{ imports: [], exports: [] }` |
| `labor` | The same reading's `Labor`, or null |
| `services` | `{ education: ServiceCollector.CollectEducation(districts), civic_buildings: ServiceCollector.CollectCivicBuildings(districts) }` |

UTC timestamps use `yyyy-MM-ddTHH:mm:ssZ`. Format every date and number that goes into a file or a file name with `CultureInfo.InvariantCulture`, here and in `clock.json` and the results files: under a culture with another calendar the agent would read a different year. `districts` is one `CityContext.BuildDistrictIndex()` per export.

`city`, in order: `name` (`CityConfigurationSystem.cityName`, null when empty), `population_hud`, `population_with_move_in`, `citizens_total` (entity count of the `Citizens` query), `money`, `happiness`, `health`, `tourists_current`, `tourists_average`, `attractiveness`, `danger_level`, `milestone_level`, `xp` (all from `CityStatsReader.Read()`), `zones` (`BuildingCollector.CollectZoneCounts()`), `churn`, `social`, `budget` (`CityStatisticsReader.ReadChurnStats()`, `.ReadSocialStats()`, `.ReadBudgetStats()`).

`facts` is a `SnapshotFacts` holding the snapshot id, in-game date, zone counts, district zones, named buildings, all buildings, outside-connection and water-source references, and the politics summary (`default` when Elections isn't there).

The in-game date is `IngameCalendar.ToDate(timeSystem.year, timeSystem.normalizedDate, timeSystem.normalizedTime)`, not `TimeSystem.GetCurrentDateTime()`, which does not match the date on the game's HUD.

### City rename

A folder is named after its city, so renaming the city in game would strand its content. Call `Mod.City.FollowRename(dir, cityName)` ([05](05-city-folder.md#loadedcity)) and act on the outcome. A rename is only ever inferred between two exports of the same loaded game: a different folder after a load is a different city, and moving it would destroy that city's story.

| Outcome | Action |
|---|---|
| `NotARename` | Nothing |
| `Migrated` | `ClearChatHistory("city renamed to '<name>'")` |
| `MoveFailed` | Log an error and `ShowAlert` (first text below) |
| `TargetExists` | Log a warning and `ShowAlert` (second text below) |

The export then goes on into the new folder in every case. Alert texts:

```
Could not migrate '<previous folder name>' to '<slug>' after rename: <exception message>. Previous content remains in the old folder; new exports will land in the new one.
```
```
City renamed to '<name>', but a folder for that name already exists. Previous content stays at '<previous folder name>/'; new exports will land in '<slug>/'. Merge or delete one of the folders manually to consolidate.
```

### Template sync

Read every embedded resource of the mod assembly whose name starts with `template/` (ordinal), strip that prefix, and pass the paths and raw bytes to `TemplateScaffolder.Sync(dir, files)`. This happens on every export. Log a line only when files were added or updated, or some are divergent. Pass the paths on exactly as the resources name them, including any backslashes ([02](02-build-and-packaging.md#embedded-template)).

## `clock.json`

Written to the city folder root on each heartbeat and after each export. Skipped while `LastExportedCityDir` is null.

```json
{
  "in_world_date": "2027-07-05",
  "in_world_datetime": "2027-07-05T02:02:21",
  "updated_at_utc": "2026-06-15T04:40:06Z",
  "latest_snapshot": "snapshots/snapshot-1779300000.json",
  "open_session": "sessions/S07-2026-06-15-open.md",
  "bootstrapped": true
}
```

| Field | Value |
|---|---|
| `in_world_date`, `in_world_datetime` | The live in-game date and time |
| `updated_at_utc` | When this file was written |
| `latest_snapshot` | The file step 9 remembered, if it belongs to this folder (case-insensitive compare); otherwise `CityPointers.ResolveLatestSnapshot(dir)`. Null when there is none |
| `open_session` | `CityPointers.ResolveOpenSession(dir)`. Null when no session is open |
| `bootstrapped` | `CityPointers.ResolveBootstrapped(dir)` |

Indented JSON. A failed write logs a warning and waits for the next heartbeat.

Why it exists:

- An in-game day passes in seconds, so event deadlines checked against a snapshot minutes old would be wrong.
- The three pointers save the agent the directory listings it would otherwise start every run with. Remembering the snapshot name avoids listing up to about 2,000 files every ten seconds.
- It sits in the folder root because the panel's file watcher only reacts to the story subfolders; a rewrite every ten seconds there would trigger constant rescans.

## Request files

The storyteller cannot call the game, so it leaves a JSON file in the city folder and the mod acts on it. Both channels run on the heartbeat, from `Mod.LastExportedCityDir`, and follow the same rules:

- No request file: do nothing.
- Can't be read or parsed as the expected array: log a warning and rename it to `<channel>-requests.invalid.json`, replacing any earlier one.
- Parses to `null` or an empty array: delete it, write no results.
- Otherwise handle every entry, write the results file (indented, replacing the last one), then delete the request file. Failing to write results is only a warning.

Every request file is consumed one way or another, so a bad one is not re-read every ten seconds. Extra keys are ignored. Deleting and renaming swallow errors:

```csharp
static class RequestFiles
{
    public static void TryDeleteFile(string path);
    public static void TrySetAside(string path, string cityDir, string destFileName);
}
```

### Naming: `naming-requests.json` → `naming-results.json`

`sealed class NamingRequests`, constructed with the `CityContext`, method `void Process()`.

```json
[ { "id": "12345-1", "name": "Inger Brevik Elementary" } ]
```

`id` is a `services.civic_buildings[].id` from a snapshot: `<entity index>-<entity version>`. A blank or missing `name` removes the custom name.

Build a map from id to entity over the current `ServiceBuildings` query, then for each entry:

| Case | Result entry |
|---|---|
| Entry is null or has no `id` | `{ "id": …, "status": "skipped", "reason": "missing id" }` |
| Id not in the map | `{ "id": …, "status": "skipped", "reason": "no live civic building with this id (stale or wrong id)" }` |
| Name set | `{ "id": …, "name": "<trimmed name>", "status": "applied" }` |
| Name cleared | `{ "id": …, "name": null, "status": "cleared" }` |
| `SetCustomName` threw | `{ "id": …, "status": "error", "reason": "<exception message>" }` |

Apply with `NameSystem.SetCustomName(entity, name)`, passing null to clear. It is the call the game's own rename box makes, and the name is saved with the city. Looking ids up in the live query means only real civic buildings can be renamed, and ids from before a save and reload (entity ids change) simply don't match.

```json
{ "processed_at_utc": "2026-06-15T04:40:06Z", "total": 1, "applied": 1, "results": [ … ] }
```

`applied` counts both `applied` and `cleared`.

### Chirps: `chirp-requests.json` → `chirp-results.json`

`static class ChirpRequests`, method `static void Process()`.

```json
[ { "text": "Council votes on the stadium tonight.", "department": "…", "sender_name": "Mara Lindqvist", "event": "stadium-vote" } ]
```

`text` is the message; `department` picks the icon (blank for the default); `sender_name` is the visible sender; `event` is the slug of the event file it came from, and is only copied to the results.

For each entry, the first case that applies:

| Case | Result entry |
|---|---|
| Entry is null or `text` is blank | `{ "event": …, "status": "skipped", "reason": "missing chirp text" }` |
| Position in the array is 6 or more (zero-based) | `{ "event": …, "status": "skipped", "reason": "per-drain cap (6) reached" }` |
| `CustomChirpsBridge.IsAvailable` is false | `{ "event": …, "status": "skipped", "reason": "Custom Chirps not installed" }` |
| `CustomChirpsBridge.PostChirp(text, department, sender_name, out usedDepartment, out error)` succeeded | `{ "event": …, "status": "posted", "department": "<department used>", "sender": "<sender_name>" }` |
| It failed | `{ "event": …, "status": "error", "reason": "<error>" }` |

The cap is by position, so a blank entry among the first six uses up a slot. Entries over the cap are dropped, not kept for later.

```json
{ "processed_at_utc": "2026-06-15T04:40:06Z", "custom_chirps_available": true, "total": 1, "posted": 1, "results": [ … ] }
```

## Known issues

- **Unnamed cities share a folder.** Every city without a name, or whose name has no letters or digits, exports to `_unnamed`.
