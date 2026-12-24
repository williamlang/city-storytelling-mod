# 15 — Active events

The autonomous side of the storyteller. `ActiveEventsSystem` proposes a new story event on a wall-clock cadence and, after each export, asks the agent to close events the player has already acted on.

**File to create:** `Systems/ActiveEventsSystem.cs`, namespace `CityStoryMod.Systems`, `public partial class ActiveEventsSystem : GameSystemBase`. Registered with `UpdateBefore<ActiveEventsSystem>(SystemUpdatePhase.UIUpdate)`, after `ExportSystem` and `PromptUISystem` ([03](03-lifecycle-settings-locale.md)), so it also ticks while the game is paused.

**Depends on:** `StorytellerRun.Build` and `StorytellerDispatcher` ([13](13-agent-runtime.md)), `Settings` ([03](03-lifecycle-settings-locale.md)), the `/story-driven` and `/events-resolve` command files ([20](20-template-commands-and-files.md)).

## Public API

```csharp
public void QueueResolveRun();          // called by ExportSystem at the end of each successful export
public bool IsActiveEventsPaused { get; } // polled by PromptUISystem
public int NextFireUtcSec { get; }        // polled by PromptUISystem; Unix seconds, 0 when disabled
```

`NextFireUtcSec` is the last generation time plus the interval, clamped to `int.MaxValue`. It is an `int` because CS2's `ValueBinding` has no writer for `Int64` and throws at construction. The real fire can be later than this; the panel then shows a "ready" label ([17](17-panel-ui.md)).

## Settings and constants

| Name | Value | Notes |
|---|---|---|
| `Settings.ActiveEventsEnabled` | default `false` | Toggled from the panel, hidden in Options. Off by default because continuous model calls cost money |
| `Settings.ActiveEventsIntervalMinutes` | default 10, range 1–60 | Read live, so a change applies at once |
| `IdleThresholdMinutes` | 5.0 | No input for this long counts as idle |
| `OpenEventCap` | 3 | Matches the cap in the city's `CLAUDE.md`; checked here too, to save a wasted model call |
| `PauseCheckIntervalMs` | 250 | How often the paused state is re-evaluated |

The runs it starts:

| Run | Dispatcher run name | `StorytellerRun.Build` argument |
|---|---|---|
| Generate | `active-events-generate` | `story-driven` |
| Resolve | `active-events-resolve` | `events-resolve` |

No other text is sent. On API providers the command file is inlined with the snapshot hint; on the CLI it is `/story-driven` or `/events-resolve` ([13](13-agent-runtime.md)).

## State

All times are UTC wall clock. On creation, last generation, last input and last pause check are all set to now, and the mouse position is recorded.

- **last generation** — the cadence anchor
- **last input**
- **pause started** — null while running; otherwise when the current freeze began
- **resolve queued** — a flag, so several exports before a drain cause one run

## `OnUpdate`

1. **Track input**, always, even when disabled. Input counts when `Input.anyKey` is true (held keys and mouse buttons), the mouse position changed since the last tick, or `Input.mouseScrollDelta` is non-zero. Window focus isn't checked; the no-input signal covers alt-tabbing away.
2. **Disabled or no settings:** clear *pause started* and return. The queued resolve flag stays set.
3. **Update the freeze**, at most every 250 ms. Frozen means not in game (`GameManager.instance?.gameMode != GameMode.Game`) or simulation paused.
   - Entering: *pause started* = now.
   - Leaving: *last generation* += now − *pause started*; *pause started* = null. The countdown resumes where it stopped instead of having drained.
4. **While frozen:** if in game, a resolve is queued, the dispatcher exists and is idle, and `Mod.LastExportedCityDir` is set, clear the flag and try to resolve. Then return; nothing is generated. Resolving is allowed under a simulation pause because the export that queued it already read valid state.
5. Return unless in game, the dispatcher exists and is idle, and the city dir is set.
6. **Resolve queued:** clear the flag, try to resolve, return. Resolve goes first because a stale open count would make the cap check wrong.
7. Return unless *interval* minutes have passed since *last generation*.
8. **Idle:** return without touching *last generation*, so an event is ready as soon as the player is back. Idle is simulation paused, or no input for 5 minutes.
9. Try to generate.

Being idle doesn't freeze the countdown, only a pause does. After an hour away the player should find "ready" waiting.

**Try to resolve:** count open events. None → return, no model call. Otherwise start the resolve run.

**Try to generate:** count open events. At 3 or more, set *last generation* = now and log; the next attempt is a full interval later, by when a resolve may have closed something. Otherwise set *last generation* = now and start the generate run.

## Detecting a paused simulation

`SimulationSystem` has no stable public API for this, so read it by reflection: at creation, look on its type for a field `m_SelectedSpeed`, then `selectedSpeed` (instance, public or not). Paused means the value, converted with `IConvertible.ToDouble(null)`, is within 0.0001 of zero; the field may be a float, int or enum. If the system, the field or the read fails, treat the game as **not** paused and carry on; log it once at creation. On the baseline game version the lookup succeeds.

## Counting open events

Over `<cityDir>/events/*.md`, not recursive; a missing folder counts 0. For each file read up to the first 4096 characters, sharing with writers, then:

1. Take the text between the first `---` and the next `---`; if there is no second one, everything after the first. No `---` → not open.
2. Scan its lines (trailing `\r` trimmed), skipping empty lines and those starting with a space, tab or `#`, so nested keys don't count.
3. The first line starting with `status:` decides. Take the rest, trimmed, cut at any `#`, trimmed again. Open means exactly `open`.

Any read error counts as not open: under-counting beats breaking the loop on a malformed file. A failure listing the folder is logged and the count so far is used.

## Acceptance

No automated tests; check in-game with the interval set to 1 minute:

- Toggle off: nothing fires, and `NextFireUtcSec` is 0.
- Toggle on, simulation running, some input: one `/story-driven` per interval until three events are open, then a log line about the cap once per interval.
- Pause at 30 s remaining, wait two minutes, unpause: about 30 s still remain.
- No input for over 5 minutes with the interval elapsed: nothing fires until the mouse moves, then it fires at once.
- Export with an open event: `/events-resolve` starts on a following tick, also under pause. With none open: no run.
- A chat run in flight holds both back until it finishes.

## Known issues

- **The cap counts election events.** `/story-driven` tells the agent to exclude `type: election` events from the cap, but this count includes them, so an election plus two story events blocks generation.
- **Switching on usually fires at once.** The anchor keeps ageing while the feature is off, so after a longer stretch the interval has already passed.
- **A stale resolve can run later.** A resolve queued while the feature is off is kept and fires when it is switched on. It does no harm beyond one extra model call.
- **A quoted value isn't recognised.** `status: "open"` counts as not open.
- **The result of `Start` is ignored.** If a run was refused, the interval or the resolve flag is already spent. This needs another run to start between the idle check and the call, which can't normally happen on one thread.
