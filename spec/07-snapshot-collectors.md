# 07 — Snapshot collectors

How each snapshot field is read out of the running game. The output shape is in [06](06-snapshot-schema.md); this file covers queries, components, formulas and fallbacks. Depends on [08](08-snapshot-diff.md) (`Snapshot/` helper types), [09](09-peer-mod-bridges.md) (peer-mod blocks), [12](12-raster-and-map-image.md) (`MapCoords`). Called by `ExportSystem` ([04](04-export-system.md)).

## Files

All in `Systems/Collectors/`, namespace `CityStoryMod.Systems.Collectors`, all types internal. `BudgetBlock`, `DemographicsTally` and `TradePrice` are plain C# and unit-tested (`CollectorBlocksTests`); the others need the live ECS world and are not.

| File | Type | Fills |
|---|---|---|
| `CityContext.cs` | `CityContext`, `DistrictIndex` | shared access |
| `CityStatsReader.cs` | `CityStats`, `CityStatsReader` | scalar members of `city` |
| `CityStatisticsReader.cs` | `CityStatisticsReader` | `city.churn`, `.social`, `.budget` |
| `BudgetBlock.cs` | `BudgetBlock` | shape of `city.budget` |
| `MapMetadataReader.cs` | `MapMetadataReader` | `map` |
| `BuildingCollector.cs` | `BuildingCollector` | `city.zones`, `district_zones`, diff inputs |
| `NamedEntityCollector.cs` | `NamedEntities`, `NamedEntityCollector` | `outside_connections`, `water_sources` |
| `PollutionCollector.cs` | `PollutionCollector` | `pollution` |
| `LandValueCollector.cs` | `LandValueCollector` | `land_value` |
| `CitizenCollector.cs` | `CitizenCollector` | `demographics`, `citizens_sample`, `crime`, `tourists` |
| `DemographicsTally.cs` | `DemographicsTally` | counting for `demographics` |
| `TradePrice.cs` | `TradePrice` | trade prices for [09](09-peer-mod-bridges.md) |
| `ServiceCollector.cs` | `ServiceCollector` | `services` |
| `LoadedModsCollector.cs` | `LoadedModsCollector` | `mods.loaded` |
| `ExportDiagnostics.cs` | `ExportDiagnostics` | log only |

Blocks that go straight into the snapshot are returned as `object` (anonymous types and dictionaries). The mod builds against the game's own assemblies, so game types are referenced directly except where a section says reflection.

## CityContext

One instance, created by `ExportSystem` in `OnCreate` and kept for the system's life. The queries are created by `ExportSystem` through `GetEntityQuery`, because the owning system disposes them.

```csharp
sealed class CityContext
{
    public CityContext(World world, CitySystem citySystem, NameSystem names, PrefabSystem prefabs);
    public World World { get; }
    public EntityManager EntityManager { get; }      // World.EntityManager
    public NameSystem Names { get; }                 // Game.UI.NameSystem
    public PrefabSystem Prefabs { get; }             // Game.Prefabs.PrefabSystem
    public Entity CitySingleton { get; }             // CitySystem.City
    public EntityQuery Citizens, Buildings, CustomNamed, Districts, NamedBuildings, Schools, ServiceBuildings;
    public static string EntityId(Entity e);         // $"{e.Index}-{e.Version}"
    public bool TryGet<T>(Entity e, out T value) where T : unmanaged, IComponentData;
    public string BuildingTypeFromMarkers(Entity building);
    public DistrictIndex BuildDistrictIndex();
}
```

`TryGet` is `HasComponent` plus `GetComponentData`.

### Queries

All read-only.

| Query | All | Any | None |
|---|---|---|---|
| `Citizens` | `Game.Citizens.Citizen` | | `Deleted`, `Temp` |
| `Districts` | `Game.Areas.District` | | `Deleted`, `Temp` |
| `Buildings` | `Game.Buildings.Building` | | `Deleted`, `Temp`, `PrefabData` |
| `NamedBuildings` | `Game.Buildings.Building` | `Game.UI.CustomName`, `Game.City.CityServiceUpkeep`, `Game.Buildings.ExtractorProperty` | `Deleted`, `Temp`, `PrefabData` |
| `Schools` | `Game.Buildings.School`, `Game.Buildings.Building` | | `Deleted`, `Temp`, `PrefabData`, `Game.Objects.OutsideConnection` |
| `ServiceBuildings` | `Game.Buildings.Building`, `Game.City.CityServiceUpkeep` | | `Deleted`, `Temp`, `PrefabData`, `Game.Buildings.ServiceUpgrade`, `Game.Objects.OutsideConnection` |
| `CustomNamed` | `Game.UI.CustomName` | | `Deleted`, `Temp`, `PrefabData` |

`Deleted` is `Game.Common.Deleted`, `Temp` is `Game.Tools.Temp`, `PrefabData` is `Game.Prefabs.PrefabData`.

Why:

- Every query leaves out `Deleted` (on its way out of the world) and `Temp` (a tool preview), so no collector has to check for them.
- `NamedBuildings` accepts three markers because the game can leave `CustomName` off a new civic building for a while after construction.
- `Schools` and `ServiceBuildings` exclude outside connections because the game puts `School` and `SchoolData` on neighbouring towns' commute-out universities (about 10,000 seats). Without the exclusion the city appears to have schools it never built.
- Several game type names exist twice (`Game.Buildings.School` and `Game.Prefabs.School`, `Game.Objects.OutsideConnection`, `Game.Net.OutsideConnection` and `Game.Prefabs.OutsideConnection`). The full names above matter.

### Building type

`BuildingTypeFromMarkers` returns the first match, or null:

| Order | Component | Type |
|---|---|---|
| 1 | `Game.Buildings.Transformer` | `transformer` |
| 2 | `Game.Buildings.WaterPumpingStation` | `water_pumping` |
| 3 | `Game.Buildings.ExtractorProperty` | `extractor` |
| 4 | `Game.Buildings.IndustrialProperty` | `industrial` |
| 5 | `Game.Buildings.CommercialProperty` | `commercial` |
| 6 | `Game.Buildings.OfficeProperty` | `office` |
| 7 | `Game.Buildings.ResidentialProperty` | `residential` |
| 8 | `Game.City.CityServiceUpkeep` | `service` |

Extractors also carry the industrial marker, so they are checked first. Every caller turns null into `"other"`.

### DistrictIndex

```csharp
sealed class DistrictIndex
{
    public DistrictIndex(EntityManager em, Dictionary<Entity, string> nameByEntity, List<string> names);
    public IReadOnlyList<string> Names { get; }   // query order, duplicates kept
    public string NameOf(Entity building);
}
```

`BuildDistrictIndex` runs once per export: for each entity in `Districts`, take `Names.GetRenderedLabelName(entity)` and skip blank names. `NameOf` reads `Game.Areas.CurrentDistrict.m_District` from the building and returns the district's name, or null when the component is missing, the district is `Entity.Null`, or the district has no name.

Names come from `NameSystem.GetRenderedLabelName(Entity)` everywhere. It returns the custom name, else the localized asset name, else the raw locale id (such as `Assets.NAME[FireHouse01]`).

## Assembly order

`ExportSystem.BuildSnapshot` runs on the main thread, once per export, in this order:

1. `Citizens.CalculateEntityCount()`; city name from `CityConfigurationSystem.cityName` (empty becomes null); in-world date from `TimeSystem.year`, `.normalizedDate`, `.normalizedTime` through `IngameCalendar.ToDate`.
2. `MapMetadataReader.Read`, `CityStatsReader.Read`.
3. `BuildDistrictIndex`.
4. `CollectDemographics`, `CollectZoneCounts`, `NamedEntityCollector.Collect`, `CollectDistrictZones`, `CollectNamedBuildings`, `CollectAllBuildings`.
5. `PollutionCollector.Collect`, `LandValueCollector.Collect`, `CollectCrimeByDistrict`, `CollectTourists`, `CollectEducation`, `CollectCivicBuildings`.
6. `CollectCitizensSample(districts, seed)`, with the current UTC unix seconds as an int for the seed.
7. `ReadChurnStats`, `ReadSocialStats`, `ReadBudgetStats`, `LoadedModsCollector.Collect`.
8. `ElectionsBridge.TryRead`, `InfoLoomBridge.TryRead`.
9. Snapshot id from the current UTC unix seconds; `SnapshotDiff.CompareToBaseline` with this export's `SnapshotFacts`. The caller sets the baseline once the file is written ([04](04-export-system.md)).
10. Build the snapshot object and serialize it with `Formatting.Indented`.

The result also carries the id, city name, total citizens and the two list counts, for the caller's folder handling and log line. `ExportDiagnostics.RunOnce()` and `MapMetadataReader.LogOnce()` run before step 1.

### Failure isolation

- **Resolved in constructors.** Collectors that use reflection or optional systems resolve them once. A failure is caught, logged as a warning, and leaves that block null for the session.
- **Guarded per block.** Pollution map access, land value map access, each map property, each of the three statistics groups, each loaded mod, and both bridges.
- **Not guarded.** `CityStatsReader.Read`, `BuildingCollector`, `NamedEntityCollector`, `CitizenCollector`, `ServiceCollector`, and the sampling loops. An exception there aborts the whole export; `ExportSystem` logs it and writes no file.

## CityStatsReader

```csharp
struct CityStats { public long? Money; public int? PopTotal, PopWithMoveIn, Happiness, Health,
    TouristsCurrent, TouristsAverage, Attractiveness; public float? DangerLevel; public int? MilestoneLevel, Xp; }
sealed class CityStatsReader { public CityStatsReader(CityContext city); public CityStats Read(); }
```

Reads components off the City singleton. Fields are found by name with `Public | NonPublic | Instance`, so a renamed field gives null rather than a build break. All component types are in `Game.City`.

| Snapshot key | Component | Field |
|---|---|---|
| `money` | `PlayerMoney` | first field of type `long` or `int` (today the private `m_Money`) |
| `population_hud` | `Population` | `m_Population` |
| `population_with_move_in` | `Population` | `m_PopulationWithMoveIn` |
| `happiness` | `Population` | `m_AverageHappiness` |
| `health` | `Population` | `m_AverageHealth` |
| `tourists_current` | `Tourism` | `m_CurrentTourists` |
| `tourists_average` | `Tourism` | `m_AverageTourists` |
| `attractiveness` | `Tourism` | `m_Attractiveness` |
| `danger_level` | `DangerLevel` | `m_DangerLevel` (float) |
| `milestone_level` | `MilestoneLevel` | `m_AchievedMilestone` |
| `xp` | `XP` | `m_XP` |

`DangerLevel` also exists in `Game.Events`; use the `Game.City` one. Each component except `PlayerMoney` is checked with `HasComponent` first. A missing money field logs the available field names.

## CityStatisticsReader

```csharp
sealed class CityStatisticsReader { public CityStatisticsReader(World world);
    public object ReadChurnStats(); public object ReadSocialStats(); public object ReadBudgetStats(); }
```

The concrete `Game.Simulation.CityStatisticsSystem` depends on Burst-generated types, so it is resolved reflectively and used through its interface: get the type by name from `typeof(NameSystem).Assembly`, call `World.GetOrCreateSystemManaged<T>()` through `MakeGenericMethod`, cast to `Game.Simulation.ICityStatisticsSystem`. Values come from `int GetStatisticValue(StatisticType type, int parameter = 0)` with `Game.City.StatisticType`.

| Key | `StatisticType` | Parameter |
|---|---|---|
| `births_daily` | `BirthRate` | 0 |
| `deaths_daily` | `DeathRate` | 0 |
| `moved_in_daily` | `CitizensMovedIn` | 0 |
| `moved_away_daily` | `CitizensMovedAway` | 0 |
| `homeless_count` | `HomelessCount` | 0 |
| `unemployed_count` | `Unemployed` | 0 |
| `crime_count` | `CrimeCount` | 0 |
| `crime_rate` | `CrimeRate` | 0 |

`moved_away_by_reason` reads `MovedAwayReason` once per value of `Game.Agents.MoveAwayReason`: 1 `no_suitable_property`, 2 `not_happy`, 3 `no_adults`, 4 `no_money`, 5 `tourist_no_target`, 6 `tourist_no_hotel`, 7 `tourist_no_money`, 8 `trip_need_not_moved_in`. 0 (`None`) is left out.

**Budget.** `ReadBudgetStats` calls `BudgetBlock.Build<IncomeSource, ExpenseSource>`, which reads `Income` and `Expense` with each enum value (except `Count`) as the parameter, keys them by the snake_case enum name and sums each side as `long`. Sources come from the enums at runtime, so one added by a game patch is included.

The values are daily statistics: the game's `BudgetApplySystem` books 1/32 of the current daily figure 32 times an in-game day, expenses as positive amounts, and the statistic is the sum over the last 32 samples.

Why not `CityServiceBudgetSystem.GetIncome` / `GetExpense`, which the budget panel uses: its arrays are not saved, and each is filled by a job whose result is copied on the following update. On a paused, freshly loaded city (the most important export) they can be empty or still hold the previously loaded city's figures. The statistics are saved with the city.

## MapMetadataReader

```csharp
sealed class MapMetadataReader { public MapMetadataReader(World world); public object Read(); public void LogOnce(); }
```

`Game.UI.MapMetadataSystem` is resolved like the statistics system. Public instance properties read: `mapName`, `theme` (strings; blank becomes null), `latitude`, `longitude`, `cloudiness`, `precipitation`, `groundWaterAvailability`, `surfaceWaterAvailability` (floats), `temperatureRange` (`Colossal.Mathematics.Bounds1`; its float fields `min` and `max` are also tried as `Min`/`Max` and `m_Min`/`m_Max`).

Each property is read in its own try block, so one failure nulls one key. `Read` always returns an object with all ten keys.

`LogOnce` writes one `[diag]` line per game launch with every non-indexed public property as `name:type=value`, sorted by name, values cut to 120 characters.

## BuildingCollector

```csharp
sealed class BuildingCollector
{
    public BuildingCollector(CityContext city);
    public Dictionary<string, int> CollectZoneCounts();
    public Dictionary<string, Dictionary<string, int>> CollectDistrictZones(DistrictIndex districts);
    public Dictionary<string, NamedBuilding> CollectNamedBuildings(DistrictIndex districts);
    public Dictionary<string, BuildingFingerprint> CollectAllBuildings(DistrictIndex districts);
}
```

- **CollectZoneCounts** walks `Buildings`. The dictionary starts with all nine types at 0, in the order `residential`, `commercial`, `industrial`, `office`, `extractor`, `service`, `transformer`, `water_pumping`, `other`.
- **CollectDistrictZones** starts with an empty dictionary per name in `districts.Names`, then counts buildings whose `NameOf` is not null. Types that don't occur are absent.
- **CollectNamedBuildings** walks `NamedBuildings`, keyed by entity id: id, rendered name, type, district.
- **CollectAllBuildings** walks `Buildings`, keyed by entity id: type and district only. It skips name resolution so it can cover the whole city.

The last two feed the diff and are never serialized.

## NamedEntityCollector

```csharp
sealed class NamedEntities {
    public readonly List<object> OutsideConnections, WaterSources;
    public readonly Dictionary<string, NameRef> OutsideConnectionRefs, WaterSourceRefs; }
sealed class NamedEntityCollector { public NamedEntityCollector(CityContext city, ExportDiagnostics diagnostics); public NamedEntities Collect(); }
```

Walks `CustomNamed` and sorts each entity by component, first match wins:

| Component | Result |
|---|---|
| `Game.Buildings.Building` | skip |
| `Game.Areas.District` | skip |
| `Game.Net.Aggregate` | skip (a named road) |
| `Game.Objects.OutsideConnection` | outside connection |
| `Game.Simulation.WaterSourceData` | water source |
| none of these | log a component dump for the first 5 per export |

## PollutionCollector

```csharp
sealed class PollutionCollector { public PollutionCollector(CityContext city); public object Collect(DistrictIndex districts); }
```

Uses `AirPollutionSystem`, `GroundPollutionSystem` and `NoisePollutionSystem` (`Game.Simulation`). Each keeps a `NativeArray<T>` grid in the inherited protected field `m_Map`; the `FieldInfo`s are resolved once with `NonPublic | Instance`, the arrays fetched per export and cast to `NativeArray<AirPollution>`, `NativeArray<GroundPollution>`, `NativeArray<NoisePollution>`.

Returns null if any system or field is missing, any array is not created or empty, or no building was sampled.

For each entity in `Buildings` that has `Game.Objects.Transform`:

1. `pos = Transform.m_Position`; sample `<System>.GetPollution(float3, NativeArray<T>).m_Pollution` for each kind (static methods).
2. Residential means it has `ResidentialProperty`.
3. Add to the city sums, the residential city sums if residential, and the same pair for the building's district if it has one.
4. Record the noise level with recentered coordinates: `x = (int)Math.Round(pos.x * MapCoords.XScale)`, `y = (int)Math.Round(pos.z * MapCoords.ZScale)`.

Sums are `long`; averages are `Math.Round((double)sum / n, 2)`.

`noise_hotspots`: residential records with noise above 0, by noise descending, first 8 (`PollutionTopN`). `noise_sources`: the same over non-residential records, plus `type`. Names are resolved only for these.

Why sample at buildings: mapping grid cells to districts would need polygon tests, while a building already knows its district, and buildings are where people are.

## LandValueCollector

```csharp
sealed class LandValueCollector { public LandValueCollector(CityContext city); public object Collect(DistrictIndex districts); }
```

Uses `Game.Simulation.LandValueSystem`. The grid field is `m_Map`, resolved on the base type `CellMapSystem<LandValueCell>`. For each building with a `Transform`: `idx = LandValueSystem.GetCellIndex(pos)` (static), skip if outside the array, sample `m_LandValue` (float).

City and district averages are over the unrounded samples, summed as `double`, and rounded to 2 decimals. Returns null if the system, field or grid is missing or nothing was sampled.

## CitizenCollector

```csharp
sealed class CitizenCollector
{
    public CitizenCollector(CityContext city, ExportDiagnostics diagnostics);
    public object CollectDemographics();
    public object CollectCitizensSample(DistrictIndex districts, int sampleSeed);
    public object CollectCrimeByDistrict(DistrictIndex districts);
    public object CollectTourists(DistrictIndex districts);
}
```

### Shared rules

**Living resident.** All of these hold (component types in `Game.Citizens`):

- has `Citizen`, and `m_State` has none of `CitizenFlags.Tourist`, `Commuter`, `MovingAwayReachOC`
- has `HouseholdMember`, whose `m_Household` has neither `TouristHousehold` nor `CommuterHousehold`
- is not dead

**Dead.** Has `HealthProblem` with `HealthProblemFlags.Dead` in `m_Flags`.

**Home building** of a household: `Game.Buildings.PropertyRenter.m_Property` if that entity exists, else `HomelessHousehold.m_TempHome` if that exists, else none.

### Demographics

Covers every citizen in `Citizens`, with no resident filter. Large cities hold hundreds of thousands, and this runs on the main thread, so it reads chunk arrays: complete the jobs writing `Citizen` and `Worker`, take `ToArchetypeChunkArray`, and for each chunk read the `Citizen` array and, if the chunk has it, the `Worker` array. `DemographicsTally` does the counting.

- `flag_counts`: citizens are counted per distinct `m_State` value, and at the end each value's `ToString()` is split on commas and its count added to every part.
- `avg_wellbeing`, `avg_health`: plain means of `m_WellBeing` and `m_Health`, not rounded.
- `birthday_min`, `birthday_max`: range of `m_BirthDay`.
- `employed`: `Worker.m_Workplace` is not `Entity.Null`. The component alone is not proof of a job. The first worker seen is passed to `DumpFieldsOnce<Worker>`.

Each export logs the citizen count, the employed count and the time taken.

### Sample

1. Split living residents into followed (has `Game.Citizens.Followed`) and others.
2. Take every followed citizen.
3. If that is under 30 (`CitizensSampleMaxSize`), add others up to 30. If all fit, add them in query order. Otherwise do a partial Fisher–Yates shuffle with `new System.Random(sampleSeed)`: for `i` in `0..needed-1`, `j = rand.Next(i, others.Count)`, swap `others[i]` and `others[j]`, take `others[i]`.

Per citizen:

| Key | Source |
|---|---|
| `gender` | `CitizenFlags.Male` set → `male`, else `female` |
| `age` | `Citizen.GetAge().ToString()` in lower case |
| `education` | `SnapshotLabels.CitizenEducation(Citizen.GetEducationLevel())` |
| `happiness` | `Citizen.Happiness` |
| `home_district` | `NameOf(home building)` |
| `workplace` | `Worker.m_Workplace` if it exists; if that company has a `PropertyRenter` with an existing `m_Property`, the name of the rented building, else the company's |
| `school` | name of `Game.Citizens.Student.m_School` if it exists |
| `followed`, `is_criminal` | has `Followed`; has `Criminal` |

### Crime

Counts living residents with `Game.Citizens.Criminal`. The city figure counts all of them; a district figure counts those whose home building is in that district.

Why not `Game.Buildings.CrimeProducer.m_Crime`: nearly every building has it and it only climbs, so every district read about the same.

### Tourists

Counts citizens with `CitizenFlags.Tourist` that are not dead. The district is that of `Game.Citizens.CurrentBuilding.m_CurrentBuilding`, when that entity exists.

## ServiceCollector

```csharp
sealed class ServiceCollector { public ServiceCollector(CityContext city);
    public object CollectEducation(DistrictIndex districts); public object CollectCivicBuildings(DistrictIndex districts); }
```

**Education.** Null when `Schools` is empty. Per school: `PrefabRef.m_Prefab` → `Game.Prefabs.SchoolData.m_StudentCapacity` and `.m_EducationLevel` (0 and 0 if missing); enrolled is the length of the building's `DynamicBuffer<Game.Buildings.Student>`; tier is `SnapshotLabels.SchoolTier(level)`. Tier and city roll-ups are sums, with utilization recomputed from the sums.

**Civic buildings.** Walks `ServiceBuildings`, skipping entities with `Game.Common.Owner` (sub-buildings, named through their parent). `prefab_name` is `PrefabSystem.GetPrefabName(PrefabRef.m_Prefab)`. `has_custom_name` is `NameSystem.TryGetCustomName(entity, out _)`. Null when nothing is left.

`category`, first match: `Game.Buildings.School` → `education`, `Hospital` → `health`, `FireStation` → `fire`, `PoliceStation` → `police`, `GarbageFacility` → `garbage`, `Park` → `park` (all `Game.Buildings`), else `SnapshotLabels.CivicCategoryFromPrefabName(prefabName)`.

## LoadedModsCollector

`public static object Collect()`. Enumerates `GameManager.instance.modManager` as `ModManager.ModInfo` and takes `mod.asset?.assembly`, skipping entries where that throws or is null. One entry per distinct assembly name, sorted with `string.CompareOrdinal`. Empty array when there is no mod manager.

## ExportDiagnostics

One-time `[diag]` lines in the mod log, so a game patch that renames a field shows up with its new name.

```csharp
sealed class ExportDiagnostics
{
    public ExportDiagnostics(CityContext city);
    public void RunOnce();
    public void DumpFieldsOnce<T>(Entity sample, string label) where T : unmanaged, IComponentData;
    public void DumpComponentsOnce(string label, Entity e);
}
```

- `RunOnce`, first call: all component names on the City singleton, sorted, then fields and values of `Population`, `Tourism`, `DangerLevel`, `MilestoneLevel`, `XP`. Once a citizen exists: components of the first citizen and the fields of `Citizen`.
- `DumpFieldsOnce<T>` logs a type once per launch, and doesn't count a sample that lacks the component.
- `DumpComponentsOnce` logs every time it is called; the caller limits it.
- Failures are logged as warnings and never reach the export.

## Known issues

- **`other` includes map scenery.** An empty new city has 10–18 "other" buildings (monuments, ruins).
- **Districts are keyed by display name.** Two districts with the same name are merged in every per-district block.
