# Snapshot schema (v0.13)

The mod's `ExportSystem` emits JSON snapshots into each city's folder. The storytelling agent (running in the same folder, via `StorytellerDispatcher` or any Claude session opened against that folder) ingests them, diffs successive snapshots, and turns observed changes into characters, companies, places, and events.

This document defines the contract. The mod is the producer; the agent is the consumer. Both ship inside CityStoryMod, but the producer/consumer split is real and stays useful.

## File naming and location

```
%LOCALAPPDATA%\..\LocalLow\Colossal Order\Cities Skylines II\ModsData\CityStoryMod\<city-slug>\snapshots\snapshot-<unix-ts>.json
```

- One file per snapshot.
- `<unix-ts>` = UTC unix seconds at capture. Monotonic ordering on the filesystem.
- Snapshots are full state, not deltas. The agent diffs.
- The mod never rewrites a past snapshot, and deletes snapshots older than 7 days after each export (`Snapshot/SnapshotRetention`). Anything worth keeping longer belongs in canon.

## Design principles

1. **Full state, not deltas.** Every snapshot describes the city's complete current state for the fields it knows about. The agent computes diffs between successive snapshots.
2. **Stable entity IDs.** Districts, companies, sampled citizens, and notable buildings each carry a stable `id` (CS2 ECS entity index + version) so the agent can track the same entity across snapshots.
3. **Null means "not implemented yet."** Empty arrays and `null` values are valid and explicit — they signal "this field is in the schema but the mod hasn't filled it in this version." The agent should treat `null` and missing keys the same.
4. **`schema_version` gates breaking changes.** Additive changes (new fields, new nested objects) don't bump the version. Renames, removals, or semantic shifts do.
5. **JSON keys are `snake_case`.** Matches typical Python/agent tooling. The mod is the C# side, so this is a translation at serialization time.

## v0.2 split — snapshot vs Carto chunks

Spatial geometry and per-district building lists are NOT in the snapshot. Those live in `carto/processed/index.md` and `carto/processed/districts/<slug>.md`, produced by `CartoProcessor` from Carto's raw GeoJSON exports. The snapshot owns city stats, demographics, trade, diffs, and the small entity classes Carto doesn't cover (outside connections, water sources). The agent reads both surfaces for different purposes.

## v0.3 — world identity, road network, terrain

Adds:
- **`map.*`** block in the snapshot. The map is the world the city sits inside; the city is the player's project on that world. At founding time the agent wants both.
- **`carto/processed/roads.md`** chunk + **Road network** + **Map footprint** sections in `carto/processed/index.md` — emitted by an expanded CartoProcessor reading Carto's Network and MapTile features.
- **First-Carto-on-new-city auto-trigger** — when a new city dir is scaffolded, ExportSystem fires Carto immediately so the storyteller has spatial context the first time it runs against the dir.
- (Future) `carto/processed/elevation.md` and `carto/processed/water.md` from Carto's Elevation and Depth GeoTIFFs.

## v0.4 — friction signals

The top-3 from the [snapshot fields wishlist](https://github.com/williamlang/city-storytelling-mod/issues/18). Each one hands the storyteller a different kind of friction that the agent otherwise had to invent.

- **`pollution`** (top-level) — air, ground, noise. Sampled at every building position via the corresponding `Game.Simulation.*PollutionSystem`, binned by `CurrentDistrict`. Provides per-district averages and a city-wide average. Drives class stories, NIMBY fights, lawsuits, health scandals: "Birchwood's complaints are 70% noise" becomes writeable.
- **`city.churn`** — births / deaths / move-ins / move-aways per day. Read via `ICityStatisticsSystem.GetStatisticValue` against the `BirthRate`, `DeathRate`, `CitizensMovedIn`, `CitizensMovedAway` statistic types. Each is a Daily collection — diff across snapshots for period totals.
- **`diff.building_churn`** — per-district demolition + construction counts (per zone-type), separate from the existing net `district_zone_deltas`. Stories about displacement and gentrification need to know that 6 residential lots were torn down AND 4 built, not just that the net was -2.

Per-district churn (immigration/deaths by district) is deferred — CS2's stats API exposes only city-wide rolls. Surfacing per-district would require sampling citizens by home district between snapshots.

## v0.5 — social conditions, budget, and "why people leave"

The "easy wins" tier from #18 — every field here is a single `ICityStatisticsSystem.GetStatisticValue` call, all city-wide.

- **`city.social`** — `homeless_count`, `unemployed_count`, `crime_count`, `crime_rate`. Classic neighborhood-pressure signals; pair with the existing per-district `pollution` and `district_zones` for spatial inference.
- **`city.budget`** — `income_daily` and `tax_residential`, both verified against multi-day live data. `city.money` already carries the running balance, so the agent can compute net flow per period from those two fields plus the previous snapshot's money.
  - **Known gap:** `expense_daily`, `tax_commercial`, `tax_industrial`, `tax_office` were dropped from the schema before shipping — they all returned `0` against `parameter=0` on cities with active commercial/industrial buildings and known-negative net cash flow. Those `StatisticType` slots almost certainly need a non-zero `parameter` to roll up correctly (sub-category sums, the same way `MovedAwayReason` is keyed by the reason enum). Tracked in [#28](https://github.com/williamlang/city-storytelling-mod/issues/28).
- **`city.churn.moved_away_by_reason`** — citizens leaving, broken down by the eight `Game.Agents.MoveAwayReason` enum values: `not_happy`, `no_money`, `no_suitable_property`, `no_adults`, plus the three tourist variants and `trip_need_not_moved_in`. The sleeper hit — the agent can write "people are fleeing the Yards over the noise" with data backing it.

Per-district crime and land value are deferred to v0.6 — both follow the pollution sampling pattern (sample at building positions, bin by district) and pair well as a single batch.

## v0.6 — per-district land value and crime

Two new top-level blocks, shipped together because they share the same per-building → bin-by-district sampling loop. They pair with per-district `pollution` to localize friction signals the storyteller otherwise has to invent.

- **`land_value`** — per-district + city-wide averages of `LandValueCell.m_LandValue`, sampled at every building position via the same `CellMapSystem<T>` pattern that backed pollution in v0.4. Drives "this is where the money lives" / "the bottom fell out of this district" stories.
- **`crime`** — *(v0.6 shape reworked in v0.8; see below.)* Originally per-district + city-wide averages of `Game.Buildings.CrimeProducer.m_Crime`. That sensor turned out to saturate everywhere on a real city (essentially every building carries `CrimeProducer`, and `m_Crime` is a monotonically-climbing accumulator), so it produced no spatial signal. v0.8 swapped it for an active-criminal count.

`land_value` returns `null` if its cell grid hasn't allocated yet (fresh save before sim has run).

## v0.7 — per-citizen sample

Replaces the empty `citizens_sample[]` placeholder with a real sample. Each export captures up to `CitizensSampleMaxSize` (currently 30) resident citizens. The selection strategy is:

1. **Every `Game.Citizens.Followed` citizen is always included.** These are the citizens the player has explicitly opted into tracking via the in-game UI — they're the ones the storyteller is most likely to anchor canon around, so dropping them would defeat the purpose of the sample.
2. **Remaining slots are filled with a uniform random sample** of other residents, seeded by the export's unix timestamp. Same snapshot file always reproduces the same sample (debuggable); successive snapshots rotate over time (the storyteller sees fresh faces).

Non-residents are filtered out at the source: tourists (`CitizenFlags.Tourist`), commuters (`CitizenFlags.Commuter`), citizens with `MovingAwayReachOC`, members of `TouristHousehold` / `CommuterHousehold`, and dead citizens (`HealthProblemFlags.Dead`).

Per-entry fields:

| Field | Source | Notes |
|---|---|---|
| `id` | Entity index/version | Stable across snapshots within a save. |
| `name` | `NameSystem.GetRenderedLabelName(citizen)` | CS2's rendered display name. |
| `gender` | `Citizen.m_State & CitizenFlags.Male` | `"male"` / `"female"`. |
| `age` | `Citizen.GetAge()` | `"child"` / `"teen"` / `"adult"` / `"elderly"`. |
| `education` | `Citizen.GetEducationLevel()` | `"uneducated"` → `"highly_educated"` (5-tier `CitizenEducationLevel`). |
| `happiness` | `Citizen.Happiness` | 0–100; average of `m_WellBeing` and `m_Health`. |
| `home_district` | `HouseholdMember.m_Household` → `PropertyRenter.m_Property` → `CurrentDistrict` | `null` if homeless w/ no temp home, or building outside any district. |
| `workplace` | `Worker.m_Workplace` (resolved via `PropertyRenter` when present) | Rendered name of the company / building. `null` for unemployed, students, retirees. |
| `school` | `Game.Citizens.Student.m_School` | Rendered name; `null` if not a student. |
| `followed` | `HasComponent<Followed>` | `true` if the player has clicked "follow" on this citizen. |
| `is_criminal` | `HasComponent<Criminal>` | `true` while actively flagged as a criminal. |

**Wealth / household money is deferred.** Computing it correctly needs a `CitizenHappinessParameterData` singleton + the household's `Resources` dynamic buffer, which is a bigger join than the others. The current schema's `city.social.unemployed_count` + `city.budget` already give a city-wide picture; per-citizen wealth is still queued.

## v0.8 — crime sensor swap

Replaces the v0.6 building-side `CrimeProducer.m_Crime` averaging with an active-criminal **count** binned by home district. First real-data snapshot from Halverson Crossing (4.6k pop, 4 reported crimes city-wide) showed the old reading was useless: ~all buildings carry `CrimeProducer`, the `m_Crime` accumulator climbs monotonically regardless of district, and Pine Quarter and The North Yards came back at 845 / 793 — visually identical despite very different in-game character.

The new `crime` block walks the citizen query, finds residents carrying `Game.Citizens.Criminal`, applies the same resident filter as `citizens_sample` (skips tourists, commuters, moving-away, dead), and bins by the home building's `CurrentDistrict`. The city-wide field stays an unfiltered count of active resident criminals — distinct from `city.social.crime_count` (CS2's `CrimeCount` statistic), which tracks reported crime over the stats window.

Shape changed from `{ city: { average }, samples, by_district: { name: { average, samples }}}` to `{ city: { active_criminals }, by_district: { name: { active_criminals }}}`. The agent reading old snapshots will see the field name unchanged but the inner key shift — the `schema_version` bump from 0.7 → 0.8 gates this.

## v0.9 — service capacity (education)

Populates the previously-empty `services` block with the first capacity/utilization sensor: **`services.education`**. Per-school enrollment vs. capacity is the single most legible "build/expand a service" signal — a school at or over capacity, or a tier with no seats at all, is an event the storyteller can act on without inventing numbers (which it had been doing, since nothing in the snapshot carried capacity).

Sources, verified against `Game.dll`:
- **`Game.Buildings.School`** marks a school *building instance* (the query).
- **`PrefabRef` → `Game.Prefabs.SchoolData`** carries `m_StudentCapacity` (max) and `m_EducationLevel` (the tier the school grants, 1–4 on the same scale as `CitizenEducationLevel`).
- **`Game.Buildings.Student`** is a per-building `DynamicBuffer` of enrolled citizens; its `Length` is current enrollment — no citizen scan needed.

Shape:
```jsonc
"education": {
  "city": {
    "schools": 3, "enrolled": 612, "capacity": 700, "utilization": 0.87,
    "by_tier": {
      "elementary": { "schools": 1, "enrolled": 139, "capacity": 650, "utilization": 0.21 },
      "secondary": { "schools": 1, "enrolled": 514, "capacity": 1750, "utilization": 0.29 },
      "higher_education": { "schools": 1, "enrolled": 94, "capacity": 10000, "utilization": 0.01 }
    }
  },
  "schools": [
    { "name": "Iries Skene Elementary School", "district": null, "tier": "elementary",
      "education_level": 1, "enrolled": 139, "capacity": 650, "utilization": 0.21 }
  ]
}
```
`tier` collapses CS2's school types into the three capacity pools the game itself uses — `elementary`, `secondary` (high school), and `higher_education` (college + university). The mapping is `education_level` 1 → elementary, 2 → secondary, ≥3 → higher_education. The raw `education_level` byte is also emitted per school and is authoritative. `utilization` is `enrolled / capacity` (null when capacity is 0). `services.education` itself is `null` when the city has no schools yet.

**Read `by_tier`, not the city-wide top line, for the "build a school" signal.** Higher-ed assets carry very large capacities (often 10,000), so a city-wide `utilization` mixing them with a near-full elementary reads artificially low. Per-tier utilization is the honest signal — a `secondary` pool at 0.95+ with no other high school is the event. The same `{ enrolled/patients, capacity, utilization }` shape is intended to extend to healthcare and other capacity-bound services beside `education`.

### `services.civic_buildings` + the naming return channel (#40)

`services.civic_buildings` is the roster of namable city-service buildings — each `{ id, name, category, prefab_name, district, has_custom_name }`. It's built from `CityServiceUpkeep` + `Building`, **excluding** `ServiceUpgrade` (upgrades/extensions), owned sub-buildings (`Owner`), and `OutsideConnection`. That last exclusion matters: the game tags commute-out higher-education access points (neighbouring towns, ~10k "capacity") with `Game.Buildings.School` + `SchoolData`, so without it both `education` and the roster would report phantom universities the player never placed. The same `OutsideConnection` guard is on the education school query.

`category` is component-derived for the common services (education/health/fire/police/garbage/park) and prefab-name-derived for the rest (power/water/deathcare/transit/…), with `prefab_name` always included so an `other` is still identifiable.

**Write path — first time the mod mutates game state.** The agent gives the `has_custom_name: false` buildings real names that appear *in-world*. It writes `naming-requests.json` at the city root — a JSON array of `{ "id", "name" }` keyed by `civic_buildings[].id` — and the mod, on its ~10s clock heartbeat, applies each via the game's own `Game.UI.NameSystem.SetCustomName` (adds the serializable `CustomName` component, so it persists across save/load, same as a manual player rename), writes `naming-results.json` (per-id `applied`/`skipped`/`error`), and deletes the request file. Ids are resolved against the *live* civic-building set, so only real civic buildings can be renamed and a stale id (entity index+version isn't stable across save/load) reports `skipped` rather than misfiring. Blank name clears a name.

### `pollution` — residential split + located noise (v0.9)

The original per-district pollution average sampled the grid value *at every building*, which is the ambient level **at that building** — so an industrial district read enormous because the plant is loud at the plant, and the storyteller mistook source self-noise for resident suffering and blamed distant buildings. v0.9 makes attribution honest, additively (existing flat `air/ground/noise` keys unchanged):

- **`residential` sub-block** on `city` and each `by_district[d]` — the same averages over `ResidentialProperty` buildings only, i.e. what homes actually experience. `null` where no residential was sampled. This is the real NIMBY signal; the top-level average is not.
- **`noise_hotspots`** — top-8 residential buildings by experienced noise (the affected homes), each with name, district, and recentered `(x, y)`.
- **`noise_sources`** — top-8 *non-residential* buildings by ambient noise (the likely producers), each with name, `type`, district, and `(x, y)`.

Coordinates are converted game-world → recentered frame (`MapCoords` inverse) so they pin like carto-chunk coordinates. The agent is instructed to write a noise story only when a source's `(x, y)` is near a hotspot's — proximity is checkable, so it stops blaming a loud building that's nowhere near housing.

## v0.10 — per-district tourist density (#34)

Adds a top-level **`tourists`** block. Until now the snapshot carried only city-wide tourist totals (`city.tourists_current`, `tourists_average`, `attractiveness`) and the `moved_away_by_reason` breakdown — and tourists are deliberately filtered *out* of `citizens_sample` (residents only). So spatially, visitors were invisible: "312 tourists this season" with no signal on *where*. That's a real gap for tourism-driven cities (a ski town in winter, a coastal resort in summer, a convention district).

Sources, verified against `Game.dll`:
- **`CitizenFlags.Tourist`** on `Citizen.m_State` selects the visitor set (same flag the resident filters exclude).
- **`Game.Citizens.CurrentBuilding`** → `m_CurrentBuilding` is the building the tourist is currently in; binned by that building's `CurrentDistrict`. Same per-entity → bin-by-district pattern as `pollution` / `land_value` / `crime`.

Shape:
```jsonc
"tourists": {
  "city": { "total": 312 },          // walked count of live CitizenFlags.Tourist citizens
  "by_district": {
    "Old Town":         { "count": 187 },
    "Pine Quarter":     { "count":  78 },
    "The North Yards":  { "count":   0 }
  }
}
```

`city.total` is the citizen-walk count and can differ from `city.tourists_current` (the game's own `TouristSystem` metric, kept as the headline number); this block is the spatial breakdown, not a replacement. A tourist in transit (no resolvable `CurrentBuilding`, or one outside any district) counts toward `total` but lands in no district, so the `by_district` counts can sum to less than `total`. Drives stories like "Old Town is overrun this season" or "the riverfront can't pull any traffic."

Hotel occupancy and top-attraction visitor counts (issue #34 parts 2–3) build on the same tourist walk and are tracked as follow-ups.

## v0.11 — loaded mods (#39)

Adds a top-level **`mods`** block listing the code mods CS2 reports as enabled this session. The storyteller is calibrated against CS2's *vanilla* mechanics — population scale bands, citizen aging, services, economy. Once a peer mod changes those mechanics, vanilla-grounded narration drifts from what the player actually sees in-game. This block is the generic hook that closes that gap: the snapshot says *what's loaded*; the shipped `template/mod-effects.md` registry says *what each loaded mod does*; the storyteller's grounding rules pick up the matching entries and adjust.

Source: the same reflective-light `GameManager.instance.modManager` walk `CartoBridge` uses to detect Carto. Each enumerated `ModManager.ModInfo` with a loaded assembly contributes one entry; **`id` is the assembly name** — the key the registry matches on. Asset-only mods (props, buildings, maps — no gameplay-mechanic effect) carry no assembly and are omitted: the registry is about mechanics, not content.

```jsonc
"mods": {
  "loaded": [
    { "id": "Carto",      "name": "Carto",      "version": "1.4.2.0" },
    { "id": "CityStoryMod","name": "CityStoryMod","version": "0.4.1.0" },  // we list ourselves too
    { "id": "Elections",  "name": "Elections",  "version": "0.3.0.0" }
  ]
}
```

Sorted by `id`. `name` currently mirrors `id` (CS2's `ModInfo` doesn't cleanly expose the player-facing display name from the loaded assembly); the registry keys on `id`, so this is sufficient. `version` is the assembly version (`null` if unreadable). A mod that only tunes vanilla simulation values (tax curves, growth rates) without adding components still appears here as long as it ships an assembly — the registry handles its effects as prose, not field detection.

## v0.11 — civic politics, via the Elections peer mod (#43)

Adds a top-level **`politics`** block, populated from [ruzbeh0's Elections mod](https://github.com/ruzbeh0/Elections) (assembly `Elections`) when it's installed and has initialized. **`null`** otherwise — same "not implemented / not present" contract as `map.*` or `pollution`. Elections is built-in dramatic structure: a clock (the term), stakes (the result), a cast (candidates), and factions (parties), all of which map onto canon the storyteller already maintains — candidates → `characters/`, parties → `factions/`, results → `events/` + `stories/`, donations/bribery → `secrets/`.

**Read path (`Storyteller/ElectionsBridge.cs`).** The mod carries the whole election in one serializable ECS singleton, `Elections.Components.ElectionState`. The bridge resolves it reflectively (no compile-time dep on `Elections.dll`, same soft-coupling as `CartoBridge`) and reads it via the struct's **public accessor methods** (`GetCandidate(i)`, `GetPartyName(i)`, `GetCandidateTagId(i)`, `HasLegislation(type)`, …) rather than raw fields — the mod's author explicitly versions the field layout, so the accessors are the stable surface. Candidate/mayor **identities come from the game's own `NameSystem`** (the candidates are real citizen entities), not the mod, so names are robust to mod changes. Candidate/party **tag ids** are decoded against a mirrored label table (append-only on the mod's side; an unknown id degrades to `"tag-#N"`).

```jsonc
"politics": {
  "source": "Elections",
  "mod_version": "0.3.0.0",
  "stage": "Voting",                 // None | CandidatesSelected | PollReleased | Voting
  "accelerated_cycle": false,
  "runoff_active": false,
  "schedule": {
    "selection": "2026-03",          // YYYY-MM; null when unset
    "poll": "2026-04",
    "election": "2026-05",
    "mayor_term_year": 2026
  },
  "mayor": {                         // sitting mayor; null before the first is elected
    "name": "Marcus Devereaux",
    "party_index": 1,
    "party": "Reform Slate",
    "tag": "Honest",
    "term_year": 2026,
    "bribe_total": 0                 // > 0 is a corruption signal → secrets/
  },
  "parties": [                       // up to 4; only slots with a (player-editable) name
    { "index": 0, "name": "Civic Trust", "color": "#b16cff", "reputation": 55,
      "consecutive_terms": 1, "wins": 3, "tags": ["Civic Trust", "Pragmatic"] }
  ],
  "candidates": [                    // up to ActiveCandidateCount; real citizens
    { "index": 0, "name": "Lila Conrad", "party_index": 0, "party": "Civic Trust",
      "tag": "Neighborhood Champion", "age_band": "Adult", "education": "Well Educated",
      "work": "Working", "wealth": "Modest income", "support_modifier_percent": 5,
      "donation": 12000, "poll_votes": 1180, "votes": 0,
      "corruption_risk_steps": 0, "negative_softened": false }
  ],
  "poll_undecided": 340,
  "result": {                        // winner_* null until an election concludes
    "winner_index": null,
    "winner_name": null,
    "turnout_requests": 0,
    "turnout_arrivals": 0,
    "outgoing_mayor": null,
    "outgoing_mayor_bribe_total": 0
  },
  "legislation": ["VoterIdentification"],   // enacted ElectionLegislationType names
  "integrity": {                     // scandal-engine signals → secrets/ and arc tension
    "mayor_bribe_total": 0,
    "strict_voting_id_law_passed": false,
    "vote_tampering_active": false,
    "corruption_investigation_active": false
  }
}
```

**`diff.politics`** carries the transitions worth a canon event, present only when Elections was loaded on *both* the current and previous export and something storyworthy changed:

```jsonc
"diff": {
  "politics": {
    "stage": { "from": "PollReleased", "to": "Voting" },
    "new_mayor": { "name": "Marcus Devereaux", "party_index": 1,
                   "from": "Ada Whitlock", "incumbent_party_held": false },
    "election_concluded": { "winner_index": 1, "winner_name": "Marcus Devereaux",
                            "election": "2026-05" }
  }
}
```

`election_concluded` is reported once per election, and its `election` is the date of the election that concluded. `winner_index` and `winner_name` are `null` when the result came and went between two exports. A runoff being called is not a concluded election; the runoff's own result is reported when it comes.

A candidate's `age_band` / `education` / `work` / `wealth` are decoded to the same labels the player sees in the candidate panel (mirroring the mod's `ElectionCandidateProfileUtility`): age is a band (Adult/Elderly, not a year count), `work` is a coarse Working/Non-working/Student reading, `wealth` is the household band (Struggling → Wealthy). `color` is `#rrggbb` from the party's editable color, `null` when unset.

## v0.12 — trade flows + labor detail, via the InfoLoom peer mod (#31)

Populates the long-empty **`trade`** block and adds a new top-level **`labor`** block, both from [bruceyboy24804's InfoLoom mod](https://github.com/bruceyboy24804/InfoLoom) (assembly `InfoLoomTwo`) when it's installed. When InfoLoom isn't loaded, `trade` keeps its empty-arrays shape and `labor` is **`null`** — same "not present" contract as `politics` / `map.*`.

**Read path (`Storyteller/InfoLoomBridge.cs`).** Soft-coupled like `CartoBridge` / `ElectionsBridge` — no compile-time dep on `InfoLoomTwo.dll`. InfoLoom already derives these aggregates; we read its **public ECS systems** rather than re-deriving from raw ECS or tailing its CSV exporter (the exporter is button-triggered from InfoLoom's own Settings, toggle-gated, and self-pruning — unreliable). The systems expose result buffers (`m_Results`, `m_LifecycleDetails`, `m_Totals`) and an accessor (`GetSortedResourceTradeCosts()`) as public members.

**Freshness gotcha:** these systems only recompute while their UI panel is visible (their `OnUpdate` early-returns on `!IsPanelVisible`), so read cold the buffers are stale/zero. The bridge calls the same public recalc methods InfoLoom's own `DataExporter` uses — `RecalculateNow()` / `UpdateDemographics()` / `UpdateAllTradeCosts()`, each of which `.Complete()`s its job inline — after forcing the citywide view (`SelectedDistrict = null`) and restoring the player's prior district selection afterward.

```jsonc
"trade": {                            // empty arrays when InfoLoom absent
  "source": "InfoLoomTwo",
  "mod_version": "1.4.2.0",
  "imports": [                        // resources flowing in, >= 1/day, desc by amount
    { "resource": "Petrochemicals", "amount_per_day": 1820, "buy_cost": 0.0314 }
  ],
  "exports": [                        // resources flowing out, >= 1/day, desc by amount
    { "resource": "Timber", "amount_per_day": 940, "sell_cost": 0.0121 }
  ]
},
"labor": {                            // null when InfoLoom absent
  "source": "InfoLoomTwo",
  "mod_version": "1.4.2.0",
  "workforce": {                      // adults by education level + a city rollup
    "by_education_level": [
      { "level": "Uneducated", "total": 240, "employed": 180, "unemployed": 60,
        "unemployment_rate": 25.0, "employable": 240, "commuting_out": 12,
        "underemployed": 30, "homeless": 4 }
      // PoorlyEducated, Educated, WellEducated, HighlyEducated …
    ],
    "totals": { "level": "Totals", "total": 1400, "employed": 1180, "unemployed": 220,
                "unemployment_rate": 15.7, "employable": 1400, "commuting_out": 64,
                "underemployed": 90, "homeless": 11 }
  },
  "age_distribution": {
    "lifecycle": [                    // the vanilla four bands
      { "band": "Child",   "total": 410, "working": 0, "students": 360,
        "unemployed": 0, "retired": 0,
        "education": { "uneducated": 50, "poorly_educated": 0, "educated": 0,
                       "well_educated": 0, "highly_educated": 0 } }
      // Teen, Adult, Elderly …
    ],
    "totals": { "all_citizens": 2050, "locals": 1900, "tourists": 90, "commuters": 60,
                "students": 520, "workers": 1180, "oldest_citizen_age_days": 7200,
                "moving_away": 14, "dead": 3, "homeless": 11 }
  }
}
```

Notes:
- **Amounts** are whole units/day, rounded from InfoLoom's float blend of theoretical (production vs. consumption) and storage-deviation signals. A resource appears in `imports`/`exports` only when its amount clears 1/day.
- **`unemployment_rate`** is a percentage (0–100), one decimal. `commuting_out` = residents working outside the city; `underemployed` = working below their education level.
- **`oldest_citizen_age_days`** is in sim *days*, not years (vanilla CS2 ages in days; this is InfoLoom's raw value).
- **Deferred (follow-up):** per-district demographic breakdowns and the workplaces-by-sector rollup — InfoLoom carries those on heavier `NativeList<Entity>` structures that are riskier to read reflectively.
- **Storyteller gate:** `labor`/`trade` are usable by the storyteller only when `"infoloom"` is in `settings.json.integrations` — loaded ≠ integrated (see `template/CLAUDE.md` "Peer-mod integration gate" and `mod-effects.md`).

## v0.13 — the whole budget, and whole-city demographics

**`city.budget` changed shape.** It now carries city income and expenses, in total and per source. `tax_residential` is gone from the top level; residential tax revenue is `income_by_source.tax_residential`. In earlier versions `income_daily` was residential tax revenue only and `tax_residential` was the untaxed household income of uneducated workers, so neither should be compared with the v0.13 figures.

```jsonc
"budget": {
  "income_daily": 6900,              // all income sources
  "expenses_daily": 4100,            // all expense sources, positive
  "income_by_source":   { "tax_residential": 4500, "tax_commercial": 1600, "fee_water": 800, … },
  "expenses_by_source": { "service_upkeep": 3900, "loan_interest": 0, "subsidy_residential": 200, … }
}
```

- The keys are the snake_case names of `Game.City.IncomeSource` and `Game.City.ExpenseSource`, and every source is always present, zero or not.
  - Income: `tax_residential`, `tax_commercial`, `tax_industrial`, `fee_healthcare`, `fee_electricity`, `government_subsidy`, `fee_education`, `export_electricity`, `export_water`, `fee_parking`, `fee_public_transport`, `tax_office`, `fee_garbage`, `fee_water`, `fee_leisure`.
  - Expenses: `subsidy_residential`, `loan_interest`, `import_electricity`, `import_water`, `export_sewage`, `service_upkeep`, `subsidy_commercial`, `subsidy_industrial`, `subsidy_office`, `import_police_service`, `import_ambulance_service`, `import_hearse_service`, `import_fire_engine_service`, `import_garbage_service`, `map_tile_upkeep`, `leisure_district_upkeep`.
- **Period:** the trailing in-game day, which is one month on the game's calendar. The value is what was actually booked over that window, so it lags a change in tax rates or services, and in a city's first day it covers only part of one.
- **Source:** the game's statistics (`StatisticType.Income` / `Expense`, parameter = source), which are part of the save. The budget panel instead shows `CityServiceBudgetSystem`'s current estimate, which is not saved and can be empty on a paused, freshly loaded city; the two differ slightly while the city is changing.

Also in this version:

- **`demographics` covers every citizen.** `sampled` equals `citizens_total` and `truncated` is always `false`. Citizens being removed (`Deleted`, `Temp`) are left out of `demographics`, `citizens_sample`, `crime` and `tourists`.
- **`pollution.noise_hotspots` / `noise_sources`** list only buildings with noise above 0.
- **`trade.*.buy_cost` / `sell_cost`** keep 6 decimals and are `null` when the game has no price. They are the per-unit price the game computes for moving the resource through an outside connection (from its weight and the city's trade balance), and are far below 1.
- **`land_value.city.average`** averages the same unrounded samples as the district figures.

## The shape

```json
{
  "schema_version": "0.13",
  "snapshot_id": "snapshot-1779083749",
  "session_id": "session-1779083100",
  "session_started_at_utc": "2026-05-17T22:45:00Z",
  "captured_at_utc": "2026-05-17T22:55:49Z",
  "captured_at_ingame": null,

  "mods": {                           // v0.11 (#39) — enabled code mods; cross-ref mod-effects.md
    "loaded": [
      { "id": "Carto", "name": "Carto", "version": "1.4.2.0" }
    ]
  },

  "politics": null,                   // v0.11 (#43) — Elections peer mod; null when absent. See section above.

  "map": {
    "name": "Lakeland",               // From Game.UI.MapMetadataSystem.mapName.
    "theme": "North American",        // Asset-pack style; drives building / vehicle look.
    "latitude": 62.04,                // Real-world latitude (degrees) — bigger = farther north.
    "longitude": 28.51,               // Real-world longitude — combines with latitude as a climate anchor.
    "temperature_min_c": -14.86,      // Coldest temperature seen across the year.
    "temperature_max_c": 25.79,       // Warmest.
    "cloudiness": 0.21,                // 0..1 fraction of the year cloudy.
    "precipitation": 0.07,             // 0..1 fraction of the year wet.
    "ground_water_availability": 0,    // CS2 metric; 0 on a fresh save before the city is built.
    "surface_water_availability": 0
  },

  "city": {
    "name": null,
    "population_hud": null,         // residents count, matches in-game HUD
    "population_with_move_in": null, // includes incoming move-ins
    "citizens_total": 2,             // raw ECS Citizen entity count; broader than HUD
    "money": null,                   // PlayerMoney
    "happiness": null,               // 0-100, lives inside Population
    "health": null,                  // 0-100, lives inside Population
    "tourists_current": null,
    "tourists_average": null,
    "attractiveness": null,
    "danger_level": null,            // float
    "milestone_level": null,
    "xp": null,
    "zones": {                       // counts of ALL buildings by classified type
      "residential": N, "commercial": N, "industrial": N, "office": N,
      "extractor": N, "service": N, "transformer": N, "water_pumping": N,
      "other": N                     // anything that didn't match a marker
    },
    "churn": {                       // v0.4 — most-recent daily values from CityStatisticsSystem
      "births_daily": 12,            // BirthRate
      "deaths_daily": 4,             // DeathRate
      "moved_in_daily": 18,          // CitizensMovedIn
      "moved_away_daily": 7,         // CitizensMovedAway
      "moved_away_by_reason": {      // v0.5 — Game.Agents.MoveAwayReason breakdown
        "no_suitable_property": 0,
        "not_happy": 5,
        "no_adults": 0,
        "no_money": 2,
        "tourist_no_target": 0,
        "tourist_no_hotel": 0,
        "tourist_no_money": 0,
        "trip_need_not_moved_in": 0
      }
    },
    "social": {                      // v0.5 — city-wide social conditions
      "homeless_count": 23,
      "unemployed_count": 145,
      "crime_count": 12,
      "crime_rate": 4
    },
    "budget": {                      // v0.13 — trailing in-game day; every source present. See "v0.13" above.
      "income_daily": 6900,
      "expenses_daily": 4100,
      "income_by_source":   { "tax_residential": 4500, "tax_commercial": 1600, "fee_water": 800 },
      "expenses_by_source": { "service_upkeep": 3900, "subsidy_residential": 200, "loan_interest": 0 }
    }
  },

  "pollution": {                     // v0.4 sampled at every building; v0.9 added residential split + located noise hotspots/sources
    // top-level air/ground/noise = average over ALL buildings (includes the
    // polluters' own footprints — an industrial district reads huge because the
    // plant is loud AT the plant). `residential` = same averages over residential
    // buildings only = what homes actually experience (the real NIMBY signal;
    // null if no residential sampled).
    "city": { "air": 12.3, "ground": 4.1, "noise": 21.7, "residential": { "air": 6.0, "ground": 1.2, "noise": 14.0, "samples": 180 } },
    "samples": 247,                  // total buildings sampled across the city
    "by_district": {
      "Pine Quarter": { "air": 8.2, "ground": 2.4, "noise": 18.1, "samples": 89, "residential": { "air": 7.1, "ground": 2.0, "noise": 16.5, "samples": 71 } },
      "The North Yards": { "air": 31.4, "ground": 18.6, "noise": 42.0, "samples": 56, "residential": null }
    },
    // v0.9 — worst-affected homes and loudest producers, each with recentered
    // (x, y) so the agent can proximity-check before blaming a source.
    "noise_hotspots": [ { "name": "...", "district": "Pine Quarter", "noise": 220, "x": -3894, "y": -2034 } ],
    "noise_sources":  [ { "name": "Inkster Mass Timber Ltd.", "type": "industrial", "district": "...", "noise": 13361, "x": 1100, "y": -3050 } ]
  },

  "land_value": {                    // v0.6 — LandValueCell sampled at building positions, binned by district
    "city": { "average": 184.5 },
    "samples": 247,                  // same population as pollution.samples (every building w/ a Transform)
    "by_district": {
      "Pine Quarter":    { "average": 312.7, "samples": 89 },
      "The North Yards": { "average":  64.2, "samples": 56 }
    }
  },

  "crime": {                         // v0.8 — count of active criminal residents, binned by home district
    "city": { "active_criminals": 12 },
    "by_district": {
      "Pine Quarter":    { "active_criminals": 3 },
      "The North Yards": { "active_criminals": 9 }
    }
  },

  "tourists": {                      // v0.10 — visitors binned by the district they're currently in
    "city": { "total": 312 },        // walked CitizenFlags.Tourist count (cf. city.tourists_current)
    "by_district": {
      "Old Town":        { "count": 187 },
      "Pine Quarter":    { "count":  78 },
      "The North Yards": { "count":   0 }
    }
  },

  // districts[], buildings[], roads[], other_named[]: REMOVED in v0.2.
  // See carto/processed/index.md + carto/processed/districts/<slug>.md.

  "outside_connections": [
    // Edge-of-map destinations (cities the player connects to via highway / rail / air).
    // { "id": "...", "name": "Canmore" }
    // CS2 typically pairs these (one inbound, one outbound) so the same name appears
    // twice with different ids. Detected via Game.Objects.OutsideConnection.
    // Stays in the snapshot — Carto doesn't expose these.
  ],

  "water_sources": [
    // Lakes, river segments, springs. { "id": "...", "name": "Lake Minnewanka" }
    // Detected via Game.Simulation.WaterSourceData. Includes both narratively-named
    // landmarks (Lake Minnewanka) and auto-named flow segments (Bow12).
    // Stays in the snapshot — Carto's water output is raster-only by default.
  ],

  "citizens_sample": {                 // v0.7 — see "per-citizen sample" above for shape
    "sampled": 30,                     // number of entries in citizens[]
    "eligible_total": 1842,            // residents that passed the non-tourist/commuter/dead filter
    "followed_count": 2,               // how many of those were Followed (always included in sample)
    "citizens": [
      {
        "id": "12345-1",
        "name": "Inger Brevik",
        "gender": "female",
        "age": "adult",
        "education": "well_educated",
        "happiness": 73,
        "home_district": "Pine Quarter",
        "workplace": "Brevik Lumber Co.",
        "school": null,
        "followed": true,
        "is_criminal": false
      }
    ]
  },

  "district_zones": {
    // Per-district building-type counts. Same shape as city.zones but keyed by
    // district name (matching Carto chunks). Backs the diff.district_zone_deltas
    // signal so the agent can spot subdivision growth localized to a neighborhood.
    // "Pine Quarter":    { "residential": 245, "commercial": 12, "industrial": 0, ... },
    // "The North Yards": { "residential": 0,   "commercial": 4,  "industrial": 38, ... }
  },

  "demographics": {                   // every citizen entity, residents or not
    "citizens_total": 2050,
    "sampled": 2050,                  // equals citizens_total
    "truncated": false,               // always false
    "flag_counts": { "AgeBit2": 1340, "Male": 981, "Tourist": 90 },  // count per CitizenFlags name
    "avg_wellbeing": 70.4182,         // unrounded; null with no citizens
    "avg_health": 61.0531,
    "birthday_min": -82,              // in-game day of birth
    "birthday_max": 78,
    "employed": 1180                  // citizens with a workplace
  },

  "trade": {                          // v0.12 — populated by InfoLoom (#31); empty arrays when absent
    "imports": [
      // { "resource": "Petrochemicals", "amount_per_day": 1820, "buy_cost": 0.0314 }
    ],
    "exports": []
  },
  "labor": null,                      // v0.12 — InfoLoom workforce + age detail; null when absent. See section above.

  "services": {
    // v0.9 — per-school enrollment vs. capacity + city rollup by tier.
    // null when the city has no schools yet. See "v0.9" above for the full shape.
    "education": {
      "city": { "schools": 3, "enrolled": 612, "capacity": 700, "utilization": 0.87, "by_tier": { } },
      "schools": [ /* { name, district, tier, education_level, enrolled, capacity, utilization } */ ]
    },
    // v0.9 — roster of namable city-service buildings (#40). null when the city
    // has none. Real in-city buildings only (CityServiceUpkeep + Building,
    // excluding service upgrades and outside connections). The storyteller names
    // the has_custom_name:false ones via the naming-requests.json return channel.
    "civic_buildings": [
      // { id, name, category, prefab_name, district, has_custom_name }
      { "id": "91602-1", "name": "Fire House", "category": "fire",
        "prefab_name": "FireHouse01", "district": "Sound Strand", "has_custom_name": false }
    ]
    // future: healthcare (patients vs. beds), coverage_gaps, ...
  },

  "diff": {
    // null on the first snapshot after each save load (no prior to compare
    // against — the baseline never carries across a load); populated
    // thereafter. Carries temporal change relative to the previous
    // snapshot — this is the "what just happened" feed for the storyteller.
    "since_snapshot_id": "snapshot-1779235454",
    "since_captured_at_ingame": "2026-01-10",
    "ingame_days_elapsed": 0,

    // City-wide zone count changes. Bulk growth/decline signal.
    "zones_delta": {
      "residential": { "from": 415, "to": 423, "delta": 8 }
    },

    // Per-district zone count changes. Subdivision-opening signal — when
    // residential count jumps inside one district, a new neighborhood is
    // filling in. Only districts with at least one zone-type change appear.
    "district_zone_deltas": {
      "Pine Quarter": {
        "residential": { "from": 200, "to": 245, "delta": 45 }
      }
    },

    // v0.4 — per-district demolition + construction counts, separated by
    // zone-type. Stories about displacement and gentrification need both
    // sides of the churn, not just the net change in `district_zone_deltas`.
    // null on the first snapshot after a save load; populated thereafter.
    "building_churn": {
      "total_demolished": 14,
      "total_constructed": 22,
      "demolitions_by_district": {
        "Pine Quarter":    { "residential": 6, "industrial": 2 },
        "The North Yards": { "industrial": 4 }
      },
      "constructions_by_district": {
        "Pine Quarter": { "residential": 12 }
      }
    },

    // Named-building churn. Catches both player-renamed buildings
    // (intentional canon link, e.g. "Conklin Ranch") and CS2's auto-named
    // civic / service buildings (e.g. "Inger Brevik Elementary"). The agent
    // treats these as candidate events/*.md entries.
    "named_buildings": {
      "added":   [ { "id": "...", "name": "Inger Brevik Elementary", "type": "service", "district": "Pine Quarter" } ],
      "removed": [],
      "renamed": [ { "id": "...", "from": "Old Name", "to": "New Name", "type": "...", "district": "..." } ]
    },

    "outside_connections": {
      "added":   [ { "id": "...", "name": "..." } ],
      "removed": [],
      "changed": []
    },
    "water_sources": {
      "added":   [],
      "removed": [],
      "changed": []
    }
  }
}
```

### Mapping to storytelling entities

| Source | Storytelling project entity | Notes |
|---|---|---|
| `carto/processed/districts/<slug>.md` | `places/*.md` (type: neighborhood) | One markdown file per district, with adjacency + assigned buildings. |
| Per-district named buildings in those chunks | `places/*.md` (type: landmark, civic, industrial) | Civic buildings come through individually; generic zoned buildings are deduped + aggregated. |
| `citizens_sample[]` (snapshot) | `characters/*.md` candidates | Most sampled citizens stay anonymous; some become named characters when the story needs them. |
| `services.coverage_gaps` (snapshot) | `events/*.md` candidates | Pressure points the story can hang scandals or political campaigns on. |
| `diff.zones_delta` (snapshot) | `events/*.md` | Bulk residential/commercial growth signals when an in-world period saw real expansion. |
| Trade partner changes (snapshot diff) | `events/*.md` | New trade route opening = potential event. |

## Identity conventions

- **`id`** = CS2 ECS entity, serialized as `"<index>-<version>"`. Stable across snapshots within a save; not stable across new game starts.
- **`snapshot_id`** = `"snapshot-<unix-ts>"`. Matches the filename stem.
- **`session_id`** = `"session-<unix-ts>"`. Set once when the mod loads (CS2 launch). Every snapshot in the same play session carries the same `session_id`. Changes only when the user fully restarts CS2.
- **Cross-references** (e.g. `building.district_id`) always use the referenced entity's `id`. Never embed copies.

## What's emitted today (v0.13)

- Metadata header: `schema_version`, `snapshot_id`, `session_id`, timestamps — populated.
- `city.*` — name, money, happiness, health, tourists, attractiveness, danger, milestone, xp, zones, `churn` (incl. `moved_away_by_reason`), `social`, `budget` (income and expenses, total and per source).
- `pollution`, `land_value` — per-district + city-wide cell-grid averages sampled at building positions.
- `crime` — per-district active-criminal counts (v0.8; reworked from v0.6's per-building accumulator).
- `tourists` — per-district visitor counts + city total (v0.10), via `CitizenFlags.Tourist` + `CurrentBuilding`.
- `citizens_sample` — up to 30 residents, all `Followed` plus a timestamp-seeded random fill.
- `outside_connections[]`, `water_sources[]` — populated from `CustomName` entities.
- `district_zones` — per-district building-type counts.
- `diff.*` — `zones_delta`, `district_zone_deltas`, `building_churn`, `named_buildings`, `outside_connections`, `water_sources`, `ingame_days_elapsed` — populated from second snapshot onward.
- `services.education` — per-school enrollment vs. capacity + city rollup by tier (v0.9). `null` until the city has a school.
- `mods.loaded[]` — enabled code mods (v0.11), cross-referenced against `mod-effects.md`.
- `politics` — Elections peer-mod civic state (v0.11), via `ElectionsBridge`. `null` when Elections absent.
- `trade`, `labor` — per-resource imports/exports + workforce/age detail (v0.12), via `InfoLoomBridge`. `trade` empty / `labor` null when InfoLoom absent.
- `demographics` — citizen flag counts, average wellbeing/health and employed count over the whole city; richer breakdowns come from `labor` when InfoLoom is loaded.
- rest of `services` — not emitted yet.

Spatial data (districts, buildings, adjacency) lives in `carto/processed/` chunks — see [the Carto integration issue (#17)](https://github.com/williamlang/city-storytelling-mod/issues/17).

Runtime verification of the most recent schema versions on Windows is tracked in [#30](https://github.com/williamlang/city-storytelling-mod/issues/30) (v0.6 land_value + crime) and [#33](https://github.com/williamlang/city-storytelling-mod/issues/33) (v0.7 citizens_sample).

## Implementation order (next fields to ship)

Roughly easiest → hardest:

1. **Citizen wealth tier** — extends `citizens_sample` with the deferred wealth field; needs `CitizenHappinessParameterData` singleton + household `Resources` buffer join.
2. **InfoLoom per-district demographics + workplaces-by-sector** — the deferred half of #31; InfoLoom carries these on heavier `NativeList<Entity>` structures than the flat buffers the v0.12 `labor` block reads.
3. **Service coverage gaps** — depends on building service-area data; advanced.

(Trade flows and demographics aggregations shipped in v0.12 via the InfoLoom bridge — see above.)

Each lands as its own commit; bump `schema_version` only if the shape of an existing field changes meaningfully.

## Versioning

- `0.1` — initial skeleton. Embedded spatial data (`districts[]`, `buildings[]`, etc.) and per-building churn diff.
- `0.2` — Spatial data extracted to Carto chunks (`carto/processed/`). Snapshot retains city stats, demographics, trade, and the bulk-signal diff (`zones_delta`, `outside_connections`, `water_sources`). Per-building churn removed; rebuild against Carto chunks if it becomes story-relevant.
- `0.3` — Added `map.*` block (world identity). Carto pipeline expanded to include Network (roads) + MapTile (footprint); new-city Carto auto-trigger on save-load edge.
- `0.4` — Added top-level `pollution` block (per-district + city-wide air/ground/noise), `city.churn` (births/deaths/move-ins/move-aways daily rates), and `diff.building_churn` (per-district demolition + construction counts separate from the net `district_zone_deltas`). Implements the top-3 from the [snapshot fields wishlist](https://github.com/williamlang/city-storytelling-mod/issues/18).
- `0.5` — Added `city.social` (homeless / unemployed / crime), `city.budget` (income + residential tax — non-residential tax + expense dropped pending parameter-shape investigation), and `city.churn.moved_away_by_reason` (Game.Agents.MoveAwayReason breakdown). All city-wide rolls via CityStatisticsSystem.
- `0.6` — Added top-level `land_value` and `crime` blocks: per-district + city-wide averages, same per-building → bin-by-district pattern as v0.4 pollution. `land_value` reads `LandValueSystem`'s cell grid; `crime` reads the per-building `Game.Buildings.CrimeProducer` component (so its sample population is a subset of buildings, distinct from pollution's).
- `0.7` — `citizens_sample` is now a real per-citizen array (up to 30 entries) instead of an empty placeholder. Every `Followed` citizen is always included; remaining slots filled with a timestamp-seeded uniform random sample of residents. Per-entry fields: name, age band, education, gender, happiness, home district, workplace, school, followed/is_criminal flags. Wealth tier deferred.
- `0.8` — `crime` reworked from a building-side `CrimeProducer.m_Crime` average (saturated everywhere — first real-data check on Halverson Crossing showed every district reading ~the same) to a count of active resident criminals binned by home district. Shape changed from `{ average, samples }` per scope to `{ active_criminals }` per scope.
- `0.9` — Populated the `services` block: `services.education` (per-school enrollment vs. capacity + city rollup by tier) and `services.civic_buildings` (the namable city-service roster + the `naming-requests.json` write-back channel, #40). `pollution` gained a residential split + located `noise_hotspots` / `noise_sources` so source self-noise stops being mistaken for resident suffering.
- `0.10` — Added top-level `tourists` block: per-district visitor counts + a city total, via `CitizenFlags.Tourist` + `CurrentBuilding.m_CurrentBuilding`, binned by `CurrentDistrict` (#34 part 1). First spatial signal on visitors, who are filtered out of `citizens_sample`. Hotel occupancy + top attractions (parts 2–3) are follow-ups on the same walk.
- `0.11` — Added top-level `mods.loaded[]` (enabled code mods CS2 reports, cross-referenced against `mod-effects.md`, #39) and `politics` (civic/political state from the Elections peer mod, read reflectively via `ElectionsBridge`, #43; `null` when Elections absent). `diff.politics` carries election transitions.
- `0.12` — Populated `trade` (per-resource imports/exports with daily amounts + buy/sell costs) and added top-level `labor` (workforce by education level + age-band demographics), both from the InfoLoom peer mod (`InfoLoomBridge`, #31). `null`/empty when InfoLoom absent. Read from InfoLoom's public ECS systems, not its CSV exporter.
- `0.13` — current. `city.budget` reshaped to total and per-source income and expenses (`tax_residential` moved into `income_by_source`, where it means tax revenue). `demographics` covers the whole city, noise lists drop silent buildings, and trade prices keep 6 decimals.
- `1.0` — full schema implemented, used in at least one playthrough end-to-end, agent has consumed and produced grounded fiction from it.

