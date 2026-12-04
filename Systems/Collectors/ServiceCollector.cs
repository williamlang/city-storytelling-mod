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
    // snapshot.services — school capacity/enrollment and the roster of civic
    // buildings the storyteller can name.
    sealed class ServiceCollector
    {
        readonly CityContext _city;
        EntityManager EntityManager => _city.EntityManager;

        public ServiceCollector(CityContext city)
        {
            _city = city;
        }

        // Per-school enrollment vs. capacity, plus a city-wide rollup by tier.
        // The "build/expand a school" signal: a school at or over capacity, or a
        // tier with no seats at all, is a legible event the storyteller can act
        // on. Returns null when the city has no schools yet.
        //
        // Sources (verified against Game.dll):
        //   - Game.Buildings.School   — marks a school *building instance* (the query).
        //   - PrefabRef → Game.Prefabs.SchoolData — m_StudentCapacity (max) and
        //                               m_EducationLevel (tier the school grants).
        //   - Game.Buildings.Student  — per-building DynamicBuffer of enrolled
        //                               citizens; its Length is current enrollment.
        //                               (No citizen scan needed.)
        public object CollectEducation(DistrictIndex districts)
        {
            using var entities = _city.Schools.ToEntityArray(Allocator.Temp);
            if (entities.Length == 0) return null;

            var schools = new List<object>();
            // tier label → running (schools, enrolled, capacity)
            var byTier = new Dictionary<string, (int schools, long enrolled, long capacity)>();
            int totalSchools = 0;
            long totalEnrolled = 0, totalCapacity = 0;

            for (int i = 0; i < entities.Length; i++)
            {
                var b = entities[i];

                int capacity = 0, level = 0;
                if (EntityManager.HasComponent<PrefabRef>(b))
                {
                    var prefab = EntityManager.GetComponentData<PrefabRef>(b).m_Prefab;
                    if (prefab != Entity.Null && EntityManager.HasComponent<SchoolData>(prefab))
                    {
                        var sd = EntityManager.GetComponentData<SchoolData>(prefab);
                        capacity = sd.m_StudentCapacity;
                        level = sd.m_EducationLevel;
                    }
                }

                int enrolled = 0;
                if (EntityManager.HasBuffer<Game.Buildings.Student>(b))
                    enrolled = EntityManager.GetBuffer<Game.Buildings.Student>(b, isReadOnly: true).Length;

                string districtName = districts.NameOf(b);

                string tier = SnapshotLabels.SchoolTier(level);
                double? util = capacity > 0 ? Math.Round((double)enrolled / capacity, 2) : (double?)null;

                schools.Add(new
                {
                    name = _city.Names.GetRenderedLabelName(b),
                    district = districtName,
                    tier = tier,
                    education_level = level,
                    enrolled = enrolled,
                    capacity = capacity,
                    utilization = util,
                });

                byTier.TryGetValue(tier, out var t);
                t.schools++; t.enrolled += enrolled; t.capacity += capacity;
                byTier[tier] = t;

                totalSchools++;
                totalEnrolled += enrolled;
                totalCapacity += capacity;
            }

            var byTierOut = new Dictionary<string, object>();
            foreach (var kv in byTier)
            {
                var t = kv.Value;
                byTierOut[kv.Key] = new
                {
                    schools = t.schools,
                    enrolled = t.enrolled,
                    capacity = t.capacity,
                    utilization = t.capacity > 0 ? Math.Round((double)t.enrolled / t.capacity, 2) : (double?)null,
                };
            }

            return new
            {
                city = new
                {
                    schools = totalSchools,
                    enrolled = totalEnrolled,
                    capacity = totalCapacity,
                    utilization = totalCapacity > 0 ? Math.Round((double)totalEnrolled / totalCapacity, 2) : (double?)null,
                    by_tier = byTierOut,
                },
                schools = schools,
            };
        }

        // Roster of civic (city-service) buildings — the set the storyteller can
        // give narrative names to (#40). Each entry carries a stable id, the
        // current rendered label, a classified category, the raw prefab name, the
        // district, and whether it already has a custom name (player- or
        // storyteller-given). Owned sub-buildings/extensions are skipped so each
        // namable building appears once. The naming write-back
        // (NameSystem.SetCustomName) consumes the ids emitted here. Returns null
        // when the city has no service buildings yet.
        public object CollectCivicBuildings(DistrictIndex districts)
        {
            using var entities = _city.ServiceBuildings.ToEntityArray(Allocator.Temp);
            if (entities.Length == 0) return null;

            var list = new List<object>();
            for (int i = 0; i < entities.Length; i++)
            {
                var b = entities[i];
                // Owned sub-buildings/extensions name through their parent — skip
                // them here so the roster lists each top-level building once.
                if (EntityManager.HasComponent<Owner>(b)) continue;

                string prefabName = null;
                if (EntityManager.HasComponent<PrefabRef>(b))
                {
                    var prefab = EntityManager.GetComponentData<PrefabRef>(b).m_Prefab;
                    if (prefab != Entity.Null) prefabName = _city.Prefabs.GetPrefabName(prefab);
                }

                string district = districts.NameOf(b);

                list.Add(new
                {
                    id = CityContext.EntityId(b),
                    name = _city.Names.GetRenderedLabelName(b),
                    category = CivicCategory(b, prefabName),
                    prefab_name = prefabName,
                    district = district,
                    has_custom_name = _city.Names.TryGetCustomName(b, out _),
                });
            }

            return list.Count > 0 ? list : null;
        }

        // Classify a civic building into a coarse category. Component checks are
        // authoritative for the common services; the rest fall back to prefab-name
        // substrings (SnapshotLabels). The raw prefab_name is also emitted, so an
        // "other" here is still identifiable by the agent.
        string CivicCategory(Entity b, string prefabName)
        {
            if (EntityManager.HasComponent<Game.Buildings.School>(b)) return "education";
            if (EntityManager.HasComponent<Game.Buildings.Hospital>(b)) return "health";
            if (EntityManager.HasComponent<Game.Buildings.FireStation>(b)) return "fire";
            if (EntityManager.HasComponent<Game.Buildings.PoliceStation>(b)) return "police";
            if (EntityManager.HasComponent<Game.Buildings.GarbageFacility>(b)) return "garbage";
            if (EntityManager.HasComponent<Game.Buildings.Park>(b)) return "park";

            return SnapshotLabels.CivicCategoryFromPrefabName(prefabName);
        }
    }
}
