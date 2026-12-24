# 06 — Snapshot schema (v0.13)

The JSON contract between the mod (producer) and the storyteller agent (consumer). Each export writes one file. This file defines what the file contains; [07](07-snapshot-collectors.md) defines where each value is read from, [08](08-snapshot-diff.md) how `diff` is computed, [09](09-peer-mod-bridges.md) how the peer-mod blocks are filled, and [04](04-export-system.md) when an export happens.

## File

- Path: `<cityDir>/snapshots/<snapshot_id>.json`, so `snapshots/snapshot-<unix seconds UTC>.json`.
- Serialized with Newtonsoft.Json defaults and `Formatting.Indented`. Null values are written as explicit `null`, never omitted.
- Every file is full state. The only relative data is the `diff` block.
- Files older than 7 days are deleted on the next export ([08, Retention](08-snapshot-diff.md#retention)).

## Conventions

| Topic | Rule |
|---|---|
| Keys | `snake_case`. District names are used verbatim as object keys in `by_district`, `district_zones` and the district sections of `diff`. |
| Entity ids | `"<Entity.Index>-<Entity.Version>"`, e.g. `"91602-1"`. Stable between snapshots of one loaded save. Not stable across save/load or a new game. |
| Null | "Not available": the game system or component could not be read, the peer mod is absent, or there is nothing to report yet. The agent treats null and missing alike. |
| Real-world times | `yyyy-MM-ddTHH:mm:ssZ`, UTC. |
| In-world dates | `yyyy-MM-dd`, on the 12-month calendar the player sees on the HUD ([08, In-game calendar](08-snapshot-diff.md#in-game-calendar)). |
| Rounding | `Math.Round` defaults (half to even). Precision is given per field. |
| Order | Top-level and nested keys appear in the order listed here. |
| Versioning | `schema_version` changes when a field is renamed, removed or changes meaning, or when a release adds a block. Purely additive changes may keep the version. |

Zone types, used by `city.zones`, `district_zones`, `diff` and `noise_sources[].type`: `residential`, `commercial`, `industrial`, `office`, `extractor`, `service`, `transformer`, `water_pumping`, `other`.

## Top-level keys, in order

| Key | Type | Null or empty when |
|---|---|---|
| `schema_version` | string, `"0.13"` | never |
| `mod_version` | string, the mod's four-part assembly version, e.g. `"0.5.0.0"` | never |
| `snapshot_id` | string, `"snapshot-<unix>"`, equal to the filename stem | never |
| `session_id` | string, `"session-<unix>"`, fixed when the mod loads, so one value per game launch | never |
| `session_started_at_utc` | string, time | never |
| `captured_at_utc` | string, time | never |
| `captured_at_ingame` | string, in-world date | never |
| `mods` | object | never; `mods.loaded` can be empty |
| `politics` | object | null without the Elections mod, or before it has created its state |
| `map` | object | never; each member can be null |
| `city` | object | never; members can be null |
| `pollution` | object | null when the pollution grids are missing or no building was sampled |
| `land_value` | object | null when the grid is missing or no building was sampled |
| `crime` | object | never |
| `tourists` | object | never |
| `outside_connections` | array | empty when there are none |
| `water_sources` | array | empty when there are none |
| `citizens_sample` | object | never |
| `district_zones` | object | empty when there are no named districts |
| `demographics` | object | never |
| `diff` | object | null on the first snapshot after a save load |
| `trade` | object | without InfoLoom: `{ "imports": [], "exports": [] }` |
| `labor` | object | null without InfoLoom |
| `services` | object | never; both members can be null |

Districts, buildings, roads and terrain are not in the snapshot. They live in the Carto chunks ([11](11-carto-processor.md)). District names are the join key between the two.

## Blocks

### `mods`

`loaded`: array of `{ id, name, version }`, sorted by `id` (ordinal), one entry per enabled mod that ships an assembly, this mod included.

- `id`: assembly name. It is the key the agent looks up in `mod-effects.md`.
- `name`: same value as `id`.
- `version`: assembly version string, or null.

Asset-only mods have no assembly and are not listed.

### `politics`

| Key | Type | Meaning |
|---|---|---|
| `source` | string | always `"Elections"` |
| `mod_version` | string or null | assembly version of the Elections mod |
| `stage` | string | `None`, `CandidatesSelected`, `PollReleased` or `Voting` |
| `accelerated_cycle` | bool | |
| `runoff_active` | bool | |
| `schedule` | object | `selection`, `poll`, `election`: `"YYYY-MM"` or null when unset. `mayor_term_year`: int, 0 when unset |
| `mayor` | object or null | null before the first mayor |
| `parties` | array | one per party slot (0–3) with a non-blank name, even when no campaign is running |
| `candidates` | array | one per active candidate with a live citizen entity |
| `poll_undecided` | int | |
| `result` | object | see below |
| `legislation` | string array | names of enacted laws, e.g. `"VoterIdentification"` |
| `integrity` | object | see below |

`mayor`: `name` (string or null), `party_index` (int), `party` (string or null), `tag` (string or null), `term_year` (int), `bribe_total` (int; above 0 is a corruption signal).

`parties[]`: `index`, `name`, `color` (`"#rrggbb"` or null when unset), `reputation` (0–100), `consecutive_terms`, `wins`, `tags` (0–3 strings).

`candidates[]`: `index`, `name`, `party_index`, `party`, `tag`, `age_band`, `education`, `work`, `wealth`, `support_modifier_percent`, `donation`, `poll_votes`, `votes`, `corruption_risk_steps` (ints), `negative_softened` (bool). The label values are in [09](09-peer-mod-bridges.md#labels). `age_band` is a band, not a year count.

`result`: `winner_index` and `winner_name` (null until a winner is set), `turnout_requests`, `turnout_arrivals`, `outgoing_mayor` (string or null), `outgoing_mayor_bribe_total`.

`integrity`: `mayor_bribe_total` (int), `strict_voting_id_law_passed`, `vote_tampering_active`, `corruption_investigation_active` (bools).

Candidates and mayors are real citizens of the city; their names are the game's own rendered names.

### `map`

The world the city sits in. Every member is nullable on its own.

| Key | Type | Meaning |
|---|---|---|
| `name` | string | map name |
| `theme` | string | e.g. `"North American"` |
| `latitude`, `longitude` | float | degrees |
| `temperature_min_c`, `temperature_max_c` | float | yearly range, °C |
| `cloudiness`, `precipitation` | float | 0–1 share of the year |
| `ground_water_availability`, `surface_water_availability` | float | game metric; normally 0 in a running game |

### `city`

| Key | Type | Meaning |
|---|---|---|
| `name` | string or null | player's city name |
| `population_hud` | int? | residents, as shown on the HUD |
| `population_with_move_in` | int? | residents plus households on their way in |
| `citizens_total` | int | count of every citizen entity: residents, tourists, commuters, people in transit. Normally higher than the HUD |
| `money` | long? | current balance |
| `happiness`, `health` | int? | city averages, 0–100 |
| `tourists_current`, `tourists_average` | int? | the game's tourism metric |
| `attractiveness` | int? | |
| `danger_level` | float? | |
| `milestone_level` | int? | |
| `xp` | int? | |
| `zones` | object | building count per zone type; all nine types always present |
| `churn` | object or null | see below |
| `social` | object or null | see below |
| `budget` | object or null | see below |

`churn`, `social` and `budget` are null together when the game's statistics system can't be resolved. Their values are ints.

`churn`: `births_daily`, `deaths_daily`, `moved_in_daily`, `moved_away_daily`, and `moved_away_by_reason`, an object that always has these eight keys in this order: `no_suitable_property`, `not_happy`, `no_adults`, `no_money`, `tourist_no_target`, `tourist_no_hotel`, `tourist_no_money`, `trip_need_not_moved_in`. The first four describe residents, the next three tourists. All are current daily rates, not totals.

`social`: `homeless_count`, `unemployed_count`, `crime_count`, `crime_rate`. `crime_count` is reported crime over the game's statistics window and is a different measure from `crime.city.active_criminals`.

`budget`:

| Key | Type | Meaning |
|---|---|---|
| `income_daily` | int | sum of `income_by_source` |
| `expenses_daily` | int | sum of `expenses_by_source`, positive |
| `income_by_source` | object | `tax_residential`, `tax_commercial`, `tax_industrial`, `fee_healthcare`, `fee_electricity`, `government_subsidy`, `fee_education`, `export_electricity`, `export_water`, `fee_parking`, `fee_public_transport`, `tax_office`, `fee_garbage`, `fee_water`, `fee_leisure` |
| `expenses_by_source` | object | `subsidy_residential`, `loan_interest`, `import_electricity`, `import_water`, `export_sewage`, `service_upkeep`, `subsidy_commercial`, `subsidy_industrial`, `subsidy_office`, `import_police_service`, `import_ambulance_service`, `import_hearse_service`, `import_fire_engine_service`, `import_garbage_service`, `map_tile_upkeep`, `leisure_district_upkeep` |

The keys are the snake_case names of `Game.City.IncomeSource` and `ExpenseSource`; every source is present, zero or not. The figures cover the trailing in-game day, which is one month on the calendar, as booked by the game: they lag a change in taxes or services, and are partial in a city's first day.

### `pollution`

Air, ground and noise levels sampled once at each building's position. Averages are rounded to 2 decimals.

| Key | Content |
|---|---|
| `city` | `{ air, ground, noise, residential }` |
| `samples` | int, buildings sampled |
| `by_district` | `{ <district>: { air, ground, noise, samples, residential } }`, only districts with at least one sampled building |
| `noise_hotspots` | up to 8 residential buildings, loudest first: `{ name, district, noise, x, y }` |
| `noise_sources` | up to 8 non-residential buildings, loudest first: `{ name, type, district, noise, x, y }` |

`residential` is `{ air, ground, noise, samples }` over residential buildings only, or null when there are none. `district` is null outside any district. `noise` is the raw int. `x`, `y` are ints in the storyteller's recentered metres (origin at the map centre, +x east, +y north), the frame the Carto chunks use.

How to read it:

- The top-level averages include the polluters' own plots, so an industrial district reads high because the plant is loud at the plant. `residential` is what homes experience, and is the figure for resident complaints.
- Blame a source for noise only when its coordinates are near a hotspot's.
- Buildings with `noise` 0 are left out of both lists, so either can be shorter than 8 or empty.

### `land_value`

`{ city: { average }, samples, by_district: { <district>: { average, samples } } }`. Averages are rounded to 2 decimals. Only districts with a sample appear.

### `crime`

`{ city: { active_criminals }, by_district: { <district>: { active_criminals } } }`. Counts residents who are currently criminals, by the district they live in. Only districts with at least one appear. Criminals with no home district count toward the city figure only, so districts can add up to less.

### `tourists`

`{ city: { total }, by_district: { <district>: { count } } }`. `total` counts living tourist citizens and can differ from `city.tourists_current`. `by_district` is where they are now; only districts with at least one appear. Tourists between buildings count toward `total` only.

### `outside_connections`, `water_sources`

Arrays of `{ id, name }`. Only entities that carry a custom name are listed.

- Outside connections are neighbouring destinations. The game often pairs them (inbound and outbound), so the same name can appear twice with different ids.
- Water sources mix real landmarks ("Lake Minnewanka") with auto-named flow segments ("Bow12", "River00").

### `citizens_sample`

| Key | Type | Meaning |
|---|---|---|
| `sampled` | int | length of `citizens` |
| `eligible_total` | int | living residents the sample was drawn from |
| `followed_count` | int | how many of those the player follows |
| `citizens` | array | followed citizens first, then a random fill |

Every followed citizen is always included. The random fill brings the total up to 30; with more than 30 followed citizens the array is longer than 30. Tourists, commuters, people leaving the city and the dead are never included.

`citizens[]`:

| Key | Values |
|---|---|
| `id` | entity id |
| `name` | rendered name |
| `gender` | `male`, `female` |
| `age` | `child`, `teen`, `adult`, `elderly` |
| `education` | `uneducated`, `poorly_educated`, `educated`, `well_educated`, `highly_educated` |
| `happiness` | int 0–100, mean of wellbeing and health |
| `home_district` | string or null (homeless without a shelter, or home outside any district) |
| `workplace` | string or null; name of the building the employer rents, else of the employer |
| `school` | string or null |
| `followed` | bool |
| `is_criminal` | bool |

### `district_zones`

`{ <district>: { <zone type>: count } }`. Every named district is a key, even with no buildings (`{}`). Unlike `city.zones`, only zone types that occur are listed. Two districts with the same name are merged.

### `demographics`

| Key | Type | Meaning |
|---|---|---|
| `citizens_total` | int | same as `city.citizens_total` |
| `sampled` | int | same as `citizens_total` |
| `truncated` | bool | always false |
| `flag_counts` | object | count per game citizen-state flag, in order first seen |
| `avg_wellbeing`, `avg_health` | double? | unrounded, 0–100; null with no citizens |
| `birthday_min`, `birthday_max` | int? | in-game day of birth; negative for people born before the city |
| `employed` | int | citizens with a workplace |

Flag names: `None`, `AgeBit1`, `AgeBit2`, `MovingAwayReachOC`, `Male`, `EducationBit1`–`EducationBit3`, `FailedEducationBit1`, `FailedEducationBit2`, `Tourist`, `Commuter`, `LookingForPartner`, `ValidCitizen`, `BicycleUser`, `Homeless`. The two age bits form a 2-bit band, the education bits a 3-bit level.

The block covers every citizen, residents or not.

### `diff`

What changed since the previous snapshot. Null on the first snapshot after a save load, because the comparison state is in memory and is dropped on load. Every member below is always present when `diff` is not null.

| Key | Type |
|---|---|
| `since_snapshot_id` | string |
| `since_captured_at_ingame` | in-world date |
| `ingame_days_elapsed` | int, whole days |
| `zones_delta` | `{ <zone type>: { from, to, delta } }`, changed types only |
| `district_zone_deltas` | `{ <district>: { <zone type>: { from, to, delta } } }`, changed districts and types only |
| `building_churn` | `{ total_demolished, total_constructed, demolitions_by_district, constructions_by_district }`; the last two are `{ <district>: { <zone type>: count } }`, with `_unassigned` for buildings outside any district |
| `named_buildings` | `{ added, removed, renamed }`; added and removed entries are `{ id, name, type, district }`, renamed entries `{ id, from, to, type, district }` |
| `outside_connections`, `water_sources` | `{ added, removed, changed }`; added and removed entries are `{ id, name }`, changed entries `{ id, name, changes: { name: { from, to } } }` |
| `politics` | object or null: any of `stage`, `new_mayor`, `election_concluded` |

How to read it:

- `district_zone_deltas` is net change; `building_churn` is gross movement on both sides. A district that lost 6 homes and gained 4 shows -2 in the first and 6 and 4 in the second.
- `named_buildings` covers story-worthy buildings: anything with a custom name, every city service building, and every specialised-industry extractor. A new fire station appears in `added` even before anyone names it. Names the agent assigned through `naming-requests.json` come back as `renamed`.

### `trade`

With InfoLoom: `{ source: "InfoLoomTwo", mod_version, imports, exports }`. Without it only `imports` and `exports` are present, both empty.

- `imports[]`: `{ resource, amount_per_day, buy_cost }`
- `exports[]`: `{ resource, amount_per_day, sell_cost }`

Only resources moving at least 1 unit a day are listed, largest first. Amounts are ints. Costs are the per-unit price the game computes for moving the resource through an outside connection, rounded to 6 decimals, or null when there is no price. `resource` is the game's resource name, e.g. `"ConvenienceFood"`.

### `labor`

`{ source: "InfoLoomTwo", mod_version, workforce, age_distribution }`. `workforce` or `age_distribution` can be null on its own.

`workforce`: `by_education_level` (five entries: `Uneducated`, `PoorlyEducated`, `Educated`, `WellEducated`, `HighlyEducated`) and `totals` (same shape, `level: "Totals"`). Each entry:

| Key | Meaning |
|---|---|
| `level` | label |
| `total` | resident teens and adults who are not students |
| `employed` | those with a job, inside or outside the city |
| `unemployed` | those without a job in the city. People commuting out are counted here as well as in `employed` |
| `unemployment_rate` | `unemployed / total` as a percentage, 1 decimal |
| `employable` | those available for a (better) job: jobless, underemployed or commuting out. Not "able to work" |
| `commuting_out` | employed outside the city |
| `underemployed` | in a job below their education level |
| `homeless` | |

`age_distribution`: `lifecycle` (up to four entries: `Child`, `Teen`, `Adult`, `Elderly`) and `totals` (object or null).

- `lifecycle[]`: `band`, `total`, `working`, `students`, `unemployed`, `retired`, `education` (`uneducated`, `poorly_educated`, `educated`, `well_educated`, `highly_educated`).
- `totals`: `all_citizens`, `locals`, `tourists`, `commuters`, `students`, `workers`, `oldest_citizen_age_days` (in-game days, not years), `moving_away`, `dead`, `homeless`.

The agent uses `trade` and `labor` only when `"infoloom"` is in the city's `settings.json` `integrations[]`, and `politics` only when `"elections"` is. Presence in the snapshot is not permission to use them ([19](19-template-playbook.md)).

### `services`

`education` is null when the city has no schools. Otherwise:

- `city`: `schools`, `enrolled`, `capacity`, `utilization`, `by_tier`. `by_tier` maps `elementary`, `secondary` and `higher_education` to `{ schools, enrolled, capacity, utilization }`; tiers without a school are absent.
- `schools[]`: `name`, `district`, `tier`, `education_level`, `enrolled`, `capacity`, `utilization`.

`utilization` is `enrolled / capacity` rounded to 2 decimals, or null when capacity is 0. Use `by_tier` for "build a school" stories: one university's 10,000 seats hide a full elementary in the city-wide figure.

`civic_buildings` is null when there are none. Otherwise an array of `{ id, name, category, prefab_name, district, has_custom_name }`, the buildings the agent may name through `naming-requests.json` ([04](04-export-system.md)). `category` is one of `education`, `health`, `fire`, `police`, `garbage`, `park`, `power`, `water`, `deathcare`, `transit`, `administration`, `welfare`, `telecom`, `prison`, `postal`, `landmark`, `other`. `prefab_name` can be null.

## Full example

`citizens`, `civic_buildings` and `mods.loaded` are shortened; everything else is complete.

```json
{
  "schema_version": "0.13",
  "mod_version": "0.5.0.0",
  "snapshot_id": "snapshot-1796344251",
  "session_id": "session-1796330996",
  "session_started_at_utc": "2026-12-03T20:49:56Z",
  "captured_at_utc": "2026-12-04T00:30:51Z",
  "captured_at_ingame": "2031-09-10",
  "mods": {
    "loaded": [
      { "id": "CityStoryMod", "name": "CityStoryMod", "version": "0.5.0.0" },
      { "id": "Elections", "name": "Elections", "version": "1.0.0.0" },
      { "id": "InfoLoomTwo", "name": "InfoLoomTwo", "version": "1.22.1.0" }
    ]
  },
  "politics": {
    "source": "Elections",
    "mod_version": "1.0.0.0",
    "stage": "PollReleased",
    "accelerated_cycle": false,
    "runoff_active": false,
    "schedule": { "selection": "2031-08", "poll": "2031-09", "election": "2031-11", "mayor_term_year": 2028 },
    "mayor": { "name": "Ada Whitlock", "party_index": 0, "party": "Purple Civic Alliance", "tag": "Honest", "term_year": 2028, "bribe_total": 0 },
    "parties": [
      { "index": 0, "name": "Purple Civic Alliance", "color": "#b16cff", "reputation": 55, "consecutive_terms": 1, "wins": 1, "tags": ["Local Roots", "Pragmatic", "Complacent"] },
      { "index": 1, "name": "Green Reform", "color": "#62d22f", "reputation": 48, "consecutive_terms": 0, "wins": 0, "tags": ["Reform Slate", "Unproven"] }
    ],
    "candidates": [
      { "index": 0, "name": "Ada Whitlock", "party_index": 0, "party": "Purple Civic Alliance", "tag": "Honest", "age_band": "Adult", "education": "Well Educated", "work": "Working", "wealth": "Comfortable", "support_modifier_percent": 5, "donation": 12000, "poll_votes": 610, "votes": 0, "corruption_risk_steps": 0, "negative_softened": false },
      { "index": 1, "name": "Marcus Devereaux", "party_index": 1, "party": "Green Reform", "tag": null, "age_band": "Elderly", "education": "Educated", "work": "Non-working", "wealth": "Modest income", "support_modifier_percent": 0, "donation": 0, "poll_votes": 574, "votes": 0, "corruption_risk_steps": 0, "negative_softened": false }
    ],
    "poll_undecided": 140,
    "result": { "winner_index": null, "winner_name": null, "turnout_requests": 0, "turnout_arrivals": 0, "outgoing_mayor": null, "outgoing_mayor_bribe_total": 0 },
    "legislation": ["VoterIdentification"],
    "integrity": { "mayor_bribe_total": 0, "strict_voting_id_law_passed": false, "vote_tampering_active": false, "corruption_investigation_active": false }
  },
  "map": {
    "name": "Lakeland",
    "theme": "North American",
    "latitude": 62.04,
    "longitude": 28.51,
    "temperature_min_c": -14.86,
    "temperature_max_c": 25.79,
    "cloudiness": 0.21,
    "precipitation": 0.07,
    "ground_water_availability": 0.0,
    "surface_water_availability": 0.0
  },
  "city": {
    "name": "Halverson Crossing",
    "population_hud": 1842,
    "population_with_move_in": 1851,
    "citizens_total": 1958,
    "money": 1284300,
    "happiness": 68,
    "health": 61,
    "tourists_current": 71,
    "tourists_average": 64,
    "attractiveness": 14,
    "danger_level": 0.0,
    "milestone_level": 5,
    "xp": 9120,
    "zones": { "residential": 412, "commercial": 38, "industrial": 21, "office": 6, "extractor": 4, "service": 19, "transformer": 3, "water_pumping": 2, "other": 27 },
    "churn": {
      "births_daily": 12,
      "deaths_daily": 4,
      "moved_in_daily": 18,
      "moved_away_daily": 7,
      "moved_away_by_reason": { "no_suitable_property": 0, "not_happy": 5, "no_adults": 0, "no_money": 2, "tourist_no_target": 0, "tourist_no_hotel": 0, "tourist_no_money": 0, "trip_need_not_moved_in": 0 }
    },
    "social": { "homeless_count": 3, "unemployed_count": 118, "crime_count": 4, "crime_rate": 2 },
    "budget": {
      "income_daily": 15910,
      "expenses_daily": 11240,
      "income_by_source": { "tax_residential": 9800, "tax_commercial": 2600, "tax_industrial": 1400, "fee_healthcare": 120, "fee_electricity": 700, "government_subsidy": 0, "fee_education": 90, "export_electricity": 0, "export_water": 0, "fee_parking": 40, "fee_public_transport": 0, "tax_office": 600, "fee_garbage": 200, "fee_water": 360, "fee_leisure": 0 },
      "expenses_by_source": { "subsidy_residential": 0, "loan_interest": 0, "import_electricity": 0, "import_water": 0, "export_sewage": 0, "service_upkeep": 10900, "subsidy_commercial": 0, "subsidy_industrial": 0, "subsidy_office": 0, "import_police_service": 0, "import_ambulance_service": 0, "import_hearse_service": 0, "import_fire_engine_service": 0, "import_garbage_service": 0, "map_tile_upkeep": 340, "leisure_district_upkeep": 0 }
    }
  },
  "pollution": {
    "city": { "air": 12.31, "ground": 4.12, "noise": 21.7, "residential": { "air": 6.02, "ground": 1.2, "noise": 14.05, "samples": 412 } },
    "samples": 532,
    "by_district": {
      "Pine Quarter": { "air": 8.2, "ground": 2.4, "noise": 18.1, "samples": 262, "residential": { "air": 7.1, "ground": 2.0, "noise": 16.5, "samples": 245 } },
      "The North Yards": { "air": 31.4, "ground": 18.6, "noise": 42.0, "samples": 27, "residential": null }
    },
    "noise_hotspots": [ { "name": "14 Alder Row", "district": "Pine Quarter", "noise": 220, "x": -3894, "y": -2034 } ],
    "noise_sources": [ { "name": "Inkster Mass Timber Ltd.", "type": "industrial", "district": "The North Yards", "noise": 13361, "x": 1100, "y": -3050 } ]
  },
  "land_value": {
    "city": { "average": 184.52 },
    "samples": 532,
    "by_district": {
      "Pine Quarter": { "average": 312.71, "samples": 262 },
      "The North Yards": { "average": 64.2, "samples": 27 }
    }
  },
  "crime": { "city": { "active_criminals": 4 }, "by_district": { "Pine Quarter": { "active_criminals": 3 } } },
  "tourists": { "city": { "total": 74 }, "by_district": { "Pine Quarter": { "count": 41 } } },
  "outside_connections": [ { "id": "1204-1", "name": "Canmore" }, { "id": "1205-1", "name": "Canmore" } ],
  "water_sources": [ { "id": "990-1", "name": "Lake Minnewanka" } ],
  "citizens_sample": {
    "sampled": 30,
    "eligible_total": 1839,
    "followed_count": 1,
    "citizens": [
      { "id": "12345-1", "name": "Inger Brevik", "gender": "female", "age": "adult", "education": "well_educated", "happiness": 73, "home_district": "Pine Quarter", "workplace": "Brevik Lumber Co.", "school": null, "followed": true, "is_criminal": false },
      { "id": "13310-2", "name": "Tomas Reyes", "gender": "male", "age": "teen", "education": "poorly_educated", "happiness": 58, "home_district": null, "workplace": null, "school": "Halverson Crossing High School", "followed": false, "is_criminal": false }
    ]
  },
  "district_zones": {
    "Pine Quarter": { "residential": 245, "commercial": 12, "service": 5 },
    "The North Yards": { "industrial": 21, "commercial": 4, "transformer": 2 }
  },
  "demographics": {
    "citizens_total": 1958,
    "sampled": 1958,
    "truncated": false,
    "flag_counts": { "AgeBit2": 1340, "Male": 981, "EducationBit1": 902, "EducationBit2": 610, "AgeBit1": 655, "Commuter": 12, "Tourist": 76 },
    "avg_wellbeing": 70.4182,
    "avg_health": 61.0531,
    "birthday_min": -82,
    "birthday_max": 78,
    "employed": 715
  },
  "diff": {
    "since_snapshot_id": "snapshot-1796343951",
    "since_captured_at_ingame": "2031-07-02",
    "ingame_days_elapsed": 70,
    "zones_delta": { "residential": { "from": 404, "to": 412, "delta": 8 } },
    "district_zone_deltas": { "Pine Quarter": { "residential": { "from": 239, "to": 245, "delta": 6 } } },
    "building_churn": {
      "total_demolished": 4,
      "total_constructed": 12,
      "demolitions_by_district": { "Pine Quarter": { "residential": 4 } },
      "constructions_by_district": { "Pine Quarter": { "residential": 10 }, "_unassigned": { "residential": 2 } }
    },
    "named_buildings": {
      "added": [],
      "removed": [],
      "renamed": [ { "id": "91602-1", "from": "Elementary School", "to": "Inger Brevik Elementary", "type": "service", "district": "Pine Quarter" } ]
    },
    "outside_connections": { "added": [], "removed": [], "changed": [] },
    "water_sources": { "added": [], "removed": [], "changed": [] },
    "politics": { "stage": { "from": "CandidatesSelected", "to": "PollReleased" } }
  },
  "trade": {
    "source": "InfoLoomTwo",
    "mod_version": "1.22.1.0",
    "imports": [ { "resource": "Petrochemicals", "amount_per_day": 1820, "buy_cost": 0.031412 } ],
    "exports": [ { "resource": "Timber", "amount_per_day": 940, "sell_cost": 0.012087 } ]
  },
  "labor": {
    "source": "InfoLoomTwo",
    "mod_version": "1.22.1.0",
    "workforce": {
      "by_education_level": [
        { "level": "Uneducated", "total": 90, "employed": 62, "unemployed": 30, "unemployment_rate": 33.3, "employable": 30, "commuting_out": 2, "underemployed": 0, "homeless": 1 },
        { "level": "PoorlyEducated", "total": 180, "employed": 140, "unemployed": 41, "unemployment_rate": 22.8, "employable": 52, "commuting_out": 1, "underemployed": 11, "homeless": 0 },
        { "level": "Educated", "total": 300, "employed": 272, "unemployed": 30, "unemployment_rate": 10.0, "employable": 150, "commuting_out": 2, "underemployed": 121, "homeless": 1 },
        { "level": "WellEducated", "total": 170, "employed": 158, "unemployed": 13, "unemployment_rate": 7.6, "employable": 103, "commuting_out": 1, "underemployed": 90, "homeless": 0 },
        { "level": "HighlyEducated", "total": 90, "employed": 83, "unemployed": 7, "unemployment_rate": 7.8, "employable": 70, "commuting_out": 0, "underemployed": 63, "homeless": 0 }
      ],
      "totals": { "level": "Totals", "total": 830, "employed": 715, "unemployed": 121, "unemployment_rate": 14.6, "employable": 405, "commuting_out": 6, "underemployed": 285, "homeless": 2 }
    },
    "age_distribution": {
      "lifecycle": [
        { "band": "Child", "total": 410, "working": 0, "students": 360, "unemployed": 0, "retired": 0, "education": { "uneducated": 250, "poorly_educated": 160, "educated": 0, "well_educated": 0, "highly_educated": 0 } },
        { "band": "Teen", "total": 150, "working": 40, "students": 95, "unemployed": 0, "retired": 0, "education": { "uneducated": 20, "poorly_educated": 70, "educated": 40, "well_educated": 20, "highly_educated": 0 } },
        { "band": "Adult", "total": 1050, "working": 675, "students": 280, "unemployed": 95, "retired": 0, "education": { "uneducated": 70, "poorly_educated": 240, "educated": 400, "well_educated": 240, "highly_educated": 100 } },
        { "band": "Elderly", "total": 232, "working": 0, "students": 12, "unemployed": 0, "retired": 220, "education": { "uneducated": 12, "poorly_educated": 80, "educated": 90, "well_educated": 35, "highly_educated": 15 } }
      ],
      "totals": { "all_citizens": 1958, "locals": 1842, "tourists": 76, "commuters": 12, "students": 747, "workers": 715, "oldest_citizen_age_days": 101, "moving_away": 28, "dead": 0, "homeless": 3 }
    }
  },
  "services": {
    "education": {
      "city": {
        "schools": 2,
        "enrolled": 455,
        "capacity": 2400,
        "utilization": 0.19,
        "by_tier": {
          "elementary": { "schools": 1, "enrolled": 360, "capacity": 650, "utilization": 0.55 },
          "secondary": { "schools": 1, "enrolled": 95, "capacity": 1750, "utilization": 0.05 }
        }
      },
      "schools": [
        { "name": "Inger Brevik Elementary", "district": "Pine Quarter", "tier": "elementary", "education_level": 1, "enrolled": 360, "capacity": 650, "utilization": 0.55 },
        { "name": "Halverson Crossing High School", "district": null, "tier": "secondary", "education_level": 2, "enrolled": 95, "capacity": 1750, "utilization": 0.05 }
      ]
    },
    "civic_buildings": [
      { "id": "91602-1", "name": "Inger Brevik Elementary", "category": "education", "prefab_name": "ElementarySchool01", "district": "Pine Quarter", "has_custom_name": true },
      { "id": "91788-1", "name": "Fire House", "category": "fire", "prefab_name": "FireHouse01", "district": null, "has_custom_name": false }
    ]
  }
}
```

## Known issues

- **`mod_version` lags the release.** It is the assembly version from the project file (0.5.0.0), not the published version (0.8.0).
- **Dates use the machine's culture.** The format strings are applied without an invariant culture, so a system with a non-Gregorian calendar or a `.` time separator would emit different text.
