using System;
using System.Collections.Generic;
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

        public CartoExportRunner(PromptUISystem promptUI)
        {
            _promptUI = promptUI;
        }

        // Queues an export for the next tick. Flips the cartoExporting binding
        // now so Coherent UI paints the indicator on this frame; the
        // synchronous pipeline then runs from DrainPending on the next
        // OnUpdate. Ignored when Carto isn't installed, no city dir is known
        // yet, or an export is already queued.
        public void Request()
        {
            if (!CartoBridge.IsAvailable)
            {
                _log.Info("RequestCartoExport: Carto unavailable; ignoring.");
                return;
            }
            string cityDir = Mod.LastExportedCityDir;
            if (string.IsNullOrEmpty(cityDir))
            {
                _log.Info("RequestCartoExport: no city dir known yet; ignoring.");
                return;
            }
            if (_pendingCartoDir != null)
            {
                _log.Info("RequestCartoExport: export already pending; ignoring (deferred slot full).");
                return;
            }
            _pendingCartoDir = Path.Combine(cityDir, "carto");
            _promptUI?.SetCartoExporting(true);
            _log.Info($"RequestCartoExport: queued; will run on next tick → {_pendingCartoDir}");
        }

        // Runs the export queued by Request, if any. Call once per tick.
        public void DrainPending()
        {
            if (_pendingCartoDir == null) return;

            string dir = _pendingCartoDir;
            _pendingCartoDir = null;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var carto = CartoBridge.TryExport(dir, _log);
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
                _promptUI?.SetCartoExporting(false);
            }
        }
    }
}
