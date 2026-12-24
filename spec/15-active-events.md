# 15 — Active events

The autonomous side of the storyteller. `ActiveEventsSystem` proposes a new story event on a wall-clock cadence and, after each export, asks the agent to close events the player has already acted on.

**Files to create**, namespace `CityStoryMod.Systems`: `Systems/ActiveEventsCadence.cs`, plain C# without game types and unit-tested, and `Systems/ActiveEventsSystem.cs`, `public partial class ActiveEventsSystem : GameSystemBase`. The system is registered with `UpdateBefore<ActiveEventsSystem>(SystemUpdatePhase.UIUpdate)`, after `ExportSystem` and `PromptUISystem` ([03](03-lifecycle-settings-locale.md)), so it also ticks while the game is paused.

**Depends on:** `StorytellerRun.Build` and `StorytellerDispatcher` ([13](13-agent-runtime.md)), `OpenEvents` ([05](05-city-folder.md#openevents)), `Settings` ([03](03-lifecycle-settings-locale.md)), the `/story-driven` and `/events-resolve` command files ([20](20-template-commands-and-files.md)).

## Public API

```csharp
public void QueueResolveRun();          // called by ExportSystem at the end of each successful export
public bool IsActiveEventsPaused { get; } // polled by PromptUISystem
public int NextFireUtcSec { get; }        // polled by PromptUISystem; Unix seconds, 0 when disabled
```

```csharp
public sealed class ActiveEventsCadence
{
    public bool Enabled { get; }  public bool IsFrozen { get; }  public bool ResolveQueued { get; }
    public bool SetEnabled(bool enabled, DateTime nowUtc);   // true when it just came on
    public void SetFrozen(bool frozen, DateTime nowUtc);
    public void QueueResolve();
    public void ResolveHandled();
    public void RestartInterval(DateTime nowUtc);
    public DateTime? NextDueUtc(double intervalMinutes);     // null while off
    public bool IsDue(double intervalMinutes, DateTime nowUtc);
}
```

`NextFireUtcSec` is the interval anchor plus the interval, clamped to `int.MaxValue`. For the one tick between switching the feature on and this system's next update it is still 0, so the panel never shows a countdown from before. It is an `int` because CS2's `ValueBinding` has no writer for `Int64` and throws at construction. The real fire can be later than this; the panel then shows a "ready" label ([17](17-panel-ui.md)).

## Settings and constants

| Name | Value | Notes |
|---|---|---|
| `Settings.ActiveEventsEnabled` | default `false` | Toggled from the panel, hidden in Options. Off by default because continuous model calls cost money |
| `Settings.ActiveEventsIntervalMinutes` | default 10, range 1–60 | Read live, so a change applies at once |
| `IdleThresholdMinutes` | 5.0 | No input for this long counts as idle |
| `OpenEventCap` | 3 | Elections don't count towards it. Matches the cap in the city's `CLAUDE.md`; checked here too, to save a wasted model call |
| `PauseCheckIntervalMs` | 250 | How often the paused state is re-evaluated |

The runs it starts:

| Run | Dispatcher run name | `StorytellerRun.Build` argument |
|---|---|---|
| Generate | `active-events-generate` | `story-driven` |
| Resolve | `active-events-resolve` | `events-resolve` |

No other text is sent. On API providers the command file is inlined with the snapshot hint; on the CLI it is `/story-driven` or `/events-resolve` ([13](13-agent-runtime.md)).

## State

All times are UTC wall clock. On creation, last input and last pause check are set to now, and the mouse position is recorded. The system holds the *last input*; `ActiveEventsCadence` holds the rest:

- **enabled** — the setting as of the last tick, to notice when it is switched on
- **interval anchor** — the moment the interval counts from
- **pause started** — null while running; otherwise when the current freeze began
- **resolve queued** — a flag, so several exports before a drain cause one run. Queuing does nothing while the feature is off

## `OnUpdate`

1. **Track input**, always, even when disabled. Input counts when `Input.anyKey` is true (held keys and mouse buttons), the mouse position changed since the last tick, or `Input.mouseScrollDelta` is non-zero. Window focus isn't checked; the no-input signal covers alt-tabbing away.
2. **Disabled or no settings:** clear *pause started* and *resolve queued* and return. A resolve kept until the feature comes back on would run long after the export that asked for it. **Just switched on:** *interval anchor* = now, so a full interval passes before the first event, and log it.
3. **Update the freeze**, at most every 250 ms. Frozen means not in game (`GameManager.instance?.gameMode != GameMode.Game`) or simulation paused.
   - Entering: *pause started* = now.
   - Leaving: *interval anchor* += now − *pause started*; *pause started* = null. The countdown resumes where it stopped instead of having drained.
4. **While frozen:** if in game, a resolve is queued, the dispatcher exists and is idle, and `Mod.LastExportedCityDir` is set, try to resolve. Then return; nothing is generated. Resolving is allowed under a simulation pause because the export that queued it already read valid state.
5. Return unless in game, the dispatcher exists and is idle, and the city dir is set.
6. **Resolve queued:** try to resolve, return. Resolve goes first because a stale open count would make the cap check wrong.
7. Return unless *interval* minutes have passed since *interval anchor*.
8. **Idle:** return without touching *interval anchor*, so an event is ready as soon as the player is back. Idle is simulation paused, or no input for 5 minutes.
9. Try to generate.

Being idle doesn't freeze the countdown, only a pause does. After an hour away the player should find "ready" waiting.

**Try to resolve:** count open events, elections included, since `/events-resolve` is what closes an election once its result is in. None → clear the flag and return, no model call. Otherwise start the resolve run and clear the flag.

**Try to generate:** count open events without elections. Those are mirrored from the Elections mod on their own schedule, and `/story-driven` leaves them out of its cap too. At 3 or more, set *interval anchor* = now and log; the next attempt is a full interval later, by when a resolve may have closed something. Otherwise start the generate run and set *interval anchor* = now.

If `Start` returns false, neither the flag nor the interval is spent, and the next tick with a free dispatcher tries again.

## Detecting a paused simulation

`SimulationSystem` has no stable public API for this, so read it by reflection: at creation, look on its type for a field `m_SelectedSpeed`, then `selectedSpeed` (instance, public or not). Paused means the value, converted with `IConvertible.ToDouble(null)`, is within 0.0001 of zero; the field may be a float, int or enum. If the system, the field or the read fails, treat the game as **not** paused and carry on; log it once at creation. On the baseline game version the lookup succeeds.

## Counting open events

`OpenEvents.Scan(cityDir, warn)` ([05](05-city-folder.md#openevents)), the same reader as the panel's inbox, and `OpenEvent.IsElection`. A file that can't be read counts as not open: under-counting beats breaking the loop on a malformed file.

## Acceptance

`ActiveEventsCadence`, interval 10, times in minutes:

- Off at 0, on at 60: due at 70, not before; `NextDueUtc` is null while off and 70 afterwards. Staying on doesn't move it. Off at 6 and on at 30: due at 40.
- On at 0, frozen from 4 to 34: due at 40, and not due while frozen. A freeze that was active when the feature went off has no effect after it comes back on.
- A resolve queued while off is ignored; one queued while on is gone after switching off and on.

The system itself has no automated tests; check in-game with the interval set to 1 minute:

- Toggle off: nothing fires, and `NextFireUtcSec` is 0.
- Toggle on after the game has run for longer than the interval: the panel counts down from a full interval, and nothing fires before it ends.
- Simulation running, some input: one `/story-driven` per interval until three events are open, then a log line about the cap once per interval. An open election event doesn't count.
- Pause at 30 s remaining, wait two minutes, unpause: about 30 s still remain.
- No input for over 5 minutes with the interval elapsed: nothing fires until the mouse moves, then it fires at once.
- Export with an open event, or only an open election: `/events-resolve` starts on a following tick, also under pause. With none open: no run.
- A chat run in flight holds both back until it finishes.

## Known issues

- **An election doesn't get its event on its own.** `/events-resolve` is what turns a live race into an open `type: election` event, on every pass, whether or not other events are open. The automatic run is skipped when nothing is open, so on a city without open events the race goes unnoticed until the player runs the command or ends a session.
