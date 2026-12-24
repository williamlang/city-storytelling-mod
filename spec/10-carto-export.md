# 10 — Carto export

Files: `Storyteller/CartoBridge.cs`, `Systems/CartoExportRunner.cs`, `Storyteller/CartoExportGuard.cs`.

Depends on: [03](03-lifecycle-settings-locale.md) (`Mod.Log`, `Mod.LastExportedCityDir`), [04](04-export-system.md) (who asks for an export), [16](16-panel-bridge.md) (`SetCartoExporting`, `CartoExportFinished`, `ShowAlert`). Its output feeds [11](11-carto-processor.md).

## Purpose

Carto is a separate Cities: Skylines II mod that exports map data to GeoJSON and GeoTIFF. Ghostwriter calls it in-process to write district, building, road and map-tile geometry plus elevation and water-depth rasters into the current city folder, then runs `CartoProcessor` over the result.

- There is no compile-time reference to Carto. Everything goes through reflection, so Ghostwriter loads and works without Carto, and survives Carto rebuilds.
- Carto's export is synchronous, main-thread only (it queries the ECS) and slow: about 3 s on an empty map, longer as the city grows. It therefore never runs on the snapshot cadence.
- Carto ships precompiled Burst code. A build older than the current game can crash the process natively, where no `try`/`catch` helps. The guard exists for that case.

```
request ──► CartoExportRunner.Request(automatic)        tick N: checks, queue, panel shows "exporting"
                      │
                      ▼
            CartoExportRunner.DrainPending()            tick N+1: blocks the main thread
              ├─ guard.MarkStarted()
              ├─ CartoBridge.TryExport(<cityDir>/carto)
              ├─ guard.MarkReturned()
              ├─ CartoProcessor.Process(<cityDir>/carto)
              └─ panel stops showing "exporting" and learns whether it worked
```

## Output location

The export directory is `<cityDir>/carto`. Carto writes straight into it; nothing is copied afterwards. With the options below it produces:

| File | Contents |
|---|---|
| `GeoJSON/Area_Boundary.json` | Districts and map tiles |
| `GeoJSON/Building_Boundary.json` | Building footprints |
| `GeoJSON/Network_Centerline.json` | Road centrelines |
| `GeoTIFF/Elevation.tif` | Terrain height, typically 4096×4096 |
| `GeoTIFF/Depth.tif` | Water depth, typically 2048×2048 |

Existing files are overwritten in place. The shapes are described in [11](11-carto-processor.md) and [12](12-raster-and-map-image.md).

`<cityDir>/carto/processed/` is created only by the processor, after it has parsed the GeoJSON. Its absence is how [04](04-export-system.md) recognises a city that still needs its first export, so a failed export is retried on the next save load.

## CartoBridge

```csharp
namespace CityStoryMod.Storyteller
public static class CartoBridge
{
    public static bool IsAvailable { get; }      // resolves on first access
    public static string Version { get; }        // assembly version, e.g. "1.0.18.0"; null when unavailable
    public static string AssemblyPath { get; }   // path of the loaded Carto.dll, or null

    public class Result
    {
        public bool Success;
        public string[] FilesWritten;            // never null when read from Carto
        public string ErrorMessage;
        public string ErrorType;                 // name of the Carto.IO.Error value, or null
    }

    // null when Carto is unavailable; otherwise a success or failure result. Never throws.
    public static Result TryExport(string outputDirectory, ILog log);
}
```

### Resolution

Runs once per game launch, on first access to any member, and caches the outcome either way. An exception during resolution is logged and leaves the bridge unavailable.

1. Take `GameManager.instance?.modManager`. If null, unavailable.
2. Enumerate it (items are `Game.Modding.ModManager.ModInfo`). Take the first whose `name` starts with `Carto` (ordinal). Its assembly is `mod.asset?.assembly`. If there is none, unavailable.
3. `AssemblyPath` is `mod.asset?.path` if that file exists, else `assembly.Location` if that file exists, else null.
4. Look up every type and member below. If a required one is missing, log one warning that names what is missing and says to update Carto via Paradox Mods, and stay unavailable.

Required types (`assembly.GetType(name)`):

`Carto.IO.Options`, `Carto.IO.ExportResult`, `Carto.IO.IO`, `Carto.IO.FileFormat`, `Carto.IO.Feature`, `Carto.IO.System`, `Carto.IO.VectorKind`, `Carto.IO.RasterKind`, `Carto.IO.Property`, `Carto.IO.Error`.

Required members:

| Member | Notes |
|---|---|
| `Carto.IO.IO.Export(Carto.IO.Options)` | public static, returns `ExportResult` |
| `ExportResult.Success`, `.FilesWritten`, `.ErrorMessage` | `bool`, `string[]`, `string` properties |
| `FileFormat`: `GeoJSON`, `GeoTIFF`, `Unknown` | |
| `System`: `Area`, `Building`, `Network`, `Raster` | flags |
| `Feature`: `District`, `Building`, `MapTile`, `Road` | flags |
| `VectorKind`: `Boundary`, `Centerline` | |
| `RasterKind`: `Elevation`, `Depth` | flags |
| `Property`: `Name`, `Object`, `Resident`, `Employee`, `Unlocked`, `Category`, `Zoning`, `Form`, `Length`, `Lane`, `Limit` | |

Enum values are resolved by name with `Enum.Parse`, never by number, so a Carto release that renumbers them does not matter. Flag combinations are built by OR-ing `Convert.ToInt64` of each value and converting back with `Enum.ToObject`.

Optional members, whose absence does not disable the bridge:

| Member | If missing |
|---|---|
| `ExportResult.ErrorType` | `Result.ErrorType` stays null |
| `Carto.Geodata.Coord`, `Carto.Geodata.Hemisphere`, the constructor `Coord(double, double, Hemisphere, int)`, `Hemisphere.North` | Log a warning; the source coordinate is not overridden and raster output will throw inside Carto |

### Options built for each export

Create a `Carto.IO.Options` with its parameterless constructor and set the properties below by name. If a property is missing, throw; `TryExport` turns that into a failed result. Leave everything else at Carto's default. The defaults that matter are UTM source and target projections, WGS84, Int16 GeoTIFF and minified JSON.

| Property | Value |
|---|---|
| `CustomDirectory` | the output directory |
| `Systems` | `Area \| Building \| Network \| Raster` |
| `Features` | `District \| Building \| MapTile \| Road` |
| `VectorFormat` | `FileFormat.GeoJSON` |
| `RasterFormat` | `FileFormat.GeoTIFF` |
| `RasterKinds` | `Elevation \| Depth` |
| `SourceCoordinates` | `new Coord(0.0, 0.0, Hemisphere.North, 31)`, only when it could be built |
| `CompletionDialog` | `false` (Carto's default is `true`) |
| `CompletionSound` | `false` (Carto's default is `true`) |
| `Created` | `DateTime.Now` |
| `FileName` | `"{Feature}"` |
| `Errors` | a new empty `Dictionary<string, Carto.IO.Error>` |
| `VectorKinds` | `Dictionary<Carto.IO.System, VectorKind>`: Area → Boundary, Building → Boundary, Network → Centerline |
| `Properties` | `Dictionary<Carto.IO.System, HashSet<Property>>`, see below |
| `Display` | `Dictionary<ValueTuple<Property, Carto.IO.System>, bool>`, see below |

`Properties`:

| System | Properties |
|---|---|
| Area | `Name`, `Object`, `Resident`, `Employee`, `Unlocked` |
| Building | `Name`, `Object`, `Category`, `Zoning`, `Resident`, `Employee` |
| Network | `Name`, `Object`, `Category`, `Form`, `Length`, `Lane`, `Limit` |

`Display` says whether an attribute lists every matching category (`true`) or only the first (`false`):

| Key | Value |
|---|---|
| (`Category`, `Building`) | `true` |
| (`Category`, `Network`) | `true` |
| (`Category`, `POI`) | `true` |
| (`Object`, `Unknown`) | `false` |
| (`Zoning`, `Unknown`) | `true` |
| (`Zoning`, `Building`) | `true` |

The dictionaries are closed generic types over Carto's enums, so they are created with `MakeGenericType` and `Activator.CreateInstance`, and filled through `IDictionary` and the set's `Add` method.

Why these values:

- **`SourceCoordinates`.** Carto's default is a coordinate in the `Game` reference system. Its GeoTIFF tag writer reads `Hemisphere` from it, which throws `NotSupportedException` for that system. GeoJSON output does not touch the property, so the fault only shows up when rasters are requested. The four-argument constructor gives a UTM coordinate the writer accepts. Zone 31 is arbitrary; it sets where the exported degrees land (near longitude −1.49, latitude 0), and the processor recentres everything anyway.
- **`FileName`.** Carto's default is `output`, which makes every system overwrite one `output.json`. The `{Feature}` token becomes `<System>_<VectorKind>` for vectors and `<RasterKind>` for rasters, giving the file names above.
- **`Display`.** Carto indexes this dictionary directly. A missing key throws inside Carto, which then disposes shared state and breaks the writers that follow. Provide all six entries even though the current Carto reads only some of them.
- **`Centerline` for networks.** It carries length and name. `Boundary` would give road footprints.

### TryExport

Return null when unavailable. Otherwise build the options, invoke `Export`, and copy the four result properties, turning a null `FilesWritten` into an empty array. Any exception, from building options or from Carto, is logged and returned as `{ Success = false, ErrorMessage = ex.Message }`.

Carto catches its own failures and reports them through `ErrorType`. The useful ones are `ShareViolation` (a file is open in another program), `Path` (bad output directory) and `General`.

## CartoExportGuard

Pure C#: no game references, linked into the test project.

```csharp
namespace CityStoryMod.Storyteller
public enum CartoGuardVerdict { Allow, CrashedLastTime, PredatesGame }

public sealed class CartoExportGuard
{
    public CartoExportGuard(string stateFile, string cartoVersion, DateTime cartoWrittenUtc, DateTime gameWrittenUtc);
    public CartoGuardVerdict CheckAutomatic();
    public void MarkStarted();
    public void MarkReturned();
    public static DateTime WriteTimeUtc(string path);
}
```

The guard decides whether an export the player did not ask for may run. It uses two signals, both tied to a **pairing** of one Carto build with one game build:

```
pairing = "{cartoVersion}|{cartoWrittenUtc.Ticks}|{gameWrittenUtc.Ticks}"
```

- **Marker file.** Written before the call and updated after it. A marker still at `started` means the process died inside Carto.
- **File times.** Carto predates the game when both times are known (not `default(DateTime)`) and `cartoWrittenUtc < gameWrittenUtc`. This is a guess, since a patch may not change anything Carto reads, so one export that returns clears it.

`CheckAutomatic`, first match wins:

| Marker for this exact pairing | Verdict |
|---|---|
| status `returned` | `Allow` |
| status `started` | `CrashedLastTime` |
| none, unreadable, or for another pairing | `PredatesGame` if Carto predates the game, else `Allow` |

`MarkStarted` and `MarkReturned` overwrite the file with an indented JSON object, creating the directory if needed:

```json
{
  "pairing": "1.0.18.0|639003492000000000|639004100000000000",
  "status": "started"
}
```

`status` is `started` or `returned`. Write errors are swallowed: a marker that can't be written must not stop an export. Read or parse errors, and any other `status`, count as no marker.

`WriteTimeUtc` returns `File.GetLastWriteTimeUtc(path)`, or `default(DateTime)` when the path is null, empty, missing or unreadable.

## CartoExportRunner

```csharp
namespace CityStoryMod.Systems
sealed class CartoExportRunner          // internal
{
    public CartoExportRunner(PromptUISystem promptUI);
    public void Request(bool automatic);
    public void DrainPending();
    public void CancelPending();
}
```

`ExportSystem` owns the single instance, calls `DrainPending()` or `CancelPending()` once per `OnUpdate` ([04](04-export-system.md#tick-onupdate)), and exposes `public void RequestCartoExport(bool automatic) => _carto.Request(automatic);` to other systems.

### Who requests an export

| Trigger | `automatic` |
|---|---|
| First export of a new city, on the save-load edge | `true` |
| Map auto-refresh interval, if enabled in Options | `true` |
| `/new-city` and `/session-end` started from the panel | `true` |
| Opening the quickstart wizard when `carto/processed` does not exist | `true` |
| The **Refresh map** button | `false` |

### Request

Checks run in this order; each failure logs and returns:

1. `CartoBridge.IsAvailable` is false.
2. `Mod.LastExportedCityDir` is null or empty.
3. An export is already queued. There is one slot; extra requests are dropped, not queued.
4. `automatic` is true and the guard's verdict is not `Allow`. See the alert below. Last, so the player is only told that an export was held back when there was one to run.

Otherwise store `<cityDir>/carto` as the pending directory and call `SetCartoExporting(true)`.

### What the panel hears

`CartoExportFinished(bool success)` ends every queued export, exactly once, whether it ran, threw or was cancelled. `success` means that Carto and `CartoProcessor` both succeeded, so the processed map is new.

A request with `automatic: false` that fails check 1 or 2 calls `CartoExportFinished(false)` at once, because the player is waiting for an answer. Failing check 3 says nothing: the export already queued will report. Skipped automatic requests say nothing either.

### Why it waits a tick

The panel can only repaint between frames. Setting the binding on tick N and blocking on tick N+1 lets the "exporting" indicator appear first. A background thread is not possible, because Carto reads the ECS.

### Alert when held back

Every skip is logged. Once per game launch, on the first skip, the player also sees this through `ShowAlert`:

`{why} Automatic map exports are paused until Carto is updated. To try anyway, save your game first, then press Refresh map.`

| Verdict | `{why}` |
|---|---|
| `CrashedLastTime` | `The last Carto map export never finished — the game most likely crashed during it.` |
| `PredatesGame` | `Carto has not been updated since the game's last update, and an out-of-date Carto can crash the game.` |

### DrainPending

Return at once if nothing is queued. Otherwise clear the slot, then:

1. `MarkStarted()`, `CartoBridge.TryExport(dir, log)`, `MarkReturned()`. `MarkReturned` runs whether or not the export succeeded: returning at all shows that this pairing doesn't crash.
2. On success, call `CartoProcessor.Process(dir)` immediately, on the same tick and thread, and log its counts or its error.
3. On failure, log a warning with `ErrorType` (when present) and `ErrorMessage`. The processor does not run, so earlier chunks stay as they were.
4. In a `finally`, call `CartoExportFinished(success)`.

### CancelPending

Return at once if nothing is queued. Otherwise log, clear the slot and call `CartoExportFinished(false)`. `ExportSystem` calls it when the city the export was queued for is no longer the one loaded. Carto would otherwise read a world that is being torn down, or write the next city's map into the previous city's folder.

`FilesWritten` may count only new files on some Carto versions, so an empty array is not a failure.

### Guard construction

The guard is built on first use, after the bridge has resolved:

| Argument | Value |
|---|---|
| state file | `<EnvPath.kUserDataPath>/ModsData/CityStoryMod/carto-guard.json` (shared by all cities) |
| Carto version | `CartoBridge.Version` |
| Carto write time | `WriteTimeUtc(CartoBridge.AssemblyPath)` |
| game write time | `WriteTimeUtc(<Application.dataPath>/Managed/Game.dll)` |

`EnvPath` is `Colossal.PSI.Environment.EnvPath`.

## Acceptance

`CartoExportGuard`, with the game written at time G. Each check uses a new guard instance over the same state file.

| Setup | `CheckAutomatic()` |
|---|---|
| Carto written after G, no marker | `Allow` |
| Carto written before G, no marker | `PredatesGame` |
| Carto before G; started, then returned | `Allow` |
| Carto after G; started only | `CrashedLastTime` |
| Started only with an old Carto; then Carto rebuilt after G | `Allow` |
| Started only with version `1.0.18.0`; then version `1.0.19.0`, same times | `Allow` |
| Carto before G, returned; then the game is updated 30 days later | `PredatesGame` |
| Carto time unknown (`default`), no marker | `Allow` |
| Carto time unknown, started only | `CrashedLastTime` |
| State file holds `{ not json` | `Allow` |

`WriteTimeUtc(null)` and `WriteTimeUtc(<missing file>)` return `default(DateTime)`.

The bridge and runner need the game and are checked by hand:

- Without Carto installed, the Refresh map button is hidden and nothing is logged as an error.
- With Carto, loading a new city writes all five raw files and `carto/processed/`.
- Deleting `carto-guard.json` and setting `Carto.dll`'s modified time to before `Game.dll`'s makes the next new city show the alert instead of exporting. Refresh map still runs.

## Known issues

- **Any death during the export counts as a crash.** Killing a frozen game mid-export leaves the marker at `started`, and automatic exports stay paused until Refresh map succeeds or Carto or the game changes.
