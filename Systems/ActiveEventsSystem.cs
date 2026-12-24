using System;
using System.Collections.Generic;
using System.Reflection;
using CityStoryMod.Storyteller;
using Colossal.Logging;
using Game;
using Game.SceneFlow;
using Game.Simulation;
using Unity.Entities;
using UnityEngine;

namespace CityStoryMod.Systems
{
    // Drives the autonomous storyteller loop (issue #38). Two responsibilities:
    //
    //   1. Cadence-fired /story-driven generation. When Settings.ActiveEvents-
    //      Enabled is on, every Settings.ActiveEventsIntervalMinutes of wall
    //      clock the system queues a /story-driven run — provided the player
    //      isn't idle (sim paused OR no input for IdleThresholdMinutes), the
    //      dispatcher is free, and the open-event queue is below cap.
    //
    //   2. Post-export /events-resolve. ExportSystem flags QueueResolveRun()
    //      at the end of each successful Export(); this system drains the
    //      flag and fires /events-resolve on the next tick the dispatcher is
    //      free. Skipped if there are no open events to scan against.
    //
    // The two runs share the dispatcher (one run at a time, in-process). When
    // both want to fire on the same tick, resolution wins — the queue check
    // for generation might otherwise be stale.
    //
    // Idle detection is composite: sim paused (SimulationSystem.selectedSpeed
    // resolved reflectively, gracefully degrades to "not paused" if the field
    // is renamed) OR no keyboard/mouse activity for IdleThresholdMinutes.
    // Mouse position deltas and Input.anyKey cover both surfaces. Window
    // focus is intentionally not checked — the issue calls out alt-tab-AFK
    // as a case the no-input signal should already cover.
    public partial class ActiveEventsSystem : GameSystemBase
    {
        static readonly ILog _log = Mod.Log;

        // No-input threshold for idle detection. Hardcoded for v1 — the issue
        // calls out 5 min as the default and there's no reason to surface this
        // as a setting yet. Bump to a Setting if it turns out to need tuning.
        const double IdleThresholdMinutes = 5.0;

        // Open-event cap; election events don't count towards it. The agent
        // enforces this on the file side (see
        // template/.claude/commands/story-driven.md step 1), but we also
        // gate at the mod level to avoid a wasted LLM round-trip when the
        // queue is already full. Matches the cap documented in CLAUDE.md
        // "Active events — Open-event cap".
        const int OpenEventCap = 3;

        SimulationSystem _simulationSystem;
        FieldInfo _f_selectedSpeed;       // SimulationSystem.selectedSpeed-like field, resolved reflectively

        // Throttle the sim-paused reflection probe — pause / unpause edges
        // don't need sub-second responsiveness, and the per-frame cost
        // (reflective field read on SimulationSystem) was wasted overhead.
        const double PauseCheckIntervalMs = 250.0;

        readonly ActiveEventsCadence _cadence = new ActiveEventsCadence();
        DateTime _lastInputUtc;
        DateTime _lastPauseCheckUtc;
        Vector3 _lastMousePosition;
        bool _firstTickLogged;

        protected override void OnCreate()
        {
            base.OnCreate();

            _simulationSystem = World.GetExistingSystemManaged<SimulationSystem>();
            if (_simulationSystem == null)
            {
                _log.Warn("ActiveEventsSystem: SimulationSystem not found; sim-paused idle signal will be skipped.");
            }
            else
            {
                // Locate the selected-speed field reflectively. CS2 internals
                // shift between patches; if a future rename breaks the lookup,
                // we degrade to "not paused" rather than crash. Common
                // candidates across CS2 versions: m_SelectedSpeed, selected-
                // Speed; the field can be a float (0..3) or an enum.
                var t = _simulationSystem.GetType();
                _f_selectedSpeed = t.GetField("m_SelectedSpeed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                                ?? t.GetField("selectedSpeed",  BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_f_selectedSpeed == null)
                {
                    _log.Info("ActiveEventsSystem: selectedSpeed field not found on SimulationSystem; sim-paused idle signal will be skipped (no-input signal still active).");
                }
            }

            DateTime now = DateTime.UtcNow;
            _lastInputUtc = now;
            _lastPauseCheckUtc = now;
            _lastMousePosition = Input.mousePosition;

            _log.Info("ActiveEventsSystem created.");
        }

        // Called by ExportSystem at the end of each successful export. Drained
        // on the next tick when the dispatcher is free. Idempotent — multiple
        // calls before drain coalesce into a single resolve run. Does nothing
        // while active events are off.
        public void QueueResolveRun()
        {
            _cadence.QueueResolve();
        }

        // True when the autonomous loop is currently frozen (sim paused or
        // game not in an active session). PromptUISystem polls this and re-
        // emits a ValueBinding so the UI can freeze the countdown display
        // and skip its 1Hz tick — no per-frame UI churn while paused.
        public bool IsActiveEventsPaused => _cadence.IsFrozen;

        // Unix-seconds timestamp of the next eligible /story-driven fire.
        // 0 when the loop is disabled, and for the one tick between the toggle
        // and this system's next update. PromptUISystem polls this each tick
        // and re-emits a ValueBinding when the value crosses an observation
        // threshold, so the UI can render a local countdown without the
        // mod ticking a binding every frame. The actual fire can be later
        // than this timestamp if the player is idle / sim is paused / the
        // open-event cap is hit when the deadline arrives; the UI surfaces
        // that as a "ready" label when remaining time goes negative.
        //
        // Returns int (not long): CS2's ValueWriters layer does not
        // implement a writer for System.Int64, so a ValueBinding<long>
        // throws at construction. Unix-seconds-as-int fits until 2038
        // which is far past this mod's relevant lifetime.
        public int NextFireUtcSec
        {
            get
            {
                Settings settings = Mod.Settings;
                if (settings == null || !settings.ActiveEventsEnabled) return 0;
                DateTime? next = _cadence.NextDueUtc(settings.ActiveEventsIntervalMinutes);
                if (next == null) return 0;
                // The cadence only sees DateTime.UtcNow values so Kind=Utc;
                // the DateTime→DateTimeOffset cast preserves the offset correctly.
                long sec = ((DateTimeOffset)next.Value).ToUnixTimeSeconds();
                return sec > int.MaxValue ? int.MaxValue : (int)sec;
            }
        }

        protected override void OnUpdate()
        {
            if (!_firstTickLogged)
            {
                _firstTickLogged = true;
                _log.Info("ActiveEventsSystem OnUpdate firing.");
            }

            UpdateInputActivity();

            Settings settings = Mod.Settings;
            DateTime now = DateTime.UtcNow;
            if (_cadence.SetEnabled(settings != null && settings.ActiveEventsEnabled, now))
                _log.Info($"ActiveEventsSystem: on; first /story-driven due in {settings.ActiveEventsIntervalMinutes} min.");
            if (!_cadence.Enabled) return;

            // Gate on the same in-game readiness the rest of the mod uses.
            bool inGame = GameManager.instance != null && GameManager.instance.gameMode == GameMode.Game;

            // Pause state (sim paused OR game not in active session). Throttled
            // to 4Hz — pause / unpause doesn't need per-frame responsiveness,
            // and reflecting into SimulationSystem 60x per second was wasted
            // work.
            //
            // Input-idle is intentionally NOT a freeze trigger — if you AFK
            // for an hour, "ready" should be waiting when you come back.
            //
            // IsSimPaused short-circuits behind !inGame, so we don't poke
            // SimulationSystem during menu / save-load transitions.
            if ((now - _lastPauseCheckUtc).TotalMilliseconds >= PauseCheckIntervalMs)
            {
                _lastPauseCheckUtc = now;
                _cadence.SetFrozen(!inGame || IsSimPaused(), now);
            }

            // While frozen: skip the generation cadence entirely. /events-
            // resolve only fires when inGame; we still allow it during a
            // sim-pause (the export that queued it already validated state),
            // but skip it when out of game.
            if (_cadence.IsFrozen)
            {
                if (inGame && _cadence.ResolveQueued)
                {
                    StorytellerDispatcher pausedDispatcher = Mod.Storyteller;
                    string pausedCityDir = Mod.LastExportedCityDir;
                    if (pausedDispatcher != null && !pausedDispatcher.IsRunning && !string.IsNullOrEmpty(pausedCityDir))
                    {
                        TryFireResolve(pausedCityDir, pausedDispatcher);
                    }
                }
                return;
            }

            if (!inGame) return;

            StorytellerDispatcher dispatcher = Mod.Storyteller;
            if (dispatcher == null || dispatcher.IsRunning) return;

            string cityDir = Mod.LastExportedCityDir;
            if (string.IsNullOrEmpty(cityDir)) return;

            // Resolution wins over generation when both are eligible the same
            // tick — a stale queue count would make the cap check wrong.
            if (_cadence.ResolveQueued)
            {
                TryFireResolve(cityDir, dispatcher);
                return;
            }

            // Cadence floor + idle guard for new event generation.
            if (!_cadence.IsDue(settings.ActiveEventsIntervalMinutes, now)) return;

            if (IsIdle())
            {
                // Idle: hold the floor (don't burn the interval while AFK).
                // When activity resumes and the wall-clock has elapsed, the
                // next eligible tick fires.
                return;
            }

            TryFireGeneration(cityDir, dispatcher);
        }

        void UpdateInputActivity()
        {
            Vector3 mouse = Input.mousePosition;
            bool mouseMoved = mouse != _lastMousePosition;
            _lastMousePosition = mouse;

            // Input.anyKey covers held keyboard keys and mouse buttons.
            // Scroll-wheel and pure-mouse-motion are picked up by the
            // position delta above.
            if (Input.anyKey || mouseMoved || Input.mouseScrollDelta.sqrMagnitude > 0f)
            {
                _lastInputUtc = DateTime.UtcNow;
            }
        }

        bool IsIdle()
        {
            // Either signal idles the loop.
            if (IsSimPaused()) return true;
            return (DateTime.UtcNow - _lastInputUtc).TotalMinutes >= IdleThresholdMinutes;
        }

        bool IsSimPaused()
        {
            if (_simulationSystem == null || _f_selectedSpeed == null) return false;
            try
            {
                object val = _f_selectedSpeed.GetValue(_simulationSystem);
                if (val == null) return false;
                // Field can be a float (sim speed 0..3), int, or enum. Treat
                // any zero-equivalent as paused. Convert via IConvertible
                // because direct (int) cast on an enum boxes wrong.
                if (val is IConvertible c)
                {
                    return Math.Abs(c.ToDouble(null)) < 0.0001;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        void TryFireResolve(string cityDir, StorytellerDispatcher dispatcher)
        {
            // Elections count here: /events-resolve is what closes them.
            int openCount = OpenEvents.Scan(cityDir, WarnScan).Count;
            if (openCount == 0)
            {
                // Nothing to resolve. Cheap file scan, no LLM call.
                _cadence.ResolveHandled();
                return;
            }

            _log.Info($"ActiveEventsSystem: queuing /events-resolve ({openCount} open event(s)).");
            StorytellerDispatcher.RunFunc runFunc = StorytellerRun.Build("events-resolve", _log);
            // A refused start keeps the flag, so the next free tick tries again.
            if (dispatcher.Start("active-events-resolve", runFunc)) _cadence.ResolveHandled();
        }

        void TryFireGeneration(string cityDir, StorytellerDispatcher dispatcher)
        {
            List<OpenEvent> open = OpenEvents.Scan(cityDir, WarnScan);
            int elections = open.FindAll(e => e.IsElection).Count;
            int openCount = open.Count - elections;
            if (openCount >= OpenEventCap)
            {
                // Hold the cadence floor at "now" so we don't immediately
                // retry every tick once the cap is hit. The next attempt
                // waits a full interval, by which time /events-resolve may
                // have drained the queue.
                _cadence.RestartInterval(DateTime.UtcNow);
                _log.Info($"ActiveEventsSystem: open-event cap reached ({openCount}/{OpenEventCap}, plus {elections} election(s)); skipping /story-driven this interval.");
                return;
            }

            _log.Info($"ActiveEventsSystem: firing autonomous /story-driven (open={openCount}/{OpenEventCap}, plus {elections} election(s)).");
            StorytellerDispatcher.RunFunc runFunc = StorytellerRun.Build("story-driven", _log);
            // A refused start leaves the interval elapsed, so the next free tick
            // tries again.
            if (dispatcher.Start("active-events-generate", runFunc)) _cadence.RestartInterval(DateTime.UtcNow);
        }

        static void WarnScan(string message) => _log.Warn($"ActiveEventsSystem: {message}");
    }
}
