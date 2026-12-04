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
    // snapshot.land_value — LandValueSystem's cell grid sampled at every
    // building position.
    sealed class LandValueCollector
    {
        static readonly ILog _log = Mod.Log;

        readonly CityContext _city;
        EntityManager EntityManager => _city.EntityManager;

        // LandValueSystem — same CellMapSystem<T> shape as pollution, but the
        // cell type is LandValueCell (a single float m_LandValue). Read via
        // LandValueSystem.GetCellIndex(pos) + the protected m_Map field.
        // Crime is NOT a cell grid: it lives per-building on the
        // Game.Buildings.CrimeProducer component, so it doesn't need a system
        // reference here — the sampler reads it directly on each building.
        LandValueSystem _landValueSystem;
        FieldInfo _f_landValueMap;

        // LandValueSystem — same CellMapSystem<T> shape as pollution; the
        // m_Map field is protected on the base class (CellMapSystem<T>),
        // so binding flags need NonPublic | Instance, and we resolve it
        // against the base type, not the concrete LandValueSystem.
        public LandValueCollector(CityContext city)
        {
            _city = city;
            try
            {
                _landValueSystem = city.World.GetOrCreateSystemManaged<LandValueSystem>();
                const BindingFlags lvFlags = BindingFlags.NonPublic | BindingFlags.Instance;
                _f_landValueMap = typeof(CellMapSystem<LandValueCell>).GetField("m_Map", lvFlags);
                if (_f_landValueMap == null)
                    _log.Warn("LandValue m_Map field not resolved; land_value block will stay null.");
            }
            catch (Exception ex)
            {
                _log.Warn($"LandValueSystem resolution failed: {ex.Message}; land_value block will stay null.");
            }
        }

        // Samples land value at every building position, binning by district.
        // Mirrors PollutionCollector: every building with a Transform contributes
        // one cell sample. Returns null if the cell grid hasn't allocated yet
        // (fresh save) or no buildings landed inside the grid bounds.
        public object Collect(DistrictIndex districts)
        {
            NativeArray<LandValueCell> lvMap = default;
            bool lvOk = false;
            if (_landValueSystem != null && _f_landValueMap != null)
            {
                try
                {
                    lvMap = (NativeArray<LandValueCell>)_f_landValueMap.GetValue(_landValueSystem);
                    lvOk = lvMap.IsCreated && lvMap.Length > 0;
                }
                catch (Exception ex)
                {
                    _log.Warn($"LandValue map fetch failed: {ex.Message}");
                }
            }
            if (!lvOk) return null;

            long citySum = 0;
            int citySamples = 0;
            var districtSums = new Dictionary<string, (double sum, int samples)>();

            using var entities = _city.Buildings.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var b = entities[i];
                if (!EntityManager.HasComponent<Game.Objects.Transform>(b)) continue;
                var pos = EntityManager.GetComponentData<Game.Objects.Transform>(b).m_Position;

                int idx = LandValueSystem.GetCellIndex(pos);
                if (idx < 0 || idx >= lvMap.Length) continue;

                float lv = lvMap[idx].m_LandValue;
                citySum += (long)Math.Round(lv);
                citySamples++;

                string districtName = districts.NameOf(b);
                if (districtName != null)
                {
                    districtSums.TryGetValue(districtName, out var s);
                    s.sum += lv; s.samples++;
                    districtSums[districtName] = s;
                }
            }

            if (citySamples == 0) return null;

            var byDistrict = new Dictionary<string, object>();
            foreach (var kv in districtSums)
            {
                byDistrict[kv.Key] = new
                {
                    average = Math.Round(kv.Value.sum / kv.Value.samples, 2),
                    samples = kv.Value.samples,
                };
            }
            return new
            {
                city = new { average = Math.Round((double)citySum / citySamples, 2) },
                samples = citySamples,
                by_district = byDistrict,
            };
        }
    }
}
