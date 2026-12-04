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
    // The named, non-building entities Carto doesn't surface: outside
    // connections and water sources. Each comes as the list serialized into
    // the snapshot plus an id → name map the diff uses to detect
    // added/removed/renamed entries.
    sealed class NamedEntities
    {
        public readonly List<object> OutsideConnections = new List<object>();
        public readonly List<object> WaterSources = new List<object>();
        public readonly Dictionary<string, NameRef> OutsideConnectionRefs = new Dictionary<string, NameRef>();
        public readonly Dictionary<string, NameRef> WaterSourceRefs = new Dictionary<string, NameRef>();
    }

    sealed class NamedEntityCollector
    {
        readonly CityContext _city;
        readonly ExportDiagnostics _diagnostics;
        EntityManager EntityManager => _city.EntityManager;

        public NamedEntityCollector(CityContext city, ExportDiagnostics diagnostics)
        {
            _city = city;
            _diagnostics = diagnostics;
        }

        // Sweeps every entity with a CustomName component and bins it by
        // instance markers (more reliable than name parsing). Buildings,
        // districts and named roads are skipped — those live in
        // carto/processed/ and the named-building churn diff. Anything else
        // is unclassified; the first few get a component dump in the log so
        // a new category can be added by marker.
        public NamedEntities Collect()
        {
            var result = new NamedEntities();
            using var entities = _city.CustomNamed.ToEntityArray(Allocator.Temp);
            int otherDiagBudget = 5;
            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                if (EntityManager.HasComponent<Building>(e)) continue;
                if (EntityManager.HasComponent<District>(e)) continue;

                string id = CityContext.EntityId(e);
                string name = _city.Names.GetRenderedLabelName(e);
                var entry = new { id = id, name = name };
                var refp = new NameRef { Id = id, Name = name };

                if (EntityManager.HasComponent<Game.Net.Aggregate>(e))
                {
                    // A named road.
                }
                else if (EntityManager.HasComponent<Game.Objects.OutsideConnection>(e))
                {
                    result.OutsideConnections.Add(entry);
                    result.OutsideConnectionRefs[id] = refp;
                }
                else if (EntityManager.HasComponent<Game.Simulation.WaterSourceData>(e))
                {
                    result.WaterSources.Add(entry);
                    result.WaterSourceRefs[id] = refp;
                }
                else if (otherDiagBudget > 0)
                {
                    otherDiagBudget--;
                    _diagnostics.DumpComponentsOnce($"OtherNamed({name})", e);
                }
            }
            return result;
        }
    }
}
