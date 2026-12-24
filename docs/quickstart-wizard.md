# Quickstart Wizard

**Status:** shipped. The founding form, the fresh-city signal and the Story Settings editor are all in the panel.
**Schema impact:** none (canon frontmatter and the per-city `settings.json` only).
**Section numbers** are cited from code comments, so they are not renumbered when a section goes.

The C# side is specified in [`spec/16-panel-bridge.md`](../spec/16-panel-bridge.md), the React side in [`spec/17-panel-ui.md`](../spec/17-panel-ui.md), and the agent side in [`spec/20-template-commands-and-files.md`](../spec/20-template-commands-and-files.md). This file says how the pieces fit and why.

---

## 1. Goal

On a city with no Ghostwriter canon yet, the mod leads the player through founding it instead of relying on them to find `/new-city`, and does it fast:

1. **Signal** a fresh city (toolbar-icon flash and a dismissible banner).
2. **Gate on prerequisites** (provider configured, spatial data exported) before any model call.
3. **Collect founding choices** in one native form, with no model calls.
4. **Generate once**: one `/new-city` run writes the whole founding.
5. **Finish**: `settings.json` gets `bootstrapped: true`, a result card appears, and the player can start session 1.

## 2. Decisions

| Question | Decision |
|---|---|
| UI shape | A native config form, not model-driven stepped cards |
| Model strategy | One-shot generation; every fixed choice is collected natively |
| Trigger | A dismissible banner; nothing runs against the model by itself |
| Region | A native dropdown, pinned as an enum in `canon/city.md` |
| Entry points | One command, `/new-city`, for both the wizard and chat |

## 3. Why one generation call

An agent run is single-shot: it runs its tool loop to completion and ends. A wizard that asked each question through the model would reload the system prompt, snapshot and spatial chunks at every step, mostly for choices that need no model. So the form collects everything, and only the creative work (name if left blank, founding history, premise, canon) goes to the model.

The trade-off: the wizard offers no pick-from-four names or histories. The player types a name or lets the agent choose, gets one founding history, and can ask for a different one in chat. Chat `/new-city` keeps the pick lists.

## 4. The agent side

### 4.1 The config block

**Found my city** sends the form as JSON over the `foundCity` trigger. `QuickstartConfig.BuildConfigBlock` turns it into a block appended to `/new-city`:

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
integrations: elections, infoloom, customchirps
<<END_CONFIG>>
```

The rule in `template/.claude/commands/new-city.md` is field-level: a field the block carries is an answer and is not asked again; a field it omits, or every field when there is no block, is asked in chat. `era` is never a field: the agent derives it from the in-game date and writes `canon/era.md`.

### 4.2 `wizard_done`

API providers expose a `wizard_done` tool (`city_name`, `region`, `founded`, `premise`; `founded` is optional). `ToolExecutor` stashes the payload and `PromptUISystem` publishes it as the `wizardDone` binding, which fills the result card. The Claude Code CLI has no such tool, so the authoritative completion signal is `bootstrapped: true`, which turns `quickstartAvailable` off.

## 5. Region

One of `North America | Europe | Asia | Latin America | Africa | Oceania | Middle East`, written to `canon/city.md` as `region:`. The form defaults to North America. The agent treats the value as a hard constraint: naming, institutions and the setting follow it, and it is not re-derived from latitude.

## 6. The fresh-city signal

`quickstartAvailable` is true when there is a city folder, `settings.json` lacks `bootstrapped: true`, and the player has not dismissed the offer. While true:

- the toolbar icon pulses amber (the unread-reply pulse takes precedence), and
- the panel shows "New city — found its story" with **Start** and **Later**. The provider-setup banner comes first when no model is configured.

**Later** hides both until the next save load. **Start** opens the wizard and, if Carto is installed and has not run for this city, queues a Carto export.

## 7. The form

`UI/src/mods/storyteller/QuickstartWizard.tsx`, a draggable window. Its phases are: provider gate, spatial gate ("Mapping your terrain"), form, generating, then result or error.

### 7.1 Fields

| Field | Options (default first) | Written to |
|---|---|---|
| Region | the seven values | `canon/city.md` |
| City name | text; blank means the agent suggests one | `canon/city.md` |
| Narrative tone | grounded-realist, dramatic, noir, hopeful, satirical | `canon/tone.md` |
| Narrative focus | citizens & families, civic & political; both on, at least one stays on | `canon/tone.md` |
| Player's place (advanced) | unseen chronicler, named character | `canon/tone.md`, plus a `characters/` file |
| Real-world references (advanced) | fictional, real | `canon/tone.md` |
| Cast density (advanced) | balanced, tight, sprawling | `settings.json` |
| Content maturity (advanced) | pg-13, cozy, gritty | `settings.json` |
| Secrets visibility (advanced) | hidden, shown | `settings.json` |
| Level-up storylines (advanced) | on, off | `settings.json` |
| Storyteller proactivity (advanced) | on-request, proactive | `settings.json` |
| Git versioning (advanced) | off, on | `settings.json` |
| Integrations (advanced) | Elections, InfoLoom, Custom Chirps; each shown only when its mod is detected, and on by default | `settings.json` `integrations[]` |

What three of them mean:

- **Content maturity** only controls how explicitly the storyteller narrates to the player. Canon is the same at every setting.
- **Storyteller proactivity** is how forward the agent is in conversation. It starts no timer: events on a schedule are the panel's active-events toggle, a mod-wide setting.
- **Git versioning** makes `/session-end` commit, where the agent has a shell and the city folder is already a git repository.

Narrative focus affects play as well as prose: it biases the objectives proposed and whether new construction is attributed to people or institutions.

## 8. Guards

| Concern | Handling |
|---|---|
| Auto-run | Never. The call fires only on **Found my city**. |
| Reload during generation | The city is still not founded, so the offer returns; running again is safe. |
| Re-founding | The offer is off once `bootstrapped` is true. `/new-city` from chat asks before overwriting. |
| No Carto | The agent founds from the snapshot's `map.*` block alone. |
| Folder naming | The folder follows the in-game city name, so the player renames the city in-game to the founded name. Renaming the save file does nothing. |

## 11. Changing founding choices later

- **`settings.json` fields** are preferences, changeable any time. The **Story Settings editor** (gear button in the panel header) reads them through the `storySettings` binding and writes them through `saveSettings`, with no model call.
- **Story-shaping canon fields** (region, tone, focus, player's place, real-world references, era) are changed by asking in chat. The story adapts forward: no re-founding and no retcon.
- Editing the files by hand always works.

## 12. Testing

`QuickstartConfig` (block builder and `wizard_done` payload) is pure C# and covered by `tests/CityStoryMod.Tests`; the toolbar has vitest coverage in `UI/`. The full flow is verified in the game: fresh save, amber pulse and banner, gates, form, one run, `canon/city.md` with the chosen region, `bootstrapped: true`, result card, and the offer gone.
