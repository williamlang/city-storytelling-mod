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
using CityStoryMod.Systems.Collectors;

namespace CityStoryMod.Systems.Requests
{
    sealed class NamingRequests
    {
        static readonly ILog _log = Mod.Log;

        readonly CityContext _city;

        public NamingRequests(CityContext city)
        {
            _city = city;
        }

        // #40 naming return channel. The storyteller writes naming-requests.json
        // (a JSON array of { id, name }) into the city dir; the mod applies each
        // via NameSystem.SetCustomName, writes naming-results.json, and consumes
        // the request file. Polled on the clock heartbeat cadence.
        const string NamingRequestsFile = "naming-requests.json";
        const string NamingResultsFile = "naming-results.json";

        // Wire shape of one naming-requests.json entry. Public fields so
        // Newtonsoft binds them; extra keys (category/district the storyteller
        // may include for readability) are ignored.
        class NamingRequest
        {
            public string id;    // "<index>-<version>", matching civic_buildings[].id
            public string name;  // desired custom name; blank/whitespace clears it
        }

        // #40 write path: apply storyteller-chosen names. Reads
        // naming-requests.json (a JSON array of { id, name }) from the city dir,
        // resolves each id against the LIVE civic-building set (so a stale id from
        // a prior session simply won't match — entity index+version isn't stable
        // across save/load), applies the name via the game's own
        // NameSystem.SetCustomName (same call the player's rename box uses — adds
        // the serializable CustomName component, so it persists), writes
        // naming-results.json, and consumes the request file so it isn't
        // reapplied. Matching against the live set also guarantees we only ever
        // rename real civic buildings, never arbitrary entities.
        public void Process()
        {
            string cityDir = Mod.LastExportedCityDir;
            if (string.IsNullOrEmpty(cityDir)) return;
            string reqPath = Path.Combine(cityDir, NamingRequestsFile);
            if (!File.Exists(reqPath)) return;

            List<NamingRequest> requests;
            try
            {
                requests = JsonConvert.DeserializeObject<List<NamingRequest>>(File.ReadAllText(reqPath));
            }
            catch (Exception ex)
            {
                // Don't reparse a broken file every heartbeat — set it aside.
                _log.Warn($"Naming: malformed {NamingRequestsFile} ({ex.Message}); setting aside.");
                RequestFiles.TrySetAside(reqPath, cityDir, "naming-requests.invalid.json");
                return;
            }

            if (requests == null || requests.Count == 0)
            {
                RequestFiles.TryDeleteFile(reqPath);
                return;
            }

            // Live id → entity map for the current civic buildings. EntityId is
            // index-version, the same string civic_buildings[].id carries, so a
            // request written from a recent snapshot resolves; a stale one doesn't.
            var byId = new Dictionary<string, Entity>();
            using (var ents = _city.ServiceBuildings.ToEntityArray(Allocator.Temp))
                for (int i = 0; i < ents.Length; i++) byId[CityContext.EntityId(ents[i])] = ents[i];

            var results = new List<object>();
            int applied = 0;
            foreach (var r in requests)
            {
                if (r == null || string.IsNullOrEmpty(r.id))
                {
                    results.Add(new { id = r?.id, status = "skipped", reason = "missing id" });
                    continue;
                }
                if (!byId.TryGetValue(r.id, out Entity e))
                {
                    results.Add(new { id = r.id, status = "skipped", reason = "no live civic building with this id (stale or wrong id)" });
                    continue;
                }
                try
                {
                    // Blank name clears the custom name (SetCustomName handles that).
                    string name = string.IsNullOrWhiteSpace(r.name) ? null : r.name.Trim();
                    _city.Names.SetCustomName(e, name);
                    applied++;
                    results.Add(new { id = r.id, name = name, status = name == null ? "cleared" : "applied" });
                }
                catch (Exception ex)
                {
                    results.Add(new { id = r.id, status = "error", reason = ex.Message });
                }
            }

            try
            {
                File.WriteAllText(
                    Path.Combine(cityDir, NamingResultsFile),
                    JsonConvert.SerializeObject(new
                    {
                        processed_at_utc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                        total = requests.Count,
                        applied = applied,
                        results = results,
                    }, Formatting.Indented));
            }
            catch (Exception ex)
            {
                _log.Warn($"Naming: could not write {NamingResultsFile}: {ex.Message}");
            }

            RequestFiles.TryDeleteFile(reqPath);
            _log.Info($"Naming: applied {applied}/{requests.Count} request(s) from {NamingRequestsFile}.");
        }
    }
}
