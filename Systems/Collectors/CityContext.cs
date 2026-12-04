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
    // Everything the snapshot collectors need to read the live city: the ECS
    // world, the game systems that resolve names and prefabs, and the entity
    // queries ExportSystem registered. One instance lives as long as the
    // system does.
    //
    // The queries are created by ExportSystem — GetEntityQuery belongs to the
    // owning system, which also disposes them — and handed over here so a
    // collector never needs a reference back to the system.
    sealed class CityContext
    {
        readonly CitySystem _citySystem;

        public CityContext(World world, CitySystem citySystem, NameSystem names, PrefabSystem prefabs)
        {
            World = world;
            _citySystem = citySystem;
            Names = names;
            Prefabs = prefabs;
        }

        public World World { get; }
        public EntityManager EntityManager => World.EntityManager;
        public NameSystem Names { get; }
        public PrefabSystem Prefabs { get; }

        // The City singleton entity (population, money, milestone, ...).
        public Entity CitySingleton => _citySystem.City;

        public EntityQuery Citizens;
        public EntityQuery Buildings;          // every placed building: zone counts, district zones, pollution, land value
        public EntityQuery CustomNamed;        // backs outside_connections + water_sources
        public EntityQuery Districts;
        public EntityQuery NamedBuildings;     // story-worthy buildings for the named-building churn diff
        public EntityQuery Schools;            // school buildings for education capacity/enrollment
        public EntityQuery ServiceBuildings;   // city-service buildings for the civic-building naming roster (#40)

        // The id every snapshot block uses for an entity. Index+version, so it
        // is only stable within one loaded save.
        public static string EntityId(Entity e) => $"{e.Index}-{e.Version}";

        // EntityManager in this DOTS version doesn't expose TryGetComponent —
        // wrap HasComponent + GetComponentData so the sampler stays readable.
        public bool TryGet<T>(Entity e, out T value) where T : unmanaged, IComponentData
        {
            if (EntityManager.HasComponent<T>(e))
            {
                value = EntityManager.GetComponentData<T>(e);
                return true;
            }
            value = default;
            return false;
        }

        // Instance-marker-based type classification. Adds entries as new markers
        // are discovered via the [diag] Building dumps.
        public string BuildingTypeFromMarkers(Entity b)
        {
            // Specific service markers (more specific than just "service")
            if (EntityManager.HasComponent<Game.Buildings.Transformer>(b)) return "transformer";
            if (EntityManager.HasComponent<Game.Buildings.WaterPumpingStation>(b)) return "water_pumping";
            // Property class markers (extractor is a refinement of industrial; check first)
            if (EntityManager.HasComponent<ExtractorProperty>(b)) return "extractor";
            if (EntityManager.HasComponent<IndustrialProperty>(b)) return "industrial";
            if (EntityManager.HasComponent<CommercialProperty>(b)) return "commercial";
            if (EntityManager.HasComponent<OfficeProperty>(b)) return "office";
            if (EntityManager.HasComponent<ResidentialProperty>(b)) return "residential";
            // Generic service fallback: city pays upkeep and it's not above
            if (EntityManager.HasComponent<Game.City.CityServiceUpkeep>(b)) return "service";
            return null;
        }

        // Resolves every district's name once per export, so collectors that
        // bin by district don't re-resolve names while walking buildings.
        public DistrictIndex BuildDistrictIndex()
        {
            var nameByEntity = new Dictionary<Entity, string>();
            var names = new List<string>();
            using var districts = Districts.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < districts.Length; i++)
            {
                string name = Names.GetRenderedLabelName(districts[i]);
                if (string.IsNullOrWhiteSpace(name)) continue;
                nameByEntity[districts[i]] = name;
                names.Add(name);
            }
            return new DistrictIndex(EntityManager, nameByEntity, names);
        }
    }

    // District names for one export. Districts are keyed by name in the
    // snapshot (matching the Carto chunks) rather than by entity id, so the
    // agent can cross-reference snapshot blocks with carto/processed/ without
    // an id mapping. Unnamed districts are left out.
    sealed class DistrictIndex
    {
        EntityManager _entityManager;
        readonly Dictionary<Entity, string> _nameByEntity;
        readonly List<string> _names;

        public DistrictIndex(EntityManager entityManager, Dictionary<Entity, string> nameByEntity, List<string> names)
        {
            _entityManager = entityManager;
            _nameByEntity = nameByEntity;
            _names = names;
        }

        // Named districts in query order. Two districts can share a name, in
        // which case it appears twice.
        public IReadOnlyList<string> Names => _names;

        // Name of the district a building sits in, or null when it is outside
        // every district (or in an unnamed one).
        public string NameOf(Entity building)
        {
            if (!_entityManager.HasComponent<CurrentDistrict>(building)) return null;
            Entity district = _entityManager.GetComponentData<CurrentDistrict>(building).m_District;
            if (district == Entity.Null) return null;
            return _nameByEntity.TryGetValue(district, out string name) ? name : null;
        }
    }
}
