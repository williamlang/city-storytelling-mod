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

namespace CityStoryMod.Systems.Collectors
{
    // snapshot.pollution — air/ground/noise sampled at building positions.
    sealed class PollutionCollector
    {
        static readonly ILog _log = Mod.Log;

        readonly CityContext _city;
        EntityManager EntityManager => _city.EntityManager;

        // Pollution systems. Each holds a NativeArray<T> cell-grid map of
        // Int16 pollution values, plus a GetPollution(float3, map) lookup.
        // Resolved in OnCreate so per-building sampling stays cheap. The
        // m_Map field is non-public, so we grab it reflectively each export.
        AirPollutionSystem _airPollutionSystem;
        GroundPollutionSystem _groundPollutionSystem;
        NoisePollutionSystem _noisePollutionSystem;
        FieldInfo _f_airPollutionMap;
        FieldInfo _f_groundPollutionMap;
        FieldInfo _f_noisePollutionMap;

        // Field-resolving m_Map here is cheap and keeps the per-export
        // sampling loop free of reflection cost.
        public PollutionCollector(CityContext city)
        {
            _city = city;
            try
            {
                _airPollutionSystem    = city.World.GetOrCreateSystemManaged<AirPollutionSystem>();
                _groundPollutionSystem = city.World.GetOrCreateSystemManaged<GroundPollutionSystem>();
                _noisePollutionSystem  = city.World.GetOrCreateSystemManaged<NoisePollutionSystem>();
                const BindingFlags pollutionFlags = BindingFlags.NonPublic | BindingFlags.Instance;
                _f_airPollutionMap    = typeof(AirPollutionSystem).GetField("m_Map", pollutionFlags);
                _f_groundPollutionMap = typeof(GroundPollutionSystem).GetField("m_Map", pollutionFlags);
                _f_noisePollutionMap  = typeof(NoisePollutionSystem).GetField("m_Map", pollutionFlags);
                if (_f_airPollutionMap == null || _f_groundPollutionMap == null || _f_noisePollutionMap == null)
                    _log.Warn("Pollution m_Map field not resolved; pollution block will stay null.");
            }
            catch (Exception ex)
            {
                _log.Warn($"Pollution system resolution failed: {ex.Message}; pollution block will stay null.");
            }
        }

        // How many located noise hotspots / sources to emit.
        const int PollutionTopN = 8;

        // Samples pollution at every building position and bins by district,
        // split residential-vs-all, plus located noise hotspots/sources.
        // Returns null if pollution systems weren't resolved or their grids
        // haven't been allocated yet (fresh save before sim has run any
        // pollution updates).
        //
        // Why sample at buildings: pollution lives on an N×N cell grid in CS2's
        // coordinate system. Mapping cells to districts directly would need
        // spatial polygon containment against district shapes — the building-
        // position proxy is much cheaper and aligns sampling weight with where
        // people actually live and work.
        //
        // The residential split matters for noise especially: the grid value AT
        // a building is the ambient noise there, so an industrial district reads
        // huge because the plant is loud *at the plant* — not because anyone
        // hears it at home. `residential` isolates what homes actually
        // experience (the real NIMBY signal); `noise_sources` lists the loudest
        // non-residential buildings with coordinates so the agent can check
        // whether a source is genuinely near the affected homes (`noise_hotspots`)
        // before pinning the blame on it.
        public object Collect(DistrictIndex districts)
        {
            if (_airPollutionSystem == null || _groundPollutionSystem == null || _noisePollutionSystem == null
                || _f_airPollutionMap == null || _f_groundPollutionMap == null || _f_noisePollutionMap == null)
                return null;

            NativeArray<AirPollution>    airMap;
            NativeArray<GroundPollution> groundMap;
            NativeArray<NoisePollution>  noiseMap;
            try
            {
                airMap    = (NativeArray<AirPollution>)_f_airPollutionMap.GetValue(_airPollutionSystem);
                groundMap = (NativeArray<GroundPollution>)_f_groundPollutionMap.GetValue(_groundPollutionSystem);
                noiseMap  = (NativeArray<NoisePollution>)_f_noisePollutionMap.GetValue(_noisePollutionSystem);
            }
            catch (Exception ex)
            {
                _log.Warn($"Pollution map fetch failed: {ex.Message}");
                return null;
            }
            if (!airMap.IsCreated || !groundMap.IsCreated || !noiseMap.IsCreated) return null;
            if (airMap.Length == 0 || groundMap.Length == 0 || noiseMap.Length == 0) return null;

            long cityAirAll = 0, cityGroundAll = 0, cityNoiseAll = 0; int cityAll = 0;
            long cityAirRes = 0, cityGroundRes = 0, cityNoiseRes = 0; int cityRes = 0;
            var distAll = new Dictionary<string, (long air, long ground, long noise, int n)>();
            var distRes = new Dictionary<string, (long air, long ground, long noise, int n)>();
            // Per-building noise records for located hotspots (residential
            // receivers — the homes that actually hear it) and sources (loudest
            // non-residential — the likely producers). Coordinates are converted
            // from game-world to the storyteller's recentered frame (MapCoords
            // inverse: recentered = world * scale) so they drop as clickable pins
            // like the carto chunks, letting the agent verify source↔home
            // proximity instead of blaming a distant loud building.
            var recs = new List<(Entity e, int noise, bool res, int x, int y, string district)>();

            using var entities = _city.Buildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var b = entities[i];
                if (!EntityManager.HasComponent<Game.Objects.Transform>(b)) continue;
                var pos = EntityManager.GetComponentData<Game.Objects.Transform>(b).m_Position;

                int air    = AirPollutionSystem.GetPollution(pos, airMap).m_Pollution;
                int ground = GroundPollutionSystem.GetPollution(pos, groundMap).m_Pollution;
                int noise  = NoisePollutionSystem.GetPollution(pos, noiseMap).m_Pollution;
                bool res   = EntityManager.HasComponent<ResidentialProperty>(b);

                cityAirAll += air; cityGroundAll += ground; cityNoiseAll += noise; cityAll++;
                if (res) { cityAirRes += air; cityGroundRes += ground; cityNoiseRes += noise; cityRes++; }

                string districtName = districts.NameOf(b);

                int rx = (int)Math.Round(pos.x * MapCoords.XScale);
                int ry = (int)Math.Round(pos.z * MapCoords.ZScale);
                recs.Add((b, noise, res, rx, ry, districtName));

                if (districtName == null) continue;
                distAll.TryGetValue(districtName, out var sa);
                sa.air += air; sa.ground += ground; sa.noise += noise; sa.n++;
                distAll[districtName] = sa;
                if (res)
                {
                    distRes.TryGetValue(districtName, out var sr);
                    sr.air += air; sr.ground += ground; sr.noise += noise; sr.n++;
                    distRes[districtName] = sr;
                }
            }

            if (cityAll == 0) return null;

            // Local helper: average a sum-triple over n samples into a JSON block.
            object Avg3(long air, long ground, long noise, int n) => new
            {
                air = Math.Round((double)air / n, 2),
                ground = Math.Round((double)ground / n, 2),
                noise = Math.Round((double)noise / n, 2),
                samples = n,
            };

            var byDistrict = new Dictionary<string, object>();
            foreach (var kv in distAll)
            {
                var a = kv.Value;
                object resBlock = (distRes.TryGetValue(kv.Key, out var r) && r.n > 0)
                    ? Avg3(r.air, r.ground, r.noise, r.n)
                    : null;
                byDistrict[kv.Key] = new
                {
                    air = Math.Round((double)a.air / a.n, 2),
                    ground = Math.Round((double)a.ground / a.n, 2),
                    noise = Math.Round((double)a.noise / a.n, 2),
                    samples = a.n,
                    residential = resBlock,   // what homes here actually experience; null if no residential
                };
            }

            // Located noise hotspots (residential receivers) and sources (loudest
            // non-residential). The agent writes a noise NIMBY story only when a
            // source sits near a hotspot — checkable from these coordinates.
            // Zero noise is left out: a silent building is neither, and would
            // only pad the lists with map scenery.
            var noiseHotspots = recs.Where(r => r.res && r.noise > 0)
                .OrderByDescending(r => r.noise).Take(PollutionTopN)
                .Select(r => new { name = _city.Names.GetRenderedLabelName(r.e), district = r.district, noise = r.noise, x = r.x, y = r.y })
                .ToList();
            var noiseSources = recs.Where(r => !r.res && r.noise > 0)
                .OrderByDescending(r => r.noise).Take(PollutionTopN)
                .Select(r => new { name = _city.Names.GetRenderedLabelName(r.e), type = _city.BuildingTypeFromMarkers(r.e) ?? "other", district = r.district, noise = r.noise, x = r.x, y = r.y })
                .ToList();

            return new
            {
                city = new
                {
                    air = Math.Round((double)cityAirAll / cityAll, 2),
                    ground = Math.Round((double)cityGroundAll / cityAll, 2),
                    noise = Math.Round((double)cityNoiseAll / cityAll, 2),
                    residential = cityRes > 0 ? Avg3(cityAirRes, cityGroundRes, cityNoiseRes, cityRes) : null,
                },
                samples = cityAll,
                by_district = byDistrict,
                noise_hotspots = noiseHotspots,
                noise_sources = noiseSources,
            };
        }
    }
}
