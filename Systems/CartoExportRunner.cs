using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CityStoryMod.Snapshot;
using CityStoryMod.Storyteller;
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
    // Runs the Carto spatial export and the CartoProcessor pass that turns its
    // raw output into the markdown chunks the storyteller reads.
    //
    // Carto exports are NOT on the snapshot cadence — the pipeline is
    // synchronous, main-thread-only (ECS), and grows linearly with city size.
    // They run when requested: by the Refresh map button, by the first export
    // of a new city, or by the opt-in map auto-refresh interval.
    sealed class CartoExportRunner
    {
        static readonly ILog _log = Mod.Log;

        readonly PromptUISystem _promptUI;

        // One-tick deferral for Carto's export call. Set at the end of a snapshot
        // export; consumed at the start of the next OnUpdate. The deferral lets
        // PromptUISystem flush the cartoExporting=true binding to Coherent UI on
        // frame N so the indicator paints before the synchronous Carto pipeline
        // blocks the main thread on frame N+1. Carto's ECS queries (EntityQuery,
        // EntityManager) are main-thread-only, so true async isn't possible.
        string _pendingCartoDir;

        // Built on first use, once CartoBridge has resolved Carto.
        CartoExportGuard _guard;
        // The player is told once per CS2 launch why automatic exports are
        // paused; later skips (e.g. each map auto-refresh interval) only log.
        bool _guardAlertShown;

        public CartoExportRunner(PromptUISystem promptUI)
        {
            _promptUI = promptUI;
        }

        // Queues an export for the next tick. Flips the cartoExporting binding
        // now so Coherent UI paints the indicator on this frame; the
        // synchronous pipeline then runs from DrainPending on the next
        // OnUpdate. Refused when Carto isn't installed or no city dir is known
        // yet, and ignored when an export is already queued.
        //
        // The panel hears back through CartoExportFinished: once for every
        // queued export, and right away when a request the player made is
        // refused. An ignored one says nothing, since the export already
        // queued will report. Neither does a skipped automatic request.
        //
        // `automatic` is true for every export the player didn't explicitly
        // ask for (new city, map auto-refresh, slash-command refreshes). Those
        // are skipped while CartoExportGuard considers this Carto build a
        // crash risk; the Refresh map button passes false and always runs.
        public void Request(bool automatic)
        {
            if (!CartoBridge.IsAvailable)
            {
                _log.Info("RequestCartoExport: Carto unavailable; ignoring.");
                if (!automatic) _promptUI?.CartoExportFinished(false);
                return;
            }
            string cityDir = Mod.LastExportedCityDir;
            if (string.IsNullOrEmpty(cityDir))
            {
                _log.Info("RequestCartoExport: no city dir known yet; ignoring.");
                if (!automatic) _promptUI?.CartoExportFinished(false);
                return;
            }
            if (_pendingCartoDir != null)
            {
                _log.Info("RequestCartoExport: export already pending; ignoring (deferred slot full).");
                return;
            }
            // Last, because it can alert the player that an export was held
            // back: only true when there was one to run.
            if (automatic && !AutomaticExportAllowed()) return;
            _pendingCartoDir = Path.Combine(cityDir, "carto");
            _promptUI?.SetCartoExporting(true);
            _log.Info($"RequestCartoExport: queued; will run on next tick → {_pendingCartoDir}");
        }

        // Drops the export queued by Request, if any. Call when the city it was
        // queued for is no longer the one in the game.
        public void CancelPending()
        {
            if (_pendingCartoDir == null) return;

            _log.Info($"Carto export cancelled: its city was unloaded before it ran → {_pendingCartoDir}");
            _pendingCartoDir = null;
            _promptUI?.CartoExportFinished(false);
        }

        // Runs the export queued by Request, if any. Call once per tick while
        // the city it was queued for is loaded.
        public void DrainPending()
        {
            if (_pendingCartoDir == null) return;

            string dir = _pendingCartoDir;
            _pendingCartoDir = null;
            bool success = false;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // Bracket the call with the guard's marker. If Carto takes the
                // process down, the marker stays at "started" and the next
                // launch holds back automatic exports instead of crashing again.
                CartoExportGuard guard = Guard();
                guard.MarkStarted();
                var carto = CartoBridge.TryExport(dir, _log);
                guard.MarkReturned();
                sw.Stop();
                if (carto == null)
                {
                    _log.Info("Carto bridge unavailable; skipping spatial export.");
                }
                else if (carto.Success)
                {
                    // Carto's FilesWritten counts NEW files only (it diffs the
                    // output directory before/after). Overwrites of existing
                    // files don't appear in the count, so "0 files" is the
                    // common case once the directory has been populated once.
                    // Report it as "completed" + duration instead — much
                    // less misleading when reviewing logs.
                    int n = carto.FilesWritten.Length;
                    string detail = n > 0 ? $"{n} new file(s)" : "overwrote existing";
                    _log.Info($"Carto export completed in {sw.ElapsedMilliseconds}ms ({detail}) → {dir}.");

                    // Carto wrote raw GeoJSON; now produce the
                    // storyteller-facing markdown chunks the agent
                    // actually reads (carto/processed/index.md +
                    // carto/processed/districts/<slug>.md).
                    var procSw = System.Diagnostics.Stopwatch.StartNew();
                    var procResult = CartoProcessor.Process(dir);
                    procSw.Stop();
                    success = procResult.Success;
                    if (procResult.Success)
                    {
                        _log.Info($"CartoProcessor wrote {procResult.DistrictsWritten} district chunk(s), {procResult.NamedBuildingsAssigned} buildings assigned, in {procSw.ElapsedMilliseconds}ms → {procResult.IndexPath}");
                    }
                    else
                    {
                        _log.Warn($"CartoProcessor failed: {procResult.ErrorMessage}");
                    }
                }
                else
                {
                    // ErrorType (when populated by a recent Carto) gives
                    // structured failure intent — ShareViolation means the
                    // player has a file viewer open; Path means a malformed
                    // output dir; General is anything else. Falls back to
                    // just the message on older Cartos.
                    string typeSuffix = string.IsNullOrEmpty(carto.ErrorType)
                        ? ""
                        : $" [{carto.ErrorType}]";
                    _log.Warn($"Carto export failed{typeSuffix}: {carto.ErrorMessage}");
                }
            }
            finally
            {
                _promptUI?.CartoExportFinished(success);
            }
        }

        CartoExportGuard Guard()
        {
            if (_guard != null) return _guard;

            string stateFile = Path.Combine(EnvPath.kUserDataPath, "ModsData", nameof(CityStoryMod), "carto-guard.json");
            string cartoDll = CartoBridge.AssemblyPath;
            string gameDll = Path.Combine(Application.dataPath, "Managed", "Game.dll");
            DateTime cartoWritten = CartoExportGuard.WriteTimeUtc(cartoDll);
            DateTime gameWritten = CartoExportGuard.WriteTimeUtc(gameDll);
            _log.Info($"Carto guard: Carto {CartoBridge.Version} at {cartoDll ?? "(unknown path)"} written {Describe(cartoWritten)}; Game.dll written {Describe(gameWritten)}.");

            _guard = new CartoExportGuard(stateFile, CartoBridge.Version, cartoWritten, gameWritten);
            return _guard;
        }

        static string Describe(DateTime utc) =>
            utc == default(DateTime) ? "(unknown)" : utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z";

        bool AutomaticExportAllowed()
        {
            CartoGuardVerdict verdict = Guard().CheckAutomatic();
            if (verdict == CartoGuardVerdict.Allow) return true;

            string why = verdict == CartoGuardVerdict.CrashedLastTime
                ? "The last Carto map export never finished — the game most likely crashed during it."
                : "Carto has not been updated since the game's last update, and an out-of-date Carto can crash the game.";
            _log.Warn($"RequestCartoExport: automatic export skipped ({verdict}). {why}");

            if (!_guardAlertShown)
            {
                _guardAlertShown = true;
                _promptUI?.ShowAlert(
                    why + " Automatic map exports are paused until Carto is updated. "
                    + "To try anyway, save your game first, then press Refresh map.");
            }
            return false;
        }
    }
}
