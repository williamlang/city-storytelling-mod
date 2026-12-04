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
    // The headline numbers on the City singleton. Null means the component or
    // field wasn't there to read, which serializes as a null snapshot key.
    struct CityStats
    {
        public long? Money;
        public int? PopTotal;
        public int? PopWithMoveIn;
        public int? Happiness;
        public int? Health;
        public int? TouristsCurrent;
        public int? TouristsAverage;
        public int? Attractiveness;
        public float? DangerLevel;
        public int? MilestoneLevel;
        public int? Xp;
    }

    // Reads snapshot.city's scalar stats off the City singleton entity.
    sealed class CityStatsReader
    {
        static readonly ILog _log = Mod.Log;

        readonly CityContext _city;
        EntityManager EntityManager => _city.EntityManager;

        FieldInfo _playerMoneyField;

        // City singleton fields, identified by name (see [diag] log dumps in the OnCreate path
        // for the source of truth). Reflection by name is brittle to CS2 updates but explicit;
        // if a future patch renames a field, the diag log will surface the new name.
        FieldInfo _f_pop_total;       // Population.m_Population
        FieldInfo _f_pop_withMoveIn;  // Population.m_PopulationWithMoveIn
        FieldInfo _f_pop_happiness;   // Population.m_AverageHappiness
        FieldInfo _f_pop_health;      // Population.m_AverageHealth
        FieldInfo _f_tour_current;    // Tourism.m_CurrentTourists
        FieldInfo _f_tour_average;    // Tourism.m_AverageTourists
        FieldInfo _f_tour_attract;    // Tourism.m_Attractiveness
        FieldInfo _f_danger_level;    // DangerLevel.m_DangerLevel (float)
        FieldInfo _f_milestone;       // MilestoneLevel.m_AchievedMilestone
        FieldInfo _f_xp;              // XP.m_XP

        public CityStatsReader(CityContext city)
        {
            _city = city;

            _playerMoneyField = typeof(PlayerMoney)
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(f => f.FieldType == typeof(long) || f.FieldType == typeof(int));
            if (_playerMoneyField == null)
            {
                _log.Warn("PlayerMoney has no long/int field; city.money will stay null. Field names: "
                    + string.Join(",", typeof(PlayerMoney).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Select(f => $"{f.Name}:{f.FieldType.Name}")));
            }

            const BindingFlags fieldFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _f_pop_total      = typeof(Population).GetField("m_Population", fieldFlags);
            _f_pop_withMoveIn = typeof(Population).GetField("m_PopulationWithMoveIn", fieldFlags);
            _f_pop_happiness  = typeof(Population).GetField("m_AverageHappiness", fieldFlags);
            _f_pop_health     = typeof(Population).GetField("m_AverageHealth", fieldFlags);
            _f_tour_current   = typeof(Tourism).GetField("m_CurrentTourists", fieldFlags);
            _f_tour_average   = typeof(Tourism).GetField("m_AverageTourists", fieldFlags);
            _f_tour_attract   = typeof(Tourism).GetField("m_Attractiveness", fieldFlags);
            _f_danger_level   = typeof(DangerLevel).GetField("m_DangerLevel", fieldFlags);
            _f_milestone      = typeof(MilestoneLevel).GetField("m_AchievedMilestone", fieldFlags);
            _f_xp             = typeof(XP).GetField("m_XP", fieldFlags);
        }

        public CityStats Read()
        {
            Entity city = _city.CitySingleton;
            var stats = new CityStats();

            if (_playerMoneyField != null)
                stats.Money = Convert.ToInt64(_playerMoneyField.GetValue(EntityManager.GetComponentData<PlayerMoney>(city)));

            // Read the four Population fields in a single boxed access.
            if (EntityManager.HasComponent<Population>(city))
            {
                object pop = EntityManager.GetComponentData<Population>(city);
                if (_f_pop_total != null)      stats.PopTotal      = Convert.ToInt32(_f_pop_total.GetValue(pop));
                if (_f_pop_withMoveIn != null) stats.PopWithMoveIn = Convert.ToInt32(_f_pop_withMoveIn.GetValue(pop));
                if (_f_pop_happiness != null)  stats.Happiness     = Convert.ToInt32(_f_pop_happiness.GetValue(pop));
                if (_f_pop_health != null)     stats.Health        = Convert.ToInt32(_f_pop_health.GetValue(pop));
            }

            if (EntityManager.HasComponent<Tourism>(city))
            {
                object t = EntityManager.GetComponentData<Tourism>(city);
                if (_f_tour_current != null)  stats.TouristsCurrent = Convert.ToInt32(_f_tour_current.GetValue(t));
                if (_f_tour_average != null)  stats.TouristsAverage = Convert.ToInt32(_f_tour_average.GetValue(t));
                if (_f_tour_attract != null)  stats.Attractiveness  = Convert.ToInt32(_f_tour_attract.GetValue(t));
            }

            if (_f_danger_level != null && EntityManager.HasComponent<DangerLevel>(city))
                stats.DangerLevel = Convert.ToSingle(_f_danger_level.GetValue(EntityManager.GetComponentData<DangerLevel>(city)));

            if (_f_milestone != null && EntityManager.HasComponent<MilestoneLevel>(city))
                stats.MilestoneLevel = Convert.ToInt32(_f_milestone.GetValue(EntityManager.GetComponentData<MilestoneLevel>(city)));

            if (_f_xp != null && EntityManager.HasComponent<XP>(city))
                stats.Xp = Convert.ToInt32(_f_xp.GetValue(EntityManager.GetComponentData<XP>(city)));

            return stats;
        }
    }
}
