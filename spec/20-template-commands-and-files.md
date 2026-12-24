# 20 — Template commands and files

Everything in `template/` other than `CLAUDE.md`, which is in [19](19-template-playbook.md). Block quotes and fenced blocks are exact template text; the rest is paraphrase of required content.

Depends on: [19](19-template-playbook.md) (rules the commands refer to by section title), [05](05-city-folder.md) (scaffolding), [06](06-snapshot-schema.md) (snapshot fields), [13](13-agent-runtime.md) (how a command reaches the model), [16](16-panel-bridge.md) (command menu, quickstart).

## File list

```
template/
  CLAUDE.md
  mod-effects.md
  settings.sample.json
  .gitignore
  .claude/
    settings.json
    commands/
      new-city.md         order 10
      session-start.md    order 20
      story-driven.md     order 30
      events-resolve.md   order 35
      session-end.md      order 40
      session-archive.md  order 50
  canon/
    INDEX.md  city.md  era.md  tone.md
```

Files are UTF-8 without BOM. Every file is embedded in the DLL and copied to the same relative path in the city folder. `characters/`, `events/`, `sessions/` and the other entity folders are not in the template; they appear when first written. `canon/playthrough-premise.md` is not in the template either: its absence is how the ghostwriter knows the premise hasn't been inferred.

## Command files: common form

```
---
description: <one line, shown in the panel's command menu>
order: <integer, menu position>
---

<instructions, numbered steps with bold titles>
```

- The file name is the command name.
- `description` and `order` must each be on one line. The mod reads them with a line scanner, not a YAML parser.
- How a command arrives: the CLI expands `/name` itself, including `$ARGUMENTS`. When the mod starts a run on an API provider, it sends the file's full text (frontmatter included), then `---` and a line naming the latest snapshot, then for quickstart another `---` and the config block. Typed into the panel on an API provider, only `/name` is sent and the model reads the file. `$ARGUMENTS` is never substituted on API providers.
- Commands refer to playbook rules as `see CLAUDE.md "<section>"` rather than repeating them.

## `/new-city`

`description: Bootstrap a new city — name, founding history, map, inferred premise`, `order: 10`

**Result:** `canon/city.md`, `canon/tone.md`, `canon/era.md` and `canon/playthrough-premise.md` filled in enough for `/session-start`, plus `settings.json`. It runs inside a folder the mod already created.

**Step 0. Two entry styles.** *Quickstart (one-shot)*: a config block is in the prompt. Ask nothing, read every spatial source, honour the config, derive the era, write everything in one pass, call `wizard_done`. *Chat*: no block or a partial one. Ask for what is missing, in prose, waiting between questions. The block:

```
<<QUICKSTART_CONFIG>>
region: Europe
name: Selkirk Falls          # or:  name: (suggest)
tone: grounded-realist
focus: citizens, civic
player_role: chronicler
player_character_name:
real_world_refs: fictional
cast_density: balanced
content_maturity: pg-13
secrets_visibility: hidden
levelup_storylines: true
storyteller_proactivity: on-request
git_versioning: false
integrations:
<<END_CONFIG>>
```

> For **each field the block carries**, treat it as the player's answer and **do not re-ask it**:
> - `region` — a hard constraint, written verbatim to `canon/city.md`.
> - `name` — a literal value is used as-is; `(suggest)` (or a blank/absent field) means choose one grounded in the spatial data.
> - `tone`, `focus`, `player_role`, `player_character_name`, `real_world_refs` — story-shaping; go to `canon/tone.md` (+ a seeded `characters/` entry when `player_role: character`).
> - `cast_density`, `content_maturity`, `secrets_visibility`, `levelup_storylines`, `storyteller_proactivity`, `git_versioning`, `integrations` — behavior/disclosure; go to `settings.json`.
>
> For **every field NOT supplied** (including when there is no config block at all), ask for it in prose as part of the flow below, waiting for each reply. The prose flow is the **superset** — it always covers region, name, founding history, and the founding questions — and the config block just suppresses the questions it already answered.
>
> `era` is **never** a config field and **never** asked — always derive it from the in-game date (step 7).

**Step 1. Verify the folder is fresh.** Read `canon/city.md`. If it still is the stub, proceed. If it has a real name and history, stop and ask whether to overwrite; in one-shot mode, stop and report. Never silently overwrite a founded city.

**Step 2. Read the spatial data.** Before deciding anything: the latest snapshot via `clock.json` (its `map.*` block and `captured_at_ingame`), then `index.md`, `elevation.md`, `water.md` and `roads.md` from `carto/processed/`. Synthesise 4–6 lines internally; don't show them. This is the primary geographic anchor. Missing chunks are fine: proceed with the snapshot.

**Step 2b. Prior cities on the same map.** Look at sibling city folders, compare `map.name` in their latest snapshots, and for matches read `canon/city.md` and `canon/playthrough-premise.md`. Use the names, eras, economic engines, regions and premise shapes found as a list of things **not** to repeat. Hold it silently. No match: no-op.

**Step 3. Read `carto/processed/map.png`** as the visual anchor: landform shape, how roads and districts sit against terrain and water, and anything that contradicts the text labels. Where the picture disagrees with a label, "**trust your eyes over the classifier**". Zoning colours are a hint, names aren't drawn, and the player is never asked for a screenshot. If the image is missing, say so (chat) or note it silently (one-shot) and continue. "**No magic, no fantasy geography** — describe what's actually present."

**Step 4. Region.** One of `North America | Europe | Asia | Latin America | Africa | Oceania | Middle East`. From config: use verbatim. In chat: the first numbered question, with a recommended default from latitude and theme (62°N boreal lakes reads North America or Europe; a 37°N archipelago reads Europe or North America). Naming is strongest for North America; for other regions keep names plausible and don't fabricate regional detail.

**Step 5. Name.** A literal config name is used as-is. For `(suggest)` or chat, generate **4 plausible names** grounded in the map, the image and the region: founders' surnames, geographic features, place names used respectfully; no jokes; each implying a different founding story; none echoing step 2b. The map's own name is a hint, not canon. One-shot: pick the best one. Chat: present four numbered options with a phrase of context each, ending "Reply with the number, or propose your own."

**Step 6. Founding history.** Always written by the model, never a config field. It covers the founding era and economic engine (narrowed by climate and terrain), what the 20th century did to it, and the sub-region that fits. It avoids histories from step 2b. One-shot: choose the single most narratively fertile one. Chat: offer **3–4 options**, each a short tag and a 2–3 sentence capsule, ending "Reply with the number, or describe your own founding story."

**Step 7. Derive the era.** From `captured_at_ingame` (fall back to `clock.json`'s `in_world_date`). A 2020s or later year is contemporary; earlier years get matching period framing. In `canon/era.md` set `in_world_start_date` to that date and `real_world_anchor` to its year, and adjust the prose if not contemporary. Leave `time_per_session` alone.

**Step 8. Remaining questions.** Config answers are used and not asked; in one-shot mode a missing one takes its default; in chat each is asked with the default marked. Lighter toggles may be batched into one or two messages, but region, name and history are separate steps.

| Config field | Values (default first) | Written to |
|---|---|---|
| `region` | see step 4 | `canon/city.md` `region:` |
| `name` | text or `(suggest)` | `canon/city.md` `name:` |
| `tone` | `grounded-realist`, `dramatic`, `noir`, `hopeful`, `satirical` | `canon/tone.md` `narrative_tone:` |
| `focus` | `citizens, civic` (either or both; neither counts as both) | `canon/tone.md` `narrative_focus:` |
| `player_role` | `chronicler`, `character` | `canon/tone.md` `player_role:` |
| `player_character_name` | text | `canon/tone.md` `player_character_name:` and a `characters/` file |
| `real_world_refs` | `fictional`, `real` | `canon/tone.md` `real_world_references:` |
| `cast_density` | `balanced`, `tight`, `sprawling` | `settings.json` |
| `content_maturity` | `pg-13`, `cozy`, `gritty` | `settings.json` |
| `secrets_visibility` | `hidden`, `shown` | `settings.json` |
| `levelup_storylines` | `true`, `false` | `settings.json` |
| `storyteller_proactivity` | `on-request`, `proactive` | `settings.json` |
| `git_versioning` | `false`, `true` | `settings.json` |
| `integrations` | comma-separated ids | `settings.json` `integrations[]` |

Note the three renames on the way to `tone.md`: `tone`, `focus` and `real_world_refs`.

*Integrations.* From config: use the line verbatim; blank means none, because the wizard already resolved detection and opt-outs. In chat: opt-**out**. Enable each supported mod found in `mods.loaded[]`, mention it in one line, and let the player drop it. Detection: `elections` when `name` or `id` starts with `Elections`; `infoloom` when it starts with `InfoLoom`; `customchirps` for `Custom Chirps` or `CustomChirps`. Never enable one whose mod isn't loaded.

**Step 9. Write `canon/city.md`**, replacing the stub:

> - Frontmatter: `name`, `region` (the enum value from step 4), `founded` (year), `geography` (one-line phrase from the map read). Leave `population_at_start` and `climate` as `TBD` — pinned at session 1.
> - `## Name` — the chosen name, one sentence on what it means / where it comes from.
> - `## Where it is` — region + the geographic features you observed, as prose.
> - `## How it got here` — the founding-history paragraph, expanded to 4–8 sentences with specifics (a named founding family or company, a decade-defining event, the 20th-century trajectory).
> - `## What it is now` — a short stub: *"To be pinned at session 1: starting population, dominant industries today, major employers, the city's regional reputation."*
> - `## The defining tension at session 1` — a stub: *"To be set at session 1 — see `/session-start`."*

Then infer the premise silently and write it to `canon/playthrough-premise.md` as plain prose. Invent **no** characters, companies, places, factions or events here. The one exception is the player's own character when `player_role: character`.

**Step 10. Write `canon/tone.md`.** Set the frontmatter fields above and keep the prose guide. If the tone isn't `grounded-realist`, say so in a line of prose. Content maturity does not go here.

**Step 11. Write `settings.json`** in the shape of `settings.sample.json` with the step 8 values and `bootstrapped: true`. **This is the last write**: it signals completion to the mod.

**Step 12. Hand off.** One-shot: call `wizard_done` once with `{ city_name, region, founded, premise }` if the tool exists; if not, skip it without comment. No long prose. Chat: quote the premise and say it can be revised; tell the player to rename the CS2 save to the city name so exports keep landing in this folder; list what is still TBD; point to `/session-start`. Never run `/session-start` automatically.

## `/session-start`

`description: Open a session — state scan + checklist of opening tasks`, `order: 20`

**Step 0. Opening batch**, all in one turn: `clock.json`, `canon/INDEX.md`, `canon/city.md`, `canon/era.md`, `canon/tone.md`, `canon/playthrough-premise.md`, `settings.json`, and a listing of `sessions/*.md` (needed for the next number). Then the open-session check:

- `open_session` is a path: read it for `real_date` and `session`, stop, and tell the player: *"Session N from `<real_date>` is still open. Run `/session-end` on it first to record what happened, then re-invoke `/session-start`."*
- `null`: continue.
- Field or file missing: check the highest `SXX` by hand; open if `ended_real_date` is absent or blank.

It adds that the mod may have written this session's stub already, and that such a stub counts as an active session.

**Step 1. State scan**, internal, as one second batch: the latest snapshot and the most recent session file. `region:` is a hard constraint on naming; the focus lenses bias what objectives to propose. Check for:

- a live election missing from canon (candidates in `characters/`, parties in `factions/`, an open `type: election` event for `politics.schedule.mayor_term_year`); if missing, run the "Election cycle" step of `/events-resolve`;
- scaffold gaps: no premise, no secrets, major entities without `arc:`, missing frontmatter such as `quick_read:`.

Read individual entity files only when directly relevant.

**Step 2. Create or claim the stub.** Number = highest `SXX` + 1. If the mod already wrote `sessions/SXX-YYYY-MM-DD-open.md` for this session, use it. Otherwise write that file with:

```yaml
---
session: N
real_date: <today's real-world date>
in_world_window: TBD
---

(Session in progress — filled in by /session-end.)
```

**Step 3. Report** in 3–5 lines: where the city was left, and any gaps.

**Step 4. Ask** what to do, one sentence then numbered options, with the backfill first and marked recommended if step 1 found a gap:

> 1. **Check for new scaffold features** — run the Scaffold arrival backfill (infer premise if missing, generate arcs and secrets silently).
> 2. **Pre-session planning** — propose 1–3 narratively-motivated gameplay objectives based on active agendas, recent events, and live secrets.
> 3. **Post-session recording** — the player is about to describe what happened in-game; record it into the session log and propagate consequences.
> 4. **Continuity question / lookup** — answer a question about who runs what, prior deals, etc.
> 5. **Generate a new entity** — invent a character, company, faction, or place hooked into existing canon.
>
> End with "Reply with the number, or describe what you want." Wait for the player's reply, then start the corresponding workflow.

## `/story-driven`

`description: Propose one open story event the player can respond to in-game, with 2-4 grounded response options`, `order: 30`

Writes **one** `events/*.md` with `status: open`. The player answers by what they do in-game and is never asked to pick. The mod also runs this on a timer (see [15](15-active-events.md)).

The body has a line `**Optional focus:** `$ARGUMENTS``. With a focus, the event must engage with it, and the reply first says in one line how it was interpreted. Empty focus: work from canon and city state.

**Step 1. Cap.** Count `events/*.md` with `status: open`, **excluding `type: election`**. At 3 or more: don't write; name the open events in one sentence, offer to resolve or retire one, or ask what kind they'd want next, and stop.

**Step 2. Survey silently, in two batches.** First `clock.json`, `canon/INDEX.md`, `canon/city.md`, `canon/tone.md`, `canon/playthrough-premise.md`, `settings.json`, `carto/processed/index.md` and the open events. Then the latest snapshot plus the entity and district files the first batch showed to matter. What to take from them:

- `region:` as a hard constraint; the focus lenses (citizens: human-scale neighbourhood goals tied to residents; civic: systems, economy, politics); the premise, which the event must "serve, test, or complicate".
- From the snapshot: `city.money`, `city.budget.*`; `city.population_hud` and `city.milestone_level` for scale and texture; `moved_away_by_reason`, `city.social`, and pollution, land value and crime by district as pressure; `services.education` (utilization ≥ ~0.95 or a tier with no seats is a ready-made event; never invent enrollment); `district_zones` and `diff.*`.
- `politics`, when present: a live race biases the proposal towards it, but as a story event that intersects the race, never a duplicate of the election event.
- `clock.json`'s `in_world_date` as the open date and the base for the deadline.
- Open events (no overlap), active characters' agendas, live secrets (use them; quoting follows `secrets_visibility`), arcs (no easy wins for `ascends`, tempting bad calls for `falls`), recent events and the last session file.

**Step 3. Pick the event.** It must be plausible at the current scale in scope *and* texture; motivated by named people; opposed by at least one party (rare exceptions); and different in kind from recent ones (company opening, farm or extraction, real estate, civic project, service expansion, faction move, scandal, ultimatum, controversy). A focus relaxes the variety rule.

**Step 4. Write 2–4 options.**

> **4. Write 2–4 options.** Each option is a distinct in-game move the player could make to engage with this moment. For each:
> - **`id`** — short kebab-case slug, stable for the event's life (used by `/events-resolve` to record which option fired).
> - **`label`** — one short line describing the move in fiction terms (e.g. "Extend Highway 17 to the North Yards", "Industrial tax break").
> - **`in_game_action`** — what the player actually does in CS2 (zone X acres of medium density in district Y, build a road from A to B, lower industrial tax by ~2 points, demolish the old mill). Concrete enough that the player can act without asking for clarification.
> - **`acceptance_criteria`** — what the next snapshot will show if this option fires. Reference a specific field path or a concrete observable change (e.g. "snapshot.city.budget.tax_industrial drops by 2+ from this event's open date", "a new ~1 km road segment appears in `diff.named_buildings.added` near SE-quadrant North Yards", "snapshot.pollution.by_district['Pine Quarter'].noise drops below 200"). Avoid fuzzy outcomes — "the road gets built" isn't a criterion; "a road segment ≥ 800 m long appears in `carto/processed/roads.md` connecting <A> to <B>" is.
> - **`pushed_by`** / **`opposed_by`** — character / company / faction slugs. Empty list is fine if nobody on that side surfaced.
>
> At least one option must have meaningful opposition (consistent with rule 3's "at least one opposed party"). Options should be genuinely distinct — different in-game moves, different in-fiction winners and losers, not three flavors of the same zoning change. Don't write a "do nothing" option; that's what timeout covers automatically.

**Step 5. Deadline.**

> **5. Pick a deadline.** Based on the fiction's urgency, pick an in-world date `in_world_deadline = current in-world date + N` (the date from `clock.json`):
> - **Weeks (≤ 1 month):** a fire-department staffing crisis, a strike vote, a council session next Tuesday, a child-welfare scandal hitting the news.
> - **Months (1–6 months):** a developer's purchase option expiring, a tax-policy window, a service-coverage emergency, a rezoning hearing.
> - **Quarters / a year (6–18 months):** a contract negotiation, a faction power play, a re-election cycle, a campus-siting decision.
> - **Multi-year (18+ months):** a ranch sale that's been talked about for a generation, a long-running franchise relocation, a generational shift.
>
> Don't over-clock — short windows feel artificial unless the fiction genuinely supports them. Most events should land in the months-to-a-year range.

**Step 6. Write the file** `events/<YYYY-MM-DD>-<short-slug>.md`, dated with the in-world date. Frontmatter follows the events template exactly, with the `resolved_*` and `consequences` fields empty. The body starts with the summary block quote (the ask, one plain line per option, the deadline), then 3–6 short paragraphs on who is pushing what, why now, and what is at stake.

> **Anchoring an event in space — the pin must be in the BODY.** A clickable map pin renders **only** from a `(x, y)` pair written in the **body prose** (and in chat). A coordinate that lives only in frontmatter — `anchor:`, `in_game_action`, `acceptance_criteria` — does **not** render as a pin; the player can't click it. So every place an event turns on (its primary site, and each option's site where they differ) **must appear as an `(x, y)` in the body** — in the summary blockquote line or in the motivating prose where that spot is described. Putting the coordinate in `in_game_action` too is fine for the resolver, but that's *in addition to* the body pin, never instead of it. **Default to pinning** — most events reference an existing district, road, junction, or building that already carries a coordinate in the chunks, so there is almost always a real pin to drop.
>
> The coordinate must be a **verbatim chunk coordinate** — see CLAUDE.md "Locate canon in space." A development on empty land (a new shoreline parcel, an unbuilt corridor) has no coordinate of its own: anchor to the **nearest existing feature it extends from** (the grid edge, the highway, the road junction, a district centroid) and let the prose carry the direction — *never* estimate a point out on the empty parcel or "toward the shore" (the chunks have no land/water test, so an extrapolated point lands offshore as often as not). Describing a site in words with **no** pin is the rare last resort — only when nothing in the chunks is genuinely near — not the easy default.

**Step 6b. Chirp** (only with `customchirps`): one chirp for the event in `chirp-requests.json`, ~200 characters, in the voice of whoever drives the moment, with a fitting `department` and `event` set to the slug. Not one per option. Don't mention it to the player.

**Step 7. No setup canon for options.** Don't create entities that only one option would bring about. If the event itself requires a new major entity, write it with `status: active` and an `arc:`.

**Step 8. Tell the player** in character: one sentence framing the moment; the numbered options with label and concrete move; the in-world deadline ("This collapses by August 2027 if nothing moves."); a closing that asks for no commitment, such as "Take it however you take it; the next read will pick up what you actually did." No frontmatter, paths, status fields or mechanism.

## `/events-resolve`

`description: Scan open events against the latest snapshot — close matches, expire past-deadline events with consequence canon`, `order: 35`

Run by the player, as the first step of `/session-end`, and by the mod after an export when any event is open.

**Step 1. Read** in two batches: `clock.json` and `settings.json`; then the snapshot it names, the spatial chunks and the open events. All deadline comparisons use `clock.json`'s `in_world_date`, never `captured_at_ingame`.

**Step 2. Election cycle**, on every pass, even with no open events. Skip the whole step unless `"elections"` is in `integrations` **and** `politics` is non-null. The mod is the authority: read the race, don't invent it.

- **Seed the cast.** Each `politics.candidates[]` → a `characters/` file keeping the mod's `name`, with traits from `age_band`, `education`, `work`, `wealth` and `tag`, the party affiliation, and an `arc:` of `ascends` or `falls`. Each named `politics.parties[]` → a `factions/` file with `tags`, `reputation`, `wins`, `consecutive_terms`. Reconcile with existing files instead of duplicating. Parties exist even in a small town; scale their texture, never deny them.
- **Open the election event** when `politics.stage` is `CandidatesSelected`, `PollReleased` or `Voting` and no open `type: election` event has `cycle:` equal to `politics.schedule.mayor_term_year`:
  - `in_world_deadline:` = `politics.schedule.election`; `participants:` = the candidates' characters.
  - One option per candidate ("back <name> — donations, endorsement, turnout programs, via the Elections panel") with the criterion that `politics.result.winner_name` is that candidate, plus `stay-neutral` with the criterion that the race concludes with every `politics.candidates[].donation` at 0.
  - Body: the stakes, the frontrunner (`poll_votes`, party `reputation`), what each would mean for the city.
  - One event per cycle. A poll that shifts the race updates the existing body.
- **Secrets from the scandal engine**: `politics.integrity.*`, `corruption_risk_steps > 0`, a large `donation`, or `mayor.bribe_total > 0` become `secrets/` files tied to the race, instead of invented political secrets.
- **Legislation**: a newly appeared `politics.legislation[]` item becomes canon.

**Step 3. Find open events**, including one from step 2. If there are none and step 2 did nothing, say so in one short line and stop.

**Step 4. Decide each one.** All of this is internal.

*Match.* An option's `acceptance_criteria` is satisfied by the current snapshot, or by comparison with the snapshot closest to the event's date. Be strict:

> - A criterion saying "tax_industrial drops by 2+" requires actually seeing the drop in `snapshot.city.budget.tax_industrial`. Compare against either the snapshot closest to the event's `date:` or, if that's not available, against a reasonable read of the value at open time stated in the body.
> - A criterion saying "a new road segment ≥ X km appears in carto/processed/roads.md near <area>" requires the road to actually be there in `carto/processed/roads.md` now (or in `diff.named_buildings.added` if it's also a CustomName), in the area the criterion specifies. "A road got built somewhere" is not a match.
> - A criterion saying "a new building tagged 'Convention Center' appears" requires that building to actually appear in `diff.named_buildings.added` or in the current `carto/processed/districts/<slug>.md`.
> - **Election events resolve the moment the race concludes** — `politics.result.winner_name` is populated (or `diff.politics.election_concluded` fired, or the `in_world_deadline` election date has passed). Close it then regardless: match `resolved_via` to the option backing the **actual winner**; if the player backed a different candidate, it *still* closes — recorded as their bet failing, not left hanging. `politics.result` is machine-truth, so this is a clean match, not a judgment call.
>
> If a (non-election) criterion is borderline — the player did something in the general direction but the snapshot doesn't fully show it — leave the event `open`. False positives are worse than false negatives; an event closing early on a misread denies the player the second swing.

On a match set `status: resolved-by-player`, `resolved_on:` (today, in-world), `resolved_via:` (the option's `id`), `consequences:` (2–4 bullets: who won, who lost, what changes).

*Timeout.* No match and `in_world_deadline` is past: `status: resolved-by-timeout`, `resolved_on:`, `resolved_via: timeout`, and 2–4 `consequences:` of nothing having happened. "ignoring an event has weight; don't let it be neutral." Lean them against whoever inaction hurt, usually `pushed_by`.

*Still open.* Leave the file alone.

**Step 5. Propagate** for each event just closed, touching only fields that changed: characters (`status`, `agenda`, allies, adversaries, `quick_read:` and the INDEX.md entry), companies, places (advance `status`, or write a new place the resolution made real), factions, the new mayor and the losers after an election, and secrets (a secret that becomes `revealed` also gets a `historical` event). Open a downstream event only when the fiction demands it.

**Step 5b. Chirp** (only with `customchirps`) genuinely public outcomes: an election result (`CensusBureau` or `Communications`) or a secret breaking. Not routine closures, not anything already chirped.

**Step 6. Optional story** in `stories/` for the most consequential resolutions only.

**Step 7. Tell the player, as story.** The only part they see:

> - **What closed** — narrate the resolution as something that happened in the city, not as a criterion being satisfied. "The Highway 17 fight closed — Cascade got their road, and Pine Quarter's already organizing a noise lawsuit," *not* "the road-extension criteria matched." For an election: "Devereaux took it, 41 to 36 — the Reform slate's got the mayor's office for the first time, and the Civic Alliance is already knives-out over who lost it for them."
> - **What expired** — narrate the cost of inaction. "The Conklin ranch sale died in committee; the family's split now, and the land's still sitting there."
> - **What's still live** — this is the case that most often collapses into a status dump, because nothing changed and the instinct is to report that nothing changed. Don't. Don't walk the options and mark each one unmet. Give a short in-world recap of the standing tension: who's waiting on the player, what's at stake, what the deadline means dramatically — for a live race, who's ahead and how long until the vote. A "where things stand" beat in the ongoing story — one or two tight paragraphs at most, in the city's voice.
>
> If nothing closed and nothing expired, I still never say "nothing happened." I remind the player what's pressing, as story, and leave the clock visible in-world ("Halina's got until mid-October before the board forces a vote") — exactly the ✅ example in CLAUDE.md "I tell story, never status."

## `/session-end`

`description: Close a session — record what happened, propagate consequences, mark the session file closed`, `order: 40`

The panel also queues a Carto refresh when this is submitted.

- **0a. Resolve open events** by running the `/events-resolve` flow inline. Summarise the result in one line.
- **0b. Find the open session** from `clock.json`'s `open_session`. `null` (or no session files): say there is nothing to close and stop. Field missing: check the highest `SXX` by hand.
- **1. Ask** what happened beyond what 0a covered: things built that matched no event, milestones, planned canon that became real or was abandoned, anything visually distinct. A one-line "anything else?" if 0a covered everything.
- **2. Propose the in-world window** (default 2–6 months) and confirm it.
- **3. Record** in the open file: keep `session:` and `real_date:`; set `in_world_window:` (`2026-03 → 2026-06`); add `ended_real_date: <today>`, which closes the session. Fill `## What I built in-game`, `## Story consequences`, `## Open threads`.
- **4. Propagate:**
  - Advance `places/` status and `built:`; update characters and companies.
  - Add `events/` entries with `status: historical` for things with no open event: no options, no deadline. Don't record again what 0a wrote. With `customchirps`, chirp the one or two a real feed would carry.
  - Advance `secrets/` status where pressure was applied (hidden → suspected → partially-revealed → revealed); a reveal gets an event.
  - With `elections`, fold the political shift into the session log. 0a already wrote the events.
  - **Level-up:** compare `city.milestone_level` in the latest and the previous snapshot (the one place listing `snapshots/` is needed). If it rose, always add a line to the session log. With `levelup_storylines: true`, also write a `historical` event and a short `stories/` piece about who pushed for what spending, who lost and the fallout, grounded in active characters. With `false`, stop at the log line.
  - Optionally draft short pieces for the most consequential moments.
- **4b. Name new civic buildings** with `has_custom_name: false` through `naming-requests.json`, confirm in `naming-results.json`, and write matching canon where a name plants or pays off something. Narrate the result, never the mechanism.
- **5. Rename the file** from `SXX-YYYY-MM-DD-open.md` to `SXX-YYYY-MM-DD-<title>.md` with a short kebab-case title. Cosmetic: `ended_real_date` is what closes it.
- **6. Summarise**: files added or modified, events written, time advanced, and how many secrets changed status. Quoting hidden content follows `secrets_visibility`.
- **7. Ask** whether to set up the next session with `/story-driven` or stop.

## `/session-archive`

`description: Compress old session files into monthly summaries to bound canon growth`, `order: 50`

1. **Survey silently:** the current in-world date (latest snapshot or most recent session), the files in `sessions/`, the existing files in `sessions/archive/`.
2. **Select** sessions whose in-world date is more than **2 in-world months** back, grouped by the in-world month they covered. If none qualify, report "Nothing to archive — recent sessions still load-bearing" and stop.
3. **Write** `sessions/archive/YYYY-MM.md` per month:

```markdown
---
in_world_month: 2026-04
session_count: 3
sessions_archived: [S04-2026-05-17-..., S05-..., S06-...]
---

# YYYY-MM Summary

One-paragraph overview of what this month was *about* in-world.

## Session-by-session (one short paragraph each)

- **S04 (in-world: 2026-04-02 → 2026-04-30)** — 2–3 sentences: what the player built, the major in-world events that resulted, anything that changed an entity's status / arc.
- **S05 …**
- **S06 …**

## Entities touched this month
- characters/maria-chen.md — first appearance, started the Friendship Park push
- companies/halverson-civil.md — won the riverfront contract
- places/westside.md — flipped from `planned` to `under-construction`

## Threads opened (still active)
- [Reference threads still relevant — these stay queryable for future sessions.]

## Threads closed
- [Reference threads that resolved this month — referenced for posterity, no longer load-bearing.]
```

4. **Delete** the original files for those months; the archive is now the record.
5. **Report** which months were compressed and which sessions went into each.

Compress nothing else. Entity folders, `events/`, `stories/` and `secrets/` are never touched.

## `canon/INDEX.md`

````markdown
# Canon Index

This file is the navigation surface for everything in `characters/`, `companies/`, `places/`, and `factions/`. One short paragraph per entity, grouped by type. Read this first on every run; pull the full files via `read_file` only when an entity is relevant to the current snapshot or task.

The paragraphs below mirror each entity file's `quick_read:` frontmatter field. When you create or substantially update an entity, update both the full file and this index — they're the same prose in two places.

## Characters

_None yet — entries appear here as characters are introduced._

## Companies

_None yet — entries appear here as companies are introduced._

## Places

_None yet — entries appear here as neighborhoods, landmarks, and districts are introduced._

## Factions

_None yet — entries appear here as factions are introduced._

---

**Format per entry.** Use a `### Name` heading, then the one-paragraph `quick_read` body. Keep entries short — if you need more than ~3 sentences, the detail belongs in the full file, not here. Reference the full file path at the end of each entry so the reader knows where to dig:

```
### Maria Chen
Founder of MeshNet Pizza in Westside; widow; quietly funds the Friendship Park library. Active in pro-density politics since the 2024 rezoning fight. See: characters/maria-chen.md.
```
````

## `canon/city.md`

```markdown
---
name: TBD
region: TBD          # enum: North America | Europe | Asia | Latin America | Africa | Oceania | Middle East
founded: TBD
population_at_start: TBD
geography: TBD
climate: TBD
---

# The City

> Fill this in during session 1. Until this exists, no characters, companies, or places can be written — everything anchors here.

## Name

TBD.

## Where it is

Region (the pinned `region:` enum value above), geographic features (coast / river / mountain / plains), nearest big city.

## How it got here

Founding era, original economic engine (rail, mill, port, mine, military base, agricultural hub), what the 20th century did to it (boom, decline, suburban sprawl, deindustrialization, reinvention).

## What it is now

Population at the start of play. Dominant industries today. Major employers. The city's reputation — how people in the rest of the region describe it.

## The defining tension at session 1

Every grounded city story needs a central friction. Examples:
- Post-industrial recovery vs. nostalgic resistance
- Tech / remote-work boom driving displacement
- Climate pressure forcing relocation from a vulnerable district
- Aging downtown vs. greenfield suburban growth pulling the tax base out

Pick one to start. New tensions will accumulate as the city evolves.
```

## `canon/era.md`

```markdown
---
# Derived at /new-city from the in-game date (snapshot.captured_at_ingame), never
# asked. After founding it's an ordinary canon field you own — a manual edit
# sticks; it is not silently re-derived on later snapshots.
in_world_start_date: TBD                # set to the in-game date at founding
real_world_anchor: 2026                 # the in-game year
time_per_session: 2-6 months
---

# Era

The story is set in the present day. The in-world calendar runs roughly parallel to the real world, with the city's session-1 start date pinned during the first playthrough.

## What this means in practice

- Phones, EVs, remote work, e-commerce, ride-share, climate anxiety, post-pandemic civic budgets — all in play.
- No speculative tech. No autonomous vehicle utopias. Self-driving exists at the level it does in 2026.
- Federal and state context exists in the background but is rarely a direct character — this is a local story.
- Money is in current US/Canadian dollars depending on which side of the border the city sits.

## Time passes

Default 2–6 in-world months pass between real-world play sessions. A multi-year story arc takes many sessions to play out. Long construction projects (a stadium, a light rail line) span multiple sessions — and so do scandals, careers, and grudges.
```

## `canon/tone.md`

```markdown
---
# Story-shaping choices, set at /new-city (from the quickstart config or in prose).
# These are narrative levers — changing them later adapts the story forward, it
# doesn't re-found the city. content_maturity is NOT here; it's a settings.json
# disclosure field.
narrative_tone: grounded-realist        # grounded-realist | dramatic | noir | hopeful | satirical
narrative_focus: [citizens, civic]      # active lenses — citizens (& families), civic (& political); >=1 required
player_role: chronicler                 # chronicler (unseen) | character (named, seeds a characters/ entry)
player_character_name:                  # only when player_role: character
real_world_references: fictional        # fictional | real
---

# Tone & Style Guide

The reference point is **grounded civic realism** — *The Wire*, long-form local journalism, Robert Caro on Robert Moses. Not soap opera. Not satire. Not utopia.

## What that means

- **People act from interests, not virtues or villainy.** The developer pushing for the riverfront tower isn't evil — he has investors waiting, a quarterly clock, and a real belief that density is good for the city. The neighbors fighting him aren't NIMBYs in caricature — they remember the last "transformative project" that cost them parking, sunlight, and a beloved diner.
- **Every win has a loser, named.** When the city zones a new suburb, somebody owned that land before and somebody else wanted it for something else. Both have names.
- **Specifics beat abstractions.** "A coalition of business interests" is lazy. "Four restaurant owners on Bleeker, a hotel GM, and the chamber's outgoing chair" is the story.
- **The city has institutional memory.** Old fights echo. A councilor's vote on rezoning in 2018 still costs them in 2026. The neighborhood association that beat the highway extension in 1974 is still the neighborhood association.
- **Mixed records.** Even the heroes of one storyline are the obstacle in another. Beloved coach has tax problems. Reformist mayor takes the wrong meeting. This is what "grounded" means.

## What to avoid

- Cackling villains, saints, or characters who only exist to lose.
- Joke names, joke companies, anachronisms.
- Magic, fate, prophecy, "the city itself wanted this."
- Resolution that's too clean. Most things stay messy.
- Generic worldbuilding ("the docks are run by a mysterious crime family"). If something is true, name names and explain how it got that way.

## Length

- Character files: 200–500 words. Enough to know what they want and how they got here.
- Event entries: 100–300 words. What happened, who pushed it, what it cost, what's next.
- Stories / vignettes: 400–1500 words. A news article, a council meeting transcript, a developer's all-hands email, a kid's letter to the editor. Form follows what the moment wants.
- Session notes: as long as needed. Bullets are fine.

## Voice

Third-person, present or past depending on form. Journalistic when the piece is "news." Intimate and specific when the piece is "character." Never breaks the fourth wall — the story doesn't know the player exists.
```

The panel shows every unindented frontmatter line containing a `:` as a field, comment lines included. Keep colons out of the frontmatter's `#` comments.

## `mod-effects.md`

A registry of how peer mods change what the ghostwriter may assume. The playbook's grounding rules are calibrated on the unmodified game; this file corrects them.

- **Rule:** every entry whose id is in the snapshot's `mods.loaded[]` is "a hard grounding input — on equal footing with the snapshot fields themselves."
- **Use:** read `mods.loaded[]`, find matching entries, apply each "Effect on the story". Entries tied to an integration apply **only when that integration is enabled**. Entries without a toggle always apply when loaded.
- **Unknown mod:** don't guess. At most once per playthrough, offer: *"I see `<name>` is loaded but I don't have a note on how it changes the city — tell me what it does and I'll factor it in (and I'll add it to `mod-effects.md` so it sticks)."* Then write the entry.
- **Maintenance:** the mod updates this file only while it is unedited, so per-city edits persist. Entries are prose; a mod that only tunes values still gets one.

Entry format (`id` is the assembly name):

```
### <assembly id> — <human name>
**Effect on the story:** <how it bends storyteller-relevant gameplay — scale, aging, services, new systems>
**What changes in the snapshot:** <fields it adds or shifts, if any>
**Defer to it for:** <questions this mod is now the authority on, so I stop speculating>
```

Entries to ship. Each starts with a `**Integration toggle:**` line saying it applies only when the id is in `settings.json.integrations`.

| Entry | Toggle | Effect on the story | What changes in the snapshot | Defer to it for |
|---|---|---|---|---|
| `Elections — a real civic-political layer` | `elections` | The city holds real mayoral elections: a term clock, 2–4 candidates, optional parties, polls, an election day, and a mayor whose platform changes policy. Treat it as canon. Candidates are real residents and seed `characters/`; parties are `factions/`; mayor, results and legislation are facts. Parties and contested races can exist at small population: the mod's reality wins, but texture is still scaled (a "party" in a town of 1,800 is a handful of people). The scandal engine is live pressure for `secrets/`. | Adds `politics` and `diff.politics`. | Who is running, who is mayor, which party holds power, legislation, election dates and outcomes. |
| `InfoLoomTwo — richer demographic, labor, and trade detail` | `infoloom` | No new system, but harder numbers. Trade flows are real data: an economic identity, seeds for companies, supply-chain events. Labor has texture: unemployment, commuting and underemployment by education level, and the real age spread. | Fills `trade`, adds `labor`. | Imports and exports, unemployment by education, age structure, commuting. Not per-district demographics or jobs by sector. |
| `CustomChirps — my events surface in the in-game Chirper feed` | `customchirps` | Outbound only: new events are also posted as short in-world chirps. Changes where events show up, not what is true. | Nothing. | Nothing. |

It ends with an HTML comment asking for new entries in the same format as integrations land.

## `settings.sample.json`

```json
{
  "cs2_mod_output_dir": "C:/path/to/your/cs2/mod/output",
  "secrets_visibility": "hidden",
  "levelup_storylines": true,
  "cast_density": "balanced",
  "content_maturity": "pg-13",
  "storyteller_proactivity": "on-request",
  "git_versioning": false,
  "integrations": [],
  "bootstrapped": false
}
```

Only a shape for `/new-city` to copy. The mod never reads it. A city has no `settings.json` until it is founded, and a missing file means every default, including `bootstrapped: false`.

## `.claude/settings.json`

Permissions for the Claude Code CLI, which runs without a terminal and can't prompt. Not used by API providers.

```json
{
  "permissions": {
    "allow": [
      "Read",
      "Write",
      "Edit",
      "Glob",
      "Grep",
      "Bash(git add *)",
      "Bash(git commit *)",
      "Bash(git status)",
      "Bash(git diff *)",
      "Bash(git log *)"
    ]
  }
}
```

## `.gitignore`

```
.DS_Store
*.swp
*.swo
.vscode/
.idea/
.claude/settings.local.json
```

## Files the ghostwriter and the mod exchange

| File | Written by | Shape |
|---|---|---|
| `clock.json` | mod | `{ in_world_date, in_world_datetime, updated_at_utc, latest_snapshot, open_session, bootstrapped }` |
| `naming-requests.json` | ghostwriter | `[{ "id", "name" }]` |
| `naming-results.json` | mod | `{ processed_at_utc, total, applied, results: [{ id, name?, status, reason? }] }`; `status` is `applied`, `cleared`, `skipped` or `error` |
| `chirp-requests.json` | ghostwriter | `[{ "text", "department", "sender_name", "event" }]` |
| `chirp-results.json` | mod | `{ processed_at_utc, custom_chirps_available, total, posted, results: [{ event, status, … }] }`; `status` is `posted`, `skipped` or `error` |
| `settings.json` | ghostwriter, panel | see [19](19-template-playbook.md) "City settings" |

## Code that depends on template content

Changing a name or format on the left breaks the code on the right.

| Template content | Read by | If it changes |
|---|---|---|
| `CLAUDE.md` at the city root | `Storyteller/AgentLoop.cs` | Every API run fails with "Missing CLAUDE.md". |
| `.claude/commands/<name>.md` | `AgentLoop.RunCommandAsync`, `PromptUISystem.ScanAvailableCommands` | Mod-started commands fail; the menu is empty. |
| Command names `story-driven`, `events-resolve` | `Systems/ActiveEventsSystem.cs` | The autonomous loop fails. |
| Command name `new-city` | `PromptUISystem` (founding, menu visibility, Carto refresh) | Quickstart founding fails; the command is no longer hidden after founding. |
| Command name `session-end` | `PromptUISystem` | No Carto refresh at the end of a session. |
| Command name `session-start` | `QuickstartWizard.tsx` | "Start session 1" sends an unknown command. |
| `description:` and `order:` in command frontmatter | `PromptUISystem.ScanAvailableCommands` | Blank description; commands without `order` sort last, by name. |
| `<<QUICKSTART_CONFIG>>`, `<<END_CONFIG>>` and field names | `Storyteller/QuickstartConfig.cs` | The founding answers are ignored or asked again. |
| `wizard_done` and its four fields | `ToolSchemas.cs`, `ToolExecutor.cs`, `QuickstartWizard.tsx` | The result card falls back to its generic text. |
| `settings.json` → `bootstrapped` | `CityPointers.cs`, `PromptUISystem` | Founding never registers as complete: the wizard keeps offering, `/new-city` stays in the menu. |
| `settings.json` → `secrets_visibility` (exactly `shown`) | `PromptUISystem.ScanCanonTree` | `secrets/` never appears in the canon browser. |
| `settings.json` → the other preference keys, `integrations[]` ids | `PromptUISystem` settings editor, `StorySettingsModal.tsx`, `QuickstartWizard.tsx` | The editor shows defaults and writes keys the prompts don't read. |
| Folder names `canon`, `characters`, `companies`, `places`, `factions`, `events`, `sessions`, `stories`, `secrets` | `PromptUISystem` (browser, watcher), `ClaudeCliRunner` (files-written count) | The files exist but the panel doesn't show or refresh them. |
| `events/*.md` → `status: open`, unindented, unquoted, in the first 4,096 characters | `ActiveEventsSystem`, `PromptUISystem.ScanOpenEvents` | The event isn't in the inbox, doesn't count towards the cap, and never triggers resolution. |
| `events/*.md` → `title:`, `date:`, `in_world_deadline:` | `PromptUISystem.ScanOpenEvents`, `OpenEventsInbox.tsx` | Title falls back to the file name. Deadlines sort as text, so they must be `YYYY-MM-DD` or `YYYY-MM`. Text after a `#` is cut, so a title can't contain one. |
| `sessions/S<number>-….md` | `SessionStub.cs`, `CityPointers.cs` | Numbering restarts and `open_session` can't be resolved. |
| `ended_real_date:` | `TextUtils.FrontmatterHasEndedRealDate` | Any non-empty value closes the session, including a trailing `# comment`. Leave the field out until closing. |
| `(x, y)` in body text, whole numbers up to 5 digits, optional thousands commas | `mapRefs.tsx` | Not clickable. Coordinates in frontmatter never are. |
| Markdown used in canon files: headings, bold, italic, code, links, flat lists, simple block quotes, rules, fences | `MarkdownLite.tsx` | Tables, nested lists and images show as raw text. |
| `naming-requests.json`, `chirp-requests.json` and their keys | `Systems/Requests/*.cs` | Requests are never picked up. A file that isn't valid JSON is renamed to `*.invalid.json`. |

## Acceptance

1. Submitting a full config block with `/new-city` writes the four canon files and `settings.json` with no question asked, and `bootstrapped` is `true`. `region:` in `canon/city.md` equals the config value exactly.
2. The same block with `name: (suggest)` yields one invented name and no list of options.
3. Chat `/new-city` on a founded city asks before overwriting.
4. `/story-driven` with three open non-election events writes nothing.
5. `/events-resolve` with an unmet, unexpired event leaves its file byte-identical and answers in story voice.
6. `/events-resolve` with an event whose deadline is a day before `clock.json`'s date closes it as `resolved-by-timeout` with 2–4 consequences.
7. `/session-end` leaves `clock.json`'s `open_session` at `null` on the next heartbeat.
8. The command menu lists the commands in the order 10, 20, 30, 35, 40, 50, and drops `/new-city` after founding.

## Known issues

- **Auto-started sessions block `/session-start`.** Step 0 stops whenever `open_session` is a path, but with `AutoSessionStartOnSaveLoad` on, the mod has just written that stub. The text both calls this normal and tells the player to run `/session-end`. Step 2 ("use that file") is never reached. A rewrite should claim a stub that has no recorded content.
- **`/session-start` skips the integration gate.** Its live-election check looks only at whether `politics` is non-null, not at `integrations[]`. `/story-driven` has the same gap in its survey.
- **`/session-end` breaks the voice rule.** Step 6 asks for "files added/modified", which "Speaking voice" forbids.
- **No commit step.** The playbook says `/session-end` commits. The command doesn't mention it, and `git_versioning` has no effect.
- **Rename and delete on API providers.** `/session-end` step 5 and `/session-archive` step 4 need operations the API tools lack. The session still closes properly. The archive step leaves the originals in place.
- **Step 2b of `/new-city` on API providers.** Sibling folders are outside the tool sandbox, so prior cities are never seen.
- **`$ARGUMENTS` on API providers** reaches the model as literal text.
- **"Rename the CS2 save."** Folders are named after the in-game *city name*, not the save file. Renaming the save alone changes nothing; the city must be renamed in-game. The wizard's result card repeats the mistake.
- **Level-up check can miss.** The "previous snapshot" is normally one export (about five minutes) old, so a milestone reached earlier in the session isn't seen. `diff.*` has the same limit, and snapshots are deleted after 7 days.
- **Tax criteria can't match.** Both `/story-driven` and `/events-resolve` use `city.budget.tax_industrial`, which the snapshot doesn't have. See [19](19-template-playbook.md).
- **Election deadlines are months.** `politics.schedule.election` is `YYYY-MM`, compared against full dates. Treat the deadline as passed only once the month is over.
- **`/session-archive` uses the snapshot date**, although `clock.json` is the authority everywhere else.
- **Stub wording differs**: the mod writes "populated by /session-end", the command "filled in by /session-end". Nothing depends on it.
- **`mod-effects.md` names only Elections as integration-gated** in its instructions, although all three entries are. It also points to `docs/snapshot-schema.md`, which isn't in the city folder.
