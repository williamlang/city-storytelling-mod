# 08 — Snapshot diff and helpers

The pure C# half of the export: comparing two exports, pruning old files, converting the in-game clock to a date, and mapping raw game values to labels. No game, Unity or JSON-library types appear here, so the test project compiles these files directly. Depends on nothing. Used by [07](07-snapshot-collectors.md), [09](09-peer-mod-bridges.md) and `ExportSystem` ([04](04-export-system.md)).

## Files

All in `Snapshot/`, namespace `CityStoryMod.Snapshot`, all types public.

| File | Types |
|---|---|
| `SnapshotDiff.cs` | `BuildingFingerprint`, `NamedBuilding`, `NameRef`, `SnapshotFacts`, `SnapshotDiff` |
| `PoliticsSummary.cs` | `PoliticsSummary` |
| `SnapshotRetention.cs` | `SnapshotRetention` |
| `IngameCalendar.cs` | `IngameCalendar` |
| `SnapshotLabels.cs` | `SnapshotLabels` |

The code runs on Mono inside the game and on net48 in tests: no `init` accessors, records or newer base-library APIs.

## Public API

```csharp
public struct BuildingFingerprint { public string Type; public string DistrictName; }
public struct NamedBuilding { public string Id; public string Name; public string Type; public string DistrictName; }
public struct NameRef { public string Id; public string Name; }

public struct PoliticsSummary
{
    public bool Present;
    public string Stage;
    public string MayorName;
    public int MayorPartyIndex;
    public int ElectionYear;
    public int ElectionMonth;
    public bool RunoffActive;    // no majority: the date is now the runoff's
    public int WinnerIndex;      // -1 when unset
    public string WinnerName;
}

public sealed class SnapshotFacts
{
    public string SnapshotId;
    public DateTime IngameDate;
    public Dictionary<string, int> ZoneCounts;                          // zone type -> count
    public Dictionary<string, Dictionary<string, int>> DistrictZones;   // district name -> zone type -> count
    public Dictionary<string, NamedBuilding> NamedBuildings;            // entity id -> building
    public Dictionary<string, BuildingFingerprint> AllBuildings;        // entity id -> fingerprint
    public Dictionary<string, NameRef> OutsideConnections;              // entity id -> ref
    public Dictionary<string, NameRef> WaterSources;                    // entity id -> ref
    public PoliticsSummary Politics;                                    // default (Present = false) without Elections
}

public sealed class SnapshotDiff
{
    public object CompareToBaseline(SnapshotFacts current);
    public void SetBaseline(SnapshotFacts written);
    public void Reset();
    public static object Compute(SnapshotFacts previous, SnapshotFacts current);
}

public static class SnapshotRetention
{
    public const int DefaultRetentionDays = 7;
    public static int Prune(string snapshotsDir, int retentionDays, DateTime nowUtc, Action<string> warn = null);
}

public static class IngameCalendar
{
    public static DateTime ToDate(int year, float normalizedDate, float normalizedTime);
}

public static class SnapshotLabels
{
    public static string SchoolTier(int level);
    public static string CitizenEducation(int level);
    public static string CivicCategoryFromPrefabName(string prefabName);
}
```

All members are fields, not properties. `DistrictName` is null when a building is outside every district.

## SnapshotDiff

### Baseline

`SnapshotDiff` holds the facts of the last written export in memory.

- `CompareToBaseline(current)` returns `Compute(baseline, current)`, or null when there is no baseline. It changes nothing.
- `SetBaseline(written)` makes these facts the baseline.
- `Reset()` drops the baseline, so the next `CompareToBaseline` returns null.

`ExportSystem` keeps one instance. It calls `Reset` on every save load, `CompareToBaseline` while building a snapshot, and `SetBaseline` only once that snapshot's file is on disk: a diff names its baseline by id, and changes since a snapshot nobody can read would be lost. The baseline is never read back from disk.

Why reset on load: the loaded world is another city, or the same one at another time, and comparing across that would report everything as demolished and rebuilt.

### Output

`Compute` returns an object that serializes to exactly these keys in this order. Anonymous types and dictionaries do this with Newtonsoft; the tests go through `JObject.FromObject`, so names, nesting, order and nulls are the contract. Collections are never null unless stated.

```jsonc
{
  "since_snapshot_id": "snapshot-1",            // previous.SnapshotId
  "since_captured_at_ingame": "2026-03-01",     // previous.IngameDate, yyyy-MM-dd, invariant culture
  "ingame_days_elapsed": 14,                    // (int)(current - previous).TotalDays, truncated
  "zones_delta": { "residential": { "from": 100, "to": 145, "delta": 45 } },
  "district_zone_deltas": { "Pine Quarter": { "residential": { "from": 10, "to": 55, "delta": 45 } } },
  "building_churn": {
    "total_demolished": 2,
    "total_constructed": 1,
    "demolitions_by_district": { "Pine Quarter": { "residential": 2 } },
    "constructions_by_district": { "_unassigned": { "other": 1 } }
  },
  "named_buildings": {
    "added":   [ { "id": "3-1", "name": "Selkirk Power Transformer", "type": "transformer", "district": null } ],
    "removed": [ { "id": "1-1", "name": "Fire Station 1", "type": "service", "district": "Old Town" } ],
    "renamed": [ { "id": "2-1", "from": "Elementary School", "to": "Inger Brevik Elementary", "type": "service", "district": "Pine Quarter" } ]
  },
  "outside_connections": {
    "added":   [ { "id": "3-1", "name": "Harbor Lane" } ],
    "removed": [ { "id": "1-1", "name": "Highway North" } ],
    "changed": [ { "id": "2-1", "name": "Coastal Line", "changes": { "name": { "from": "Rail East", "to": "Coastal Line" } } } ]
  },
  "water_sources": { "added": [], "removed": [], "changed": [] },
  "politics": null
}
```

### Rules

**`zones_delta`.** For each type in the current counts, compare with the previous count (missing counts as 0) and emit it when they differ. Then emit each type that existed before with a non-zero count and is missing now, with `to: 0`. Empty when `previous.ZoneCounts` is null.

**`district_zone_deltas`.** The same comparison inside each current district, against the previous district of that name (missing means all zeros). A district appears only when at least one type changed. Then, for each previous district missing now, emit its non-zero types dropping to 0, if there are any. A renamed district therefore shows up twice: the old name dropping to zero and the new one rising from zero. Empty when `previous.DistrictZones` is null.

**`building_churn`.** Compares entity ids only.

- Id present before and missing now: demolished, counted under its previous district and type.
- Id present now and missing before: constructed, counted under its current district and type.
- Id present in both is never churn, even if its type or district changed.
- A null district counts under `"_unassigned"`.
- Only districts and types with a count appear.
- The whole block is null when `previous.AllBuildings` is null.

**`named_buildings`.** By entity id. New ids go to `added`, missing ids to `removed`, ids whose `Name` changed (ordinal comparison) to `renamed`. `type` and `district` come from the current facts, except in `removed`, which uses the previous ones. All three lists are empty when `previous.NamedBuildings` is null.

**`outside_connections`, `water_sources`.** Each compared on its own, by id: `added`, `removed`, and `changed` when the name differs. A null previous dictionary counts as empty, so everything is `added`.

The current facts' dictionaries are never null.

### Politics

Null unless `Present` is true on both sides and at least one of these applies. Keys appear in this order, and only those that apply:

| Key | Applies when | Value |
|---|---|---|
| `stage` | `Stage` differs | `{ from, to }` |
| `new_mayor` | current `MayorName` is not null or empty and differs from the previous one | `{ name, party_index, from, incumbent_party_held }` |
| `election_concluded` | an election was decided since the previous export, see below | `{ winner_index, winner_name, election }` |

- `from` in `new_mayor` is the previous name as it was, null or empty included.
- `incumbent_party_held` is true when the party index is unchanged and there was a previous mayor (name not null or empty). A first mayor is never a hold.
- A mayor name going blank is not reported. It happens briefly while names resolve.
- `election` is `"YYYY-MM"` from a year (4 digits) and month (2 digits, at least 1, so month 0 becomes `01`), or null when the year is 0 or less.

**`election_concluded`** reports each election once. A side *has a result* when its `WinnerIndex >= 0` and its `Stage` isn't `Voting`: Elections names a leader an hour before it announces the results, from the votes counted so far. Two sides are about the same election when year and month are equal.

| Previous | Current | Reported |
|---|---|---|
| no result, or a result of another election | has a result | the current `WinnerIndex`, `WinnerName` and date |
| has a result | no result | nothing. It was reported when it appeared; Elections clears the winner when it schedules the next campaign |
| no result, year above 0 | no result, a later year, `RunoffActive` false | `winner_index` and `winner_name` null, with the **previous** date: that election was decided and cleared between the two exports |
| no result | no result, `RunoffActive` true | nothing. A runoff moves the date but settles nothing; its own result is reported when it comes |

## Retention

`Prune` deletes snapshots older than `retentionDays` before `nowUtc` and returns how many it deleted.

1. The cutoff is `nowUtc` taken as UTC, minus `retentionDays`.
2. List `snapshot-*.json` in `snapshotsDir`. If that throws, call `warn` with `Snapshot cleanup: could not list <dir>: <message>` and return 0.
3. For each file, take the name without extension and parse everything after the first `-` as a `long`. If it parses, the file is old when that unix time is below the cutoff. If not, it is old when its last write time (UTC) is before the cutoff.
4. Delete old files. If deleting one, or reading its write time, fails, call `warn` with `Snapshot cleanup: could not delete <file name>: <message>` and go on.

The file name decides because copying or syncing a file changes its write time. Nothing else in the directory is touched.

`ExportSystem` runs this after each write with `DefaultRetentionDays`. At one export every 5 minutes a week is about 2,000 files.

## In-game calendar

`ToDate` turns the game clock into the date the HUD shows. Arguments are `TimeSystem.year`, `.normalizedDate` (fraction of the year) and `.normalizedTime` (fraction of the day).

1. Clamp `year` to 1–9999.
2. Clamp `normalizedDate` to 0–0.999999 (`float`).
3. Wrap `normalizedTime` into the day by subtracting its floor, then clamp to 0–0.999999 (`float`). A tiny negative time wraps to a value that rounds to exactly 1, which would be the next day.
4. `dayOfYear = (int)(normalizedDate * daysInYear)`, with 366 days in a leap year and 365 otherwise.
5. Return January 1 of `year`, plus `dayOfYear` days, plus `24.0 * normalizedTime` hours.

Out-of-range input is clamped, never rejected: a wrong date is better than a failed export.

Why not `TimeSystem.GetCurrentDateTime()`: a game year is 12 days, and that method treats the day number as a day in January, so every date falls between January 1 and 12. The HUD spreads the 12 days over 12 months, as this does.

## Labels

**`SchoolTier`**: 1 or less → `elementary`; 2 → `secondary`; 3 or more → `higher_education`. Colleges and universities report 3 to 5 depending on the asset pack and share one capacity pool in the game.

**`CitizenEducation`**: 1 → `poorly_educated`; 2 → `educated`; 3 → `well_educated`; 4 → `highly_educated`; anything else → `uneducated`.

**`CivicCategoryFromPrefabName`**: split the name into words and return the first row with a matching keyword. Row order matters. Null counts as empty.

| Order | Keywords | Category |
|---|---|---|
| 1 | `transformer`, `power`, `hydropower`, `substation`, `solar`, `windturbine`, `battery`, `batteries` | `power` |
| 2 | `water`, `wastewater`, `groundwater`, `stormwater`, `sewage`, `pumping` | `water` |
| 3 | `cemetery`, `cemeteries`, `crematorium`, `mortuary`, `deathcare` | `deathcare` |
| 4 | `transit`, `transport`, `transportation`, `bus`, `train`, `subway`, `metro`, `depot`, `airport`, `heliport`, `seaport`, `spaceport`, `harbor`, `port` | `transit` |
| 5 | `admin`, `administration`, `administrative`, `cityhall`, `townhall` | `administration` |
| 6 | `welfare`, `shelter` | `welfare` |
| 7 | `telecom`, `telecommunication`, `cell`, `cellular`, `internet` | `telecom` |
| 8 | `prison`, `jail` | `prison` |
| 9 | `post`, `postal` | `postal` |
| 10 | `landmark`, `signature` | `landmark` |
| – | none | `other` |

- **Words.** A word ends at any character that isn't a letter, before a capital that follows a small letter (`Bus·Depot`), and before the last capital of a run that leads into a small letter (`US·Bus·Depot`). Compare in lower case (invariant).
- **Matching.** A keyword matches a word, or two neighbouring words joined, because asset authors split compounds differently (`CityHall` and `Cityhall`, `WasteWater` and `Wastewater`).
- **Endings.** The word may go on after the keyword only with one of `s`, `es`, `station`, `depot`, `stop`, `terminal`, `yard`, `line`, `plant`, `farm`, `tower`, `office`. That covers plurals and compounds written without capitals (`busstation01`).

Plain substrings would find `port` in `Sports` and `Support`, `bus` in `Business` and `Bush`, `train` in `Training`, `cell` in `Cellar` and `post` in `Poster`.

## Acceptance

Diff tests serialize the result of `Compute` or `CompareToBaseline` with `JObject.FromObject` and check the JSON. "Export" is `CompareToBaseline` followed by `SetBaseline`. "Empty facts" means all dictionaries empty and `Politics` default.

### Baseline

| Case | Expected |
|---|---|
| First export | null |
| Export snapshot-1, 2, 3 | second diff has `since_snapshot_id` `snapshot-1`, third `snapshot-2` |
| Export 1, `Reset`, export 2, export 3 | null for 2; diff for 3 is against `snapshot-2` |
| Export 1 (residential 100), only compare 2 (120), compare 3 (145) | diff for 3 is against `snapshot-1`, residential delta 45 |
| Any diff under the current culture `th-TH` | `since_captured_at_ingame` is still the Gregorian date |
| 2026-03-01 to 2026-03-15 | `since_captured_at_ingame` `2026-03-01`, `ingame_days_elapsed` 14 |
| Any diff | top-level keys in exactly the order above |
| Same zone counts and buildings on both sides | empty `zones_delta` and `district_zone_deltas`, both churn totals 0, `added` empty, `politics` null |

### Zones and buildings

| Case | Expected |
|---|---|
| residential 100 → 145, commercial 20 → 20 | only `residential`: 100, 145, 45 |
| extractor 3 → missing | 3, 0, -3 |
| Pine Quarter residential 10 → 55 with commercial unchanged; Old Town unchanged; Harbor new with industrial 4 | exactly Pine Quarter (only `residential`, delta 45) and Harbor (`industrial`, 0 to 4) |
| Old Town `{ residential: 30, office: 0 }` disappears | Old Town with only `residential`, delta -30 |
| Ids 1, 2 (residential, Pine Quarter) gone; 3 (industrial, Harbor) kept; 4 (commercial, Pine Quarter) new | demolished 2, constructed 1, Pine Quarter residential 2 down, commercial 1 up, no Harbor key |
| New building of type `other` with no district | `constructions_by_district._unassigned.other` is 1 |
| Same id, type residential → commercial | both totals 0 |
| Named: 1 removed, 2 renamed, 3 added without a district | one entry in each list; the added entry has `district` null; the removed one keeps its old district |
| Outside connections: 1 removed, 2 renamed, 3 added | one entry in each list, with `changes.name.from` and `.to` |
| Unchanged connection, new water source | connection lists empty, water source in `added` |

### Politics

Defaults for these cases: `Present` true, stage `campaign`, year 2026, month 11, `WinnerIndex` -1.

| Case | Expected |
|---|---|
| Elections present on one side only, either way round | null |
| Same stage and same mayor | null |
| Stage `campaign` → `voting` | only `stage` |
| Mayor Ada Lindqvist (party 1) → Tomas Reyes (party 1) | `new_mayor` with `from` Ada Lindqvist, `incumbent_party_held` true; false when the new party is 2 |
| No mayor (party 0) → Ada Lindqvist (party 0) | `incumbent_party_held` false |
| Mayor name → null | null |
| `WinnerIndex` -1 → 2, winner Tomas Reyes | `election_concluded`: 2, Tomas Reyes, `2026-11` |
| Month 0, `WinnerIndex` -1 → 1 | `election` `2026-01` |
| Year 2026 → 2030, month 0, no winner on either side | `election_concluded`: `winner_index` and `winner_name` null, `election` `2026-11` |
| Exports: `Voting`; `None` with winner 2; the same again; `CandidatesSelected`, 2028-01, no winner | reported once: Tomas Reyes, `2026-11` |
| Winner 1 (Ada Lindqvist) in 2026 → winner 1 (Tomas Reyes) in 2028 | Tomas Reyes, `2028-11` |
| Exports: `Voting`; `Voting` with winner 0; `None` with winner 2 | reported once, for winner 2 |
| Exports: `Voting` 2026-11; runoff 2027-01, no winner; `None` 2027-01 with winner 0 | reported once: winner 0, `2027-01` |

### Calendar

| `ToDate` arguments | Expected |
|---|---|
| 2026, 0, 0 | 2026-01-01 00:00 |
| 2026, 0.5, 0 | 2026-07-02 |
| 2028, 0.5, 0 | 2028-07-02 |
| 2028, 0.999999, 0 | 2028-12-31 |
| 2026, 1, 0 and 2026, 7, 0 | 2026-12-31 |
| 2026, -0.3, 0 | 2026-01-01 |
| 2026, 0, 0.5 and 0.25 | 12:00 and 06:00 on 2026-01-01 |
| 2026, 0, 1.25 | 2026-01-01 06:00 |
| 2026, 0, -1e-9 and 0.99999994 | some time on 2026-01-01 |
| year 0, -50, 20000 | year 1, 1, 9999 |

### Labels

- `SchoolTier`: 0, 1 → `elementary`; 2 → `secondary`; 3, 4, 5 → `higher_education`.
- `CitizenEducation`: 0 → `uneducated`; 1–4 as above; 9 → `uneducated`.
- `CivicCategoryFromPrefabName`:

| Name | Category | Name | Category |
|---|---|---|---|
| `ElectricityTransformer01` | power | `WelfareOffice01` | welfare |
| `SolarPowerStation01` | power | `TelecomTower01` | telecom |
| `WaterPumpingStation01` | water | `Prison01` | prison |
| `SewageOutlet01` | water | `PostOffice01` | postal |
| `Crematorium01` | deathcare | `SignatureBuilding07` | landmark |
| `BusDepot01` | transit | `RadioMast01` | other |
| `InternationalAirport01` | transit | empty string, null | other |
| `CityHall01` | administration | `HydroPowerWaterDam01` | power |
| `ServiceBuildingHeliport` | transit | `HighSchool01 Sports Field` | other |
| `BridgesAndPorts` | transit | `Pier01PillarSupport01` | other |
| `USBusDepot`, `BUSStation`, `busstation01` | transit | `BusinessCenter01`, `FlowerBushCity01` | other |
| `WasteWaterTreatmentPlant` | water | `FireStation01 Training Facilities` | other |
| `Cityhall` | administration | `WineCellar01` | other |
| `PoliceHeadquarters01 Extra Jails` | prison | `ParkSignpost01`, `PosterLarge01` | other |

### Retention

With now = 2026-06-15 12:00 UTC and a 7-day window unless stated:

| Case | Expected |
|---|---|
| Names dated 8, 40, 6.9 and 0 days old | returns 2; the first two are gone; no warnings |
| Name dated 30 days old, file written just now | deleted |
| `snapshot-latest.json` written 30 days ago, `snapshot-backup.json` written 1 day ago | only the first is deleted |
| `clock.json` and `notes.md` written 90 days ago | returns 0, both kept |
| Name dated 3 days old | kept at 7 days, deleted at 2 |
| Directory doesn't exist | returns 0, no exception, exactly one warning, containing `could not list` |
