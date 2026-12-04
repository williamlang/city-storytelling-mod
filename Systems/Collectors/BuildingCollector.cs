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
    // Building-level facts: city-wide and per-district zone counts for the
    // snapshot, plus the slim per-building fingerprints the diff compares
    // between exports.
    sealed class BuildingCollector
    {
        readonly CityContext _city;
        EntityManager EntityManager => _city.EntityManager;

        public BuildingCollector(CityContext city)
        {
            _city = city;
        }

        // Walks every Building entity (excluding prefabs/deleted/temp) and classifies
        // by the existing instance-marker check. Cheap relative to the 5-min export
        // throttle, even on cities with thousands of buildings.
        public Dictionary<string, int> CollectZoneCounts()
        {
            var counts = new Dictionary<string, int>
            {
                ["residential"] = 0,
                ["commercial"] = 0,
                ["industrial"] = 0,
                ["office"] = 0,
                ["extractor"] = 0,
                ["service"] = 0,
                ["transformer"] = 0,
                ["water_pumping"] = 0,
                ["other"] = 0,
            };
            using var entities = _city.Buildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                string type = _city.BuildingTypeFromMarkers(entities[i]) ?? "other";
                counts.TryGetValue(type, out int prev);
                counts[type] = prev + 1;
            }
            return counts;
        }

        // Returns { districtName → { zoneType → count } } for all districts.
        // Backs the per-district zone delta in the diff so the agent can spot
        // subdivision openings ("Pine Quarter grew by 45 residential lots").
        // Keyed by district name (matching Carto chunks) rather than ECS id so
        // the agent can cross-reference snapshot deltas with carto/processed/
        // chunks without needing to resolve entity-id mappings.
        public Dictionary<string, Dictionary<string, int>> CollectDistrictZones(DistrictIndex districts)
        {
            var result = new Dictionary<string, Dictionary<string, int>>();
            foreach (string name in districts.Names)
                result[name] = new Dictionary<string, int>();
            if (result.Count == 0) return result;

            using var buildings = _city.Buildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                var b = buildings[i];
                string districtName = districts.NameOf(b);
                if (districtName == null) continue;

                string type = _city.BuildingTypeFromMarkers(b) ?? "other";
                var zones = result[districtName];
                zones.TryGetValue(type, out int prev);
                zones[type] = prev + 1;
            }
            return result;
        }

        // Walks CustomName-tagged buildings and produces a slim fingerprint
        // per entity. Catches both player-renamed buildings (intentional canon
        // links) and CS2's auto-named civic/service buildings ("Halverson
        // Crossing Fire & Rescue", "Selkirk Power Transformer"). Backs the
        // named-buildings churn diff — "Inger Brevik Elementary opened" type
        // signals — without re-introducing the full v0.1 buildings[] payload.
        public Dictionary<string, NamedBuilding> CollectNamedBuildings(DistrictIndex districts)
        {
            var result = new Dictionary<string, NamedBuilding>();
            using var entities = _city.NamedBuildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                string id = CityContext.EntityId(e);
                string name = _city.Names.GetRenderedLabelName(e);
                string type = _city.BuildingTypeFromMarkers(e) ?? "other";
                string districtName = districts.NameOf(e);
                result[id] = new NamedBuilding
                {
                    Id = id,
                    Name = name,
                    Type = type,
                    DistrictName = districtName,
                };
            }
            return result;
        }

        // Walks every building and returns a slim fingerprint (zone-type +
        // district) per entity id. Used solely to compute the per-district
        // demolition/construction churn diff — never serialized in full.
        // Lighter than CollectNamedBuildings (no name resolution) so this
        // can cover the whole city without doubling export cost.
        public Dictionary<string, BuildingFingerprint> CollectAllBuildings(DistrictIndex districts)
        {
            var result = new Dictionary<string, BuildingFingerprint>();
            using var entities = _city.Buildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var b = entities[i];
                string districtName = districts.NameOf(b);
                result[CityContext.EntityId(b)] = new BuildingFingerprint
                {
                    Type = _city.BuildingTypeFromMarkers(b) ?? "other",
                    DistrictName = districtName,
                };
            }
            return result;
        }
    }
}
