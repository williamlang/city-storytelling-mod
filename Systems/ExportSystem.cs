using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CityStoryMod.Snapshot;
using CityStoryMod.Storyteller;
using CityStoryMod.Systems.Collectors;
using CityStoryMod.Systems.Requests;
using Colossal.Logging;
using Colossal.PSI.Environment;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Modding;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace CityStoryMod.Systems
{
    // The sensor half of the mod. Decides WHEN to export (hotkey, wall-clock
    // interval, save-load edge), assembles the snapshot from the collectors in
    // Systems/Collectors/, and manages the city folder it is written into.
    // Also drives the clock.json heartbeat and the request channels the
    // storyteller writes back through.
    //
    // What each snapshot block contains — and how it is read out of the ECS —
    // lives with its collector; the change-since-last-snapshot logic is in
    // Snapshot/SnapshotDiff.cs.
    public partial class ExportSystem : GameSystemBase
    {
        static readonly ILog _log = Mod.Log;

        // Shared ECS access and the collectors that read the live city for a
        // snapshot. All built once in OnCreate.
        CityContext _city;
        ExportDiagnostics _diagnostics;
        MapMetadataReader _mapMetadata;
        CityStatsReader _cityStats;
        CityStatisticsReader _cityStatistics;
        BuildingCollector _buildings;
        NamedEntityCollector _namedEntities;
        CitizenCollector _citizens;
        ServiceCollector _services;
        PollutionCollector _pollution;
        LandValueCollector _landValue;

        // Write-back and spatial-export sides.
        NamingRequests _namingRequests;
        CartoExportRunner _carto;

        // Previous-export state for the snapshot's diff block.
        readonly SnapshotDiff _diff = new SnapshotDiff();

        CityConfigurationSystem _cityConfig;
        CitySystem _citySystem;
        TimeSystem _timeSystem;
        PromptUISystem _promptUI;

        DateTime _lastExportUtc;
        // Separate, slower cadence for the spatial-map (Carto) refresh — see
        // Settings.MapRefreshMinutes. Held apart from _lastExportUtc so the
        // heavy Carto regen doesn't ride along with every snapshot export.
        DateTime _lastMapRefreshUtc;
        bool _firstTickLogged;

        // In-world clock heartbeat. The full snapshot only refreshes every
        // IntervalMinutes, but the in-world date advances fast (a day passes in
        // seconds at normal sim speed), so deadline checks against a stale
        // snapshot.captured_at_ingame drift. We rewrite a tiny clock.json every
        // ClockWriteIntervalSec while in-game so /events-resolve and /story-driven
        // read an up-to-date in-world date.
        const double ClockWriteIntervalSec = 10;
        DateTime _lastClockWriteUtc;

        // Latch for clock.json's `latest_snapshot` pointer (#45). Set by Export
        // to the file it just wrote, so the heartbeat publishes the path without
        // re-listing snapshots/. Paired with the city dir it belongs to so a
        // city switch (or an export that threw before the write) can't publish
        // the previous city's snapshot.
        string _latestSnapshotRel;
        string _latestSnapshotCityDir;

        protected override void OnCreate()
        {
            base.OnCreate();
            EntityQuery citizens = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Citizen>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            EntityQuery districts = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<District>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            // Story-worthy buildings: anything player-renamed (CustomName),
            // OR a city-paid civic facility (CityServiceUpkeep — catches
            // schools, fire stations, police, hospitals, transformers, water
            // pumping, etc.), OR a specialized extractor (private but
            // landscape-significant: oil fields, mines, farms, forestries).
            // CS2 sometimes leaves CustomName unattached on freshly-placed
            // civic buildings for a while after construction completes;
            // the service-marker filter catches them anyway.
            EntityQuery namedBuildings = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                Any = new[]
                {
                    ComponentType.ReadOnly<CustomName>(),
                    ComponentType.ReadOnly<Game.City.CityServiceUpkeep>(),
                    ComponentType.ReadOnly<ExtractorProperty>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<PrefabData>(),
                },
            });
            EntityQuery allBuildings = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<PrefabData>(),
                },
            });
            // School *building instances* (Game.Buildings.School), excluding
            // deleted/temp and prefab templates. Capacity + tier come from the
            // prefab's SchoolData; enrollment from the building's Student buffer.
            // Real in-city schools only. The School component + SchoolData also
            // ride on outside-connection entities (commute-out higher education,
            // e.g. neighbouring towns at 10k "capacity") — those are not placed
            // buildings, so require Building and exclude OutsideConnection or the
            // education rollup counts phantom universities.
            EntityQuery schools = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.School>(),
                    ComponentType.ReadOnly<Building>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                },
            });
            // Civic buildings the storyteller can name (#40): real in-city
            // service buildings, identified by CityServiceUpkeep. Excludes
            // service upgrades/extensions and outside connections (the game tags
            // commute-out higher-ed access points with Game.Buildings.School +
            // SchoolData but they are NOT placed buildings); owned sub-buildings
            // are filtered in the loop.
            EntityQuery serviceBuildings = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Building>(),
                    ComponentType.ReadOnly<Game.City.CityServiceUpkeep>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<Game.Buildings.ServiceUpgrade>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                },
            });
            EntityQuery customNamed = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<CustomName>() },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<PrefabData>(),
                },
            });
            _cityConfig = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
            _citySystem = World.GetOrCreateSystemManaged<CitySystem>();
            _timeSystem = World.GetOrCreateSystemManaged<TimeSystem>();
            NameSystem nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _promptUI = World.GetOrCreateSystemManaged<PromptUISystem>();

            _city = new CityContext(World, _citySystem, nameSystem, prefabSystem)
            {
                Citizens = citizens,
                Buildings = allBuildings,
                CustomNamed = customNamed,
                Districts = districts,
                NamedBuildings = namedBuildings,
                Schools = schools,
                ServiceBuildings = serviceBuildings,
            };

            // Each of these resolves the game systems and reflected fields it
            // needs up front. A failed resolution is logged there and leaves
            // that snapshot block null rather than failing the export.
            _diagnostics = new ExportDiagnostics(_city);
            _pollution = new PollutionCollector(_city);
            _landValue = new LandValueCollector(_city);
            _cityStatistics = new CityStatisticsReader(World);
            _mapMetadata = new MapMetadataReader(World);
            _cityStats = new CityStatsReader(_city);
            _buildings = new BuildingCollector(_city);
            _namedEntities = new NamedEntityCollector(_city, _diagnostics);
            _citizens = new CitizenCollector(_city, _diagnostics);
            _services = new ServiceCollector(_city);

            _namingRequests = new NamingRequests(_city);
            _carto = new CartoExportRunner(_promptUI);

            _lastExportUtc = DateTime.UtcNow;
            _lastMapRefreshUtc = DateTime.UtcNow;
            _log.Info("ExportSystem created.");
        }

        // The game raises these around every load, including one started from
        // inside a running game, which the in-game gate in OnUpdate can't see:
        // the game mode stays Game and the City entity is replaced within one
        // tick. In between, the old city is still in the ECS but the city name
        // is already the new one's, so nothing may be exported.
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Mod.City.LoadStarted();
        }

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            Mod.City.LoadFinished();
        }

        protected override void OnUpdate()
        {
            if (!_firstTickLogged)
            {
                _firstTickLogged = true;
                _log.Info("ExportSystem OnUpdate firing.");
            }

            // Drain completed storyteller runs every tick — cheap when idle (one
            // null check) and decoupled from the export gates below.
            Mod.Storyteller?.Tick();

            var settings = Mod.Settings;
            if (settings == null) return;

            // Gate everything below on the game being in an active session with a
            // ready City singleton. Outside that window (main menu, loading screen,
            // editor mode), ECS state isn't safe to read and can crash the game.
            bool inGame = GameManager.instance != null && GameManager.instance.gameMode == GameMode.Game;
            bool cityReady = _citySystem != null && _citySystem.City != Entity.Null;
            CityTick city = Mod.City.Tick(inGame && cityReady);

            // Drain any Carto export deferred from the previous tick. The deferral
            // gives Coherent UI one frame to paint the cartoExporting indicator
            // before this synchronous call blocks the main thread. Carto exports
            // whatever city is in the ECS, so a request must not outlive the city
            // it was made for: it would write another city's map into this one's
            // folder, or read a world that is being torn down.
            if (city == CityTick.Running) _carto.DrainPending();
            else _carto.CancelPending();

            if (city == CityTick.NoCity)
            {
                // Hold the interval timers at "now" so the first auto-export and
                // first map refresh after load fire ~IntervalMinutes later
                // instead of immediately.
                _lastExportUtc = DateTime.UtcNow;
                _lastMapRefreshUtc = DateTime.UtcNow;
                return;
            }

            // First tick of a loaded save (also covers a fresh new city). Forces
            // an export this tick so the snapshot reflects freshly-loaded state.
            // LoadedCity has just dropped the previous city's folder, so until an
            // export succeeds nothing below knows a folder to touch.
            bool saveLoadTransition = city == CityTick.JustLoaded;

            // Clear the Ghostwriter chat history on the save-load edge. A
            // fresh save (or a new city) is a different city's context — the
            // previous conversation would reference state that no longer
            // applies. Wipe once per edge.
            if (saveLoadTransition)
            {
                _promptUI?.ClearChatHistory("save-load edge");
                // Re-arm the quickstart signal: a still-un-bootstrapped city
                // loaded this edge gets its flash/banner back even if dismissed
                // last session. The recompute reads settings.json once Export
                // has set LastExportedCityDir.
                _promptUI?.NotifySaveLoadEdge();
                // The diff baseline belongs to whatever was loaded before this
                // edge. Drop it so this load's first snapshot carries no diff
                // instead of one against a different city or an earlier save.
                _diff.Reset();
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool hotkey = Input.GetKeyDown(KeyCode.E) && ctrl && shift;

            bool intervalElapsed = settings.IntervalMinutes > 0
                && (DateTime.UtcNow - _lastExportUtc).TotalMinutes >= settings.IntervalMinutes;

            if (hotkey || intervalElapsed || saveLoadTransition)
            {
                // The first export of a load is the save-load one even when it
                // took a second attempt: it opens the session and requests a new
                // city's first map.
                string trigger = Mod.LastExportedCityDir == null ? "save-load"
                    : (hotkey ? "hotkey" : "interval");
                // Before the attempt, so one that throws uses up the interval
                // too. Otherwise it would be retried every tick, and each
                // failure is an error dialog in the player's face.
                _lastExportUtc = DateTime.UtcNow;
                try
                {
                    Export(triggeredBy: trigger);
                    // Refresh clock.json now rather than waiting up to
                    // ClockWriteIntervalSec, so its `latest_snapshot` pointer
                    // (#45) names the file we just wrote from the moment it
                    // exists. The heartbeat below still runs on its own cadence.
                    WriteClockFile();
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Export failed.");
                    string next = settings.IntervalMinutes > 0 ? $"in {settings.IntervalMinutes}m" : "on the hotkey only";
                    _log.Info($"Export ({trigger}) failed; next attempt {next}. City folder in use: {Mod.LastExportedCityDir ?? "(none until an export of this load succeeds)"}");
                }
            }

            // In-world clock heartbeat — see ClockWriteIntervalSec. Placed after
            // the export so a save-load tick has already pointed
            // Mod.LastExportedCityDir at the current city before we write. If that
            // export failed there is no folder, and all three calls do nothing.
            if ((DateTime.UtcNow - _lastClockWriteUtc).TotalSeconds >= ClockWriteIntervalSec)
            {
                _lastClockWriteUtc = DateTime.UtcNow;
                WriteClockFile();
                _namingRequests.Process();
                ChirpRequests.Process();
            }

            // Continual spatial-map refresh on its own slow cadence (separate
            // from the snapshot interval above). Opt-in via Settings; queues a
            // Carto export — which regenerates map.png and the processed chunks
            // — so the map tracks construction and terraforming as the city
            // grows. RequestCartoExport self-guards on Carto availability, a
            // known city dir, and an already-pending export, so the worst case
            // here is a no-op. The timer advances regardless so a transient
            // skip (e.g. a refresh still pending) doesn't tighten the cadence.
            if (settings.MapRefreshEnabled
                && settings.MapRefreshMinutes > 0
                && (DateTime.UtcNow - _lastMapRefreshUtc).TotalMinutes >= settings.MapRefreshMinutes)
            {
                _lastMapRefreshUtc = DateTime.UtcNow;
                _log.Info($"Map auto-refresh interval elapsed ({settings.MapRefreshMinutes}m); requesting Carto export.");
                RequestCartoExport(automatic: true);
            }
        }

        // Current in-world calendar date, matching what the player sees on the
        // CS2 HUD. See IngameCalendar for why TimeSystem.GetCurrentDateTime()
        // can't be used for this.
        DateTime CurrentIngameDate()
        {
            if (_timeSystem == null) return DateTime.MinValue;
            return IngameCalendar.ToDate(_timeSystem.year, _timeSystem.normalizedDate, _timeSystem.normalizedTime);
        }

        // Writes <cityDir>/clock.json with the current in-world date — a small,
        // frequently-refreshed heartbeat the storyteller reads to get the
        // authoritative "now" for event-deadline math, rather than trusting the
        // possibly-stale snapshot.captured_at_ingame. Best-effort: a transient
        // write failure (file locked by a viewer, etc.) just skips this tick.
        //
        // Lives at the city root, NOT under a canon-managed subdir, so the
        // PromptUISystem canon FileSystemWatcher ignores it — a 10 s rewrite
        // cadence would otherwise thrash the canon-tree rescan.
        void WriteClockFile()
        {
            string cityDir = Mod.LastExportedCityDir;
            if (string.IsNullOrEmpty(cityDir) || _timeSystem == null) return;
            try
            {
                DateTime now = CurrentIngameDate();
                var payload = new
                {
                    in_world_date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    in_world_datetime = now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    updated_at_utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    // Instance pointers (#45). The storyteller reads clock.json
                    // first on every opener; carrying these here saves it the
                    // two directory-listing round-trips it would otherwise
                    // spend resolving "the latest snapshot" and "the open
                    // session" before it can read either.
                    latest_snapshot = LatestSnapshotPointer(cityDir),
                    open_session = CityPointers.ResolveOpenSession(cityDir),
                    bootstrapped = CityPointers.ResolveBootstrapped(cityDir),
                };
                File.WriteAllText(
                    Path.Combine(cityDir, "clock.json"),
                    JsonConvert.SerializeObject(payload, Formatting.Indented));
            }
            catch (Exception ex)
            {
                _log.Warn($"Clock file write failed: {ex.Message}");
            }
        }

        // clock.json's `latest_snapshot`. Normally answered from the filename
        // Export just wrote — the retention window can hold ~2,000 snapshots at
        // a 5-minute cadence, and listing that directory every 10 s to
        // rediscover a name we already know would be pure waste. Falls back to
        // a scan when we haven't exported for this city yet in this CS2 run
        // (or an export threw before writing), which is the only case where the
        // latch can't be trusted.
        string LatestSnapshotPointer(string cityDir)
        {
            if (_latestSnapshotRel != null
                && string.Equals(_latestSnapshotCityDir, cityDir, StringComparison.OrdinalIgnoreCase))
            {
                return _latestSnapshotRel;
            }
            return CityPointers.ResolveLatestSnapshot(cityDir);
        }

        // 0.7 — Replaced the empty `citizens_sample` placeholder with a
        // real per-citizen sample (up to CitizensSampleMaxSize entries).
        // Always includes every Followed citizen, fills the rest with a
        // uniform random sample of resident citizens. Each entry carries
        // name, age band, education, gender, happiness, home district,
        // workplace, school, plus followed/is_criminal flags. Households'
        // wealth tier is deferred — needs a CitizenHappinessParameterData
        // singleton join we don't do yet. See docs/snapshot-schema.md.
        const string SchemaVersion = "0.13";

        // What Export needs back from BuildSnapshot besides the JSON itself.
        struct BuiltSnapshot
        {
            public string Id;
            public string Json;
            public string CityName;
            public int CitizensTotal;
            public int OutsideConnections;
            public int WaterSources;
            public SnapshotFacts Facts;   // the next diff's baseline, once the file is written
        }

        void Export(string triggeredBy)
        {
            // OnUpdate's gate guarantees inGame + cityReady when we get here.
            _diagnostics.RunOnce();
            _mapMetadata.LogOnce();

            BuiltSnapshot snapshot = BuildSnapshot();

            // One city = one folder, even across multiple saves of that city. The
            // canon evolves with the city's lived history; different .cok save files
            // are checkpoints of the same world, not parallel timelines. Per-save
            // story branching is tracked as a future feature (see GitHub issues).
            string citySlug = TextUtils.Slugify(snapshot.CityName) ?? "_unnamed";
            string dir = Path.Combine(EnvPath.kUserDataPath, "ModsData", nameof(CityStoryMod), citySlug);

            MigrateRenamedCityDir(dir, citySlug, snapshot.CityName);

            // New-city detection: latched BEFORE we create the city dir. The
            // first Carto export that completes leaves <dir>/carto/processed/
            // behind (written by CartoProcessor), so its absence here gives
            // "no spatial data for this city yet" semantics that survive
            // across CS2 launches. Checking processed/ rather than carto/
            // matters when an export dies or is held back by CartoExportGuard:
            // Carto creates the bare carto/ dir before doing any work, and
            // keying on that would leave the city without its first export
            // for good.
            // Latch is consumed below to gate the auto-Carto trigger so a
            // mid-session interval export of an already-scaffolded city
            // doesn't re-trigger Carto. Evaluated AFTER the rename migration
            // so a migrated city (which has a populated carto/ from before)
            // doesn't trigger the new-city flow.
            bool isNewCity = !Directory.Exists(Path.Combine(dir, "carto", "processed"));

            Directory.CreateDirectory(dir);
            EnsureCityScaffolded(dir);

            // On the save-load edge, if the player opted into auto-start, drop an
            // open sessions/ stub before writing the snapshot. The agent's
            // open-session "pid" rule picks it up — opening Claude after this
            // lands in a live session without needing /session-start. Skipped if
            // the newest session is still open (the agent will prompt /session-end).
            if (triggeredBy == "save-load" && Mod.Settings != null && Mod.Settings.AutoSessionStartOnSaveLoad)
            {
                string stub = SessionStub.EnsureOpen(dir, DateTime.Now, msg => _log.Warn(msg));
                _log.Info(stub != null
                    ? $"Auto session-start wrote {stub}"
                    : $"Auto session-start skipped: the newest session is still open in {Path.Combine(dir, "sessions")}");
            }

            string snapshotsDir = Path.Combine(dir, "snapshots");
            Directory.CreateDirectory(snapshotsDir);
            string file = Path.Combine(snapshotsDir, $"{snapshot.Id}.json");
            File.WriteAllText(file, snapshot.Json);

            // Only now: the next diff names this snapshot as the one it is
            // compared to, so it has to exist on disk. After a failed write the
            // old baseline stays and the next diff covers the lost export too.
            _diff.SetBaseline(snapshot.Facts);

            // Publish this file as clock.json's `latest_snapshot` (#45). Set
            // only after the write succeeds, so a failed export leaves the
            // previous (still-on-disk) pointer standing rather than naming a
            // file that isn't there.
            _latestSnapshotRel = $"snapshots/{snapshot.Id}.json";
            _latestSnapshotCityDir = dir;

            // Prune snapshots older than the retention window. At a 5-minute
            // cadence a week is ~2,000 files; the agent only ever reads the
            // latest snapshot and the most-recent prior one, and the C# diff
            // works off in-memory state (SnapshotDiff), not old files — so
            // nothing the mod or agent does needs week-old snapshots on disk.
            int pruned = SnapshotRetention.Prune(
                snapshotsDir, SnapshotRetention.DefaultRetentionDays, DateTime.UtcNow, msg => _log.Warn(msg));
            if (pruned > 0)
                _log.Info($"Snapshot cleanup: removed {pruned} snapshot(s) older than {SnapshotRetention.DefaultRetentionDays} days.");

            Mod.City.Exported(dir);

            _log.Info($"Exported snapshot ({triggeredBy}): citizens_total={snapshot.CitizensTotal}, outside_connections={snapshot.OutsideConnections}, water_sources={snapshot.WaterSources} -> {file}");

            // First-Carto-on-new-city auto-trigger. The agent's founding
            // prompt needs spatial context (map footprint, starting roads,
            // outside connections, eventually elevation) to ask the player
            // a meaningful question about the story to be told. Without
            // this, the storyteller's first run sees only the snapshot's
            // city stats — which are essentially zero at t=0.
            //
            // Gated on the save-load edge so we don't fire mid-session if a
            // hypothetical future flow surfaces a fresh city dir during play.
            // Gated on isNewCity so re-loading an established city doesn't
            // re-run Carto (the storyteller-window button covers that case).
            if (triggeredBy == "save-load" && isNewCity && CartoBridge.IsAvailable)
            {
                _log.Info("No processed Carto data for this city yet; auto-triggering first Carto export for storytelling context.");
                RequestCartoExport(automatic: true);
            }

            // Otherwise: Carto exports are NOT on the snapshot cadence —
            // the pipeline is synchronous, main-thread-only (ECS), and grows
            // linearly with city size. The player triggers refreshes manually
            // via the Refresh map button in the storyteller window. See
            // RequestCartoExport.

            // Active events (#38): flag the autonomous loop to run
            // /events-resolve on the next tick. ActiveEventsSystem handles
            // the actual dispatch, gating on Settings.ActiveEventsEnabled
            // and the presence of any `status: open` events to scan. This
            // is fire-and-forget — the export call doesn't wait on it.
            World.GetExistingSystemManaged<ActiveEventsSystem>()?.QueueResolveRun();
        }

        // Reads the live city into one snapshot and serializes it.
        BuiltSnapshot BuildSnapshot()
        {
            int citizensTotal = _city.Citizens.CalculateEntityCount();
            string cityName = string.IsNullOrEmpty(_cityConfig.cityName) ? null : _cityConfig.cityName;
            string ingameDate = CurrentIngameDate().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            object map = _mapMetadata.Read();
            CityStats stats = _cityStats.Read();

            // Bulk geometry (district polygons, building polygons) lives in
            // carto/processed/. Snapshot collects only the temporal-signal
            // data that has no Carto counterpart: city stats, demographics,
            // zone counts, outside_connections, water_sources, per-district
            // zone counts (for subdivision detection), and CustomName-tagged
            // building churn (for "Inger Brevik Elementary opened" signals).
            DistrictIndex districts = _city.BuildDistrictIndex();
            object demographics = _citizens.CollectDemographics();
            Dictionary<string, int> zoneCounts = _buildings.CollectZoneCounts();
            NamedEntities named = _namedEntities.Collect();
            Dictionary<string, Dictionary<string, int>> districtZones = _buildings.CollectDistrictZones(districts);
            Dictionary<string, NamedBuilding> namedBuildings = _buildings.CollectNamedBuildings(districts);
            Dictionary<string, BuildingFingerprint> allBuildings = _buildings.CollectAllBuildings(districts);
            object pollution = _pollution.Collect(districts);
            object landValue = _landValue.Collect(districts);
            object crime = _citizens.CollectCrimeByDistrict(districts);
            object tourists = _citizens.CollectTourists(districts);
            object education = _services.CollectEducation(districts);
            object civicBuildings = _services.CollectCivicBuildings(districts);
            object citizensSample = _citizens.CollectCitizensSample(districts, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            object churn = _cityStatistics.ReadChurnStats();
            object social = _cityStatistics.ReadSocialStats();
            object budget = _cityStatistics.ReadBudgetStats();
            object loadedMods = LoadedModsCollector.Collect();

            // Elections peer mod (#43). Null Reading when Elections isn't
            // installed or hasn't created its state yet — the `politics` block
            // and diff then stay null, same contract as map.* / pollution.
            ElectionsBridge.Reading politicsReading =
                ElectionsBridge.TryRead(EntityManager, e => _city.Names.GetRenderedLabelName(e), _log);
            object politics = politicsReading?.Block;
            PoliticsSummary politicsSummary = politicsReading != null ? politicsReading.Diffable : default;

            // InfoLoom peer mod (#31). Fills the previously-empty `trade` block
            // and a new top-level `labor` block (workforce by education level +
            // age-band demographics) when InfoLoomTwo is loaded. Null Reading
            // when it isn't installed or hasn't initialized — `trade` then falls
            // back to empty arrays and `labor` stays null, same contract as
            // politics / map.*. Read reflectively (InfoLoomBridge).
            InfoLoomBridge.Reading infoLoom = InfoLoomBridge.TryRead(World, _log);
            object trade = infoLoom?.Trade
                ?? (object)new { imports = new object[0], exports = new object[0] };
            object labor = infoLoom?.Labor;
            DateTime currentIngameDate = CurrentIngameDate();

            long unixTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string snapshotId = FormattableString.Invariant($"snapshot-{unixTs}");

            // Diff is null on the first snapshot after a save load (no prior to
            // compare against); populated thereafter.
            var facts = new SnapshotFacts
            {
                SnapshotId = snapshotId,
                IngameDate = currentIngameDate,
                ZoneCounts = zoneCounts,
                DistrictZones = districtZones,
                NamedBuildings = namedBuildings,
                AllBuildings = allBuildings,
                OutsideConnections = named.OutsideConnectionRefs,
                WaterSources = named.WaterSourceRefs,
                Politics = politicsSummary,
            };
            object diff = _diff.CompareToBaseline(facts);

            var snapshot = new
            {
                schema_version = SchemaVersion,
                mod_version = typeof(Mod).Assembly.GetName().Version.ToString(),
                snapshot_id = snapshotId,
                session_id = Mod.SessionId,
                session_started_at_utc = Mod.SessionStartedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                captured_at_utc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                captured_at_ingame = ingameDate,

                // v0.11 (#39) — code mods CS2 reports as enabled. The storyteller
                // cross-references `mods.loaded[].id` against the shipped
                // `mod-effects.md` registry: any matching entry describes how that
                // mod bends storyteller-relevant gameplay (population scale, aging
                // bands, services, or whole new systems like Elections), and that
                // description is a hard grounding input alongside the snapshot.
                mods = new { loaded = loadedMods },

                // v0.11 (#43) — civic/political state from the Elections peer
                // mod, read reflectively (ElectionsBridge). Null when Elections
                // isn't installed or hasn't initialized. Campaign stage,
                // schedule, parties, candidates (real citizens), poll/result
                // tallies, legislation, and scandal signals. Transitions surface
                // in diff.politics. See docs/snapshot-schema.md and mod-effects.md.
                politics = politics,

                // v0.3 — world identity. The city is the player's; the map is
                // the world the city sits inside. At founding time the agent
                // wants both. Climate fields (lat/lng/temperature/cloudiness/
                // precipitation) plus surface/ground water availability give
                // the storyteller a real geography to anchor canon to.
                map = map,

                city = new
                {
                    name = cityName,
                    population_hud = stats.PopTotal,
                    population_with_move_in = stats.PopWithMoveIn,
                    citizens_total = citizensTotal,
                    money = stats.Money,
                    happiness = stats.Happiness,
                    health = stats.Health,
                    tourists_current = stats.TouristsCurrent,
                    tourists_average = stats.TouristsAverage,
                    attractiveness = stats.Attractiveness,
                    danger_level = stats.DangerLevel,
                    milestone_level = stats.MilestoneLevel,
                    xp = stats.Xp,
                    zones = zoneCounts,
                    churn = churn,
                    social = social,
                    budget = budget,
                },

                // v0.4 — per-district + city-wide air/ground/noise averages,
                // sampled at building positions and binned by CurrentDistrict.
                // The direct cell-grid is in CS2's coordinate system; building
                // positions are the simplest place-where-people-live proxy.
                pollution = pollution,

                // v0.6 — per-district land_value via LandValueSystem's cell
                // grid sampled at every building position.
                // v0.8 — crime switched from CrimeProducer.m_Crime (saturated
                // per-building accumulator with no spatial signal) to a count
                // of active resident criminals binned by home district.
                land_value = landValue,
                crime = crime,

                // v0.10 — per-district tourist density (#34). Where the city's
                // visitors actually are, binned by CurrentDistrict. Tourists are
                // filtered out of citizens_sample, so this is the only spatial
                // signal on them. `city.total` is the walked tourist count (may
                // differ from city.tourists_current, a separate TouristSystem
                // metric).
                tourists = tourists,

                // v0.2: districts[], buildings[], roads[], other_named[] are
                // no longer emitted — they live in carto/processed/ as
                // storyteller-facing markdown. outside_connections and
                // water_sources stay (Carto doesn't surface those).
                outside_connections = named.OutsideConnections,
                water_sources = named.WaterSources,

                // v0.7 — sampled per-citizen detail. Up to CitizensSampleMaxSize
                // entries; always includes every Followed citizen, fills the
                // rest with a uniform random sample of other residents
                // (seeded by the export's unix timestamp for reproducibility).
                // Tourists, commuters, moving-away, and dead citizens are
                // filtered out at the source.
                citizens_sample = citizensSample,

                // Per-district zone counts. Same shape as city.zones but
                // keyed by district name (matching Carto chunks). Backs the
                // diff.district_zone_deltas signal for subdivision detection.
                district_zones = districtZones,

                demographics = demographics,
                diff = diff,

                // v0.12 (#31) — trade flows + labor detail from the InfoLoom
                // peer mod (InfoLoomBridge). `trade` was always-empty before;
                // now carries per-resource imports/exports with daily amounts
                // and buy/sell costs when InfoLoom is loaded (empty arrays
                // otherwise). `labor` (workforce by education level +
                // unemployment + age-band demographics) is null when InfoLoom
                // isn't present. Gated for the storyteller behind the "infoloom"
                // integration id (see template/CLAUDE.md "Peer-mod integration
                // gate" and mod-effects.md).
                trade = trade,
                labor = labor,

                // v0.9 — service capacity/utilization. Education: per-school
                // enrollment vs. capacity (the "build a new school" signal) plus a
                // city-wide rollup by tier. civic_buildings: the namable
                // city-service roster (#40) — id, label, category, district, and
                // whether it already carries a custom name. Other services
                // (healthcare beds, etc.) slot in beside these as they're added.
                services = new { education = education, civic_buildings = civicBuildings },
            };

            return new BuiltSnapshot
            {
                Id = snapshotId,
                Json = JsonConvert.SerializeObject(snapshot, Formatting.Indented),
                CityName = cityName,
                CitizensTotal = citizensTotal,
                OutsideConnections = named.OutsideConnections.Count,
                WaterSources = named.WaterSources.Count,
                Facts = facts,
            };
        }

        // City-rename detection. If the last export of this loaded game went
        // to a different slug than the current one, the player just renamed
        // their city in-game: move the previous folder forward so the canon,
        // snapshots, and Carto state follow the rename. LoadedCity and
        // CityRename hold the rules for when that is (and isn't) safe; this
        // method turns the outcome into log lines and player-facing alerts.
        void MigrateRenamedCityDir(string dir, string citySlug, string cityName)
        {
            string previousDir = Mod.LastExportedCityDir;
            CityRenameResult rename = Mod.City.FollowRename(dir, cityName);

            switch (rename.Outcome)
            {
                case CityRenameOutcome.Migrated:
                    _log.Info($"City renamed: migrated {previousDir} → {dir}");
                    _promptUI?.ClearChatHistory($"city renamed to '{cityName}'");
                    break;

                case CityRenameOutcome.MoveFailed:
                    _log.Error(rename.Error, $"City rename migration {previousDir} → {dir} failed.");
                    _promptUI?.ShowAlert(
                        $"Could not migrate '{Path.GetFileName(previousDir)}' to '{citySlug}' after rename: {rename.Error.Message}. "
                        + "Previous content remains in the old folder; new exports will land in the new one.");
                    break;

                case CityRenameOutcome.TargetExists:
                    string previousName = Path.GetFileName(previousDir);
                    _log.Warn(
                        $"City renamed to '{cityName}' but target folder '{dir}' already exists. "
                        + "Skipping migration to avoid clobbering existing content. "
                        + $"Previous folder: {previousDir}");
                    _promptUI?.ShowAlert(
                        $"City renamed to '{cityName}', but a folder for that name already exists. "
                        + $"Previous content stays at '{previousName}/'; new exports will land in '{citySlug}/'. "
                        + "Merge or delete one of the folders manually to consolidate.");
                    break;
            }
        }

        // Queues a Carto export for the next tick. Called from PromptUISystem
        // when the player clicks Refresh map in the storyteller window
        // (automatic: false), and from the new-city, map auto-refresh, and
        // slash-command triggers (automatic: true), which CartoExportGuard
        // may hold back — see CartoExportRunner.Request.
        public void RequestCartoExport(bool automatic) => _carto.Request(automatic);

        // Syncs the city dir with the embedded template/ tree. Unlike the old
        // one-shot scaffolder, this runs on every export and migrates
        // unmodified template files forward when the template evolves. Files
        // the player has edited are left alone — see TemplateScaffolder for
        // the full per-file decision tree.
        const string ResourcePrefix = "template/";

        void EnsureCityScaffolded(string cityDir)
        {
            var asm = typeof(Mod).Assembly;
            var files = new List<TemplateScaffolder.TemplateFile>();
            foreach (string resourceName in asm.GetManifestResourceNames())
            {
                if (!resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                string relative = resourceName.Substring(ResourcePrefix.Length);
                byte[] content;
                using (Stream src = asm.GetManifestResourceStream(resourceName))
                using (var ms = new MemoryStream())
                {
                    src.CopyTo(ms);
                    content = ms.ToArray();
                }
                files.Add(new TemplateScaffolder.TemplateFile
                {
                    RelativePath = relative,
                    Content = content,
                });
            }

            var result = TemplateScaffolder.Sync(cityDir, files);
            int touched = result.Added + result.Updated;
            if (touched > 0 || result.Divergent.Count > 0)
            {
                _log.Info(
                    $"Template sync: added={result.Added} updated={result.Updated} "
                    + $"unchanged={result.Unchanged} divergent={result.Divergent.Count} "
                    + (result.Divergent.Count > 0 ? $"[divergent: {string.Join(", ", result.Divergent)}]" : "")
                );
            }
        }
    }
}
