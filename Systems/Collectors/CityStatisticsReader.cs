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
    // City-wide rates read from the game's own statistics system: population
    // churn, social conditions and budget (snapshot.city.churn / .social /
    // .budget). Every block is null when the statistics system didn't resolve.
    sealed class CityStatisticsReader
    {
        static readonly ILog _log = Mod.Log;

        // Statistics system. Concrete class fails the GetTypes() load
        // (depends on Burst-generated types), so we resolve it reflectively
        // and cast to the loadable interface for population churn reads.
        ICityStatisticsSystem _cityStatistics;

        // CityStatisticsSystem (concrete type isn't loadable here — its
        // Burst-generated dependencies fail GetTypes — but the interface
        // is). Resolve reflectively via NameSystem's assembly, then cast
        // to ICityStatisticsSystem for the readable API. Failure leaves
        // city.churn null and is non-fatal.
        public CityStatisticsReader(World world)
        {
            try
            {
                Type statsType = typeof(NameSystem).Assembly.GetType("Game.Simulation.CityStatisticsSystem");
                if (statsType != null)
                {
                    var getOrCreate = typeof(World).GetMethod("GetOrCreateSystemManaged", Type.EmptyTypes);
                    if (getOrCreate != null)
                    {
                        object sys = getOrCreate.MakeGenericMethod(statsType).Invoke(world, null);
                        _cityStatistics = sys as ICityStatisticsSystem;
                    }
                }
                if (_cityStatistics == null)
                    _log.Warn("CityStatisticsSystem not resolved; city.churn will stay null.");
            }
            catch (Exception ex)
            {
                _log.Warn($"CityStatisticsSystem resolution failed: {ex.Message}; city.churn will stay null.");
            }
        }

        // Mapping from Game.Agents.MoveAwayReason int values to snake_case
        // JSON keys. CS2's enum splits resident reasons (1-4) from tourist
        // reasons (5-7) and a "trip need" failure (8). The agent gets both
        // surfaces and can filter by prefix. None (0) is a sentinel and
        // omitted from output.
        static readonly (int value, string key)[] s_moveAwayReasons = new[]
        {
            (1, "no_suitable_property"),
            (2, "not_happy"),
            (3, "no_adults"),
            (4, "no_money"),
            (5, "tourist_no_target"),
            (6, "tourist_no_hotel"),
            (7, "tourist_no_money"),
            (8, "trip_need_not_moved_in"),
        };

        // City-wide churn read via CityStatisticsSystem. All five statistic
        // types are CollectionType.Daily, so the returned ints are the
        // most-recent-day values. The agent treats these as "current rate"
        // signals — diffing across snapshots gives the period total.
        // Returns null if the statistics system didn't resolve.
        public object ReadChurnStats()
        {
            if (_cityStatistics == null) return null;
            try
            {
                var byReason = new Dictionary<string, int>();
                foreach (var (value, key) in s_moveAwayReasons)
                    byReason[key] = _cityStatistics.GetStatisticValue(StatisticType.MovedAwayReason, value);

                return new
                {
                    births_daily         = _cityStatistics.GetStatisticValue(StatisticType.BirthRate, 0),
                    deaths_daily         = _cityStatistics.GetStatisticValue(StatisticType.DeathRate, 0),
                    moved_in_daily       = _cityStatistics.GetStatisticValue(StatisticType.CitizensMovedIn, 0),
                    moved_away_daily     = _cityStatistics.GetStatisticValue(StatisticType.CitizensMovedAway, 0),
                    moved_away_by_reason = byReason,
                };
            }
            catch (Exception ex)
            {
                _log.Warn($"ReadChurnStats failed: {ex.Message}");
                return null;
            }
        }

        // City-wide social-condition stats. Crime and homelessness are the
        // bread and butter of neighborhood-decline / political-pressure
        // stories. Unemployment paired with the existing employed-via-Worker
        // count gives the agent an unemployment rate.
        public object ReadSocialStats()
        {
            if (_cityStatistics == null) return null;
            try
            {
                return new
                {
                    homeless_count   = _cityStatistics.GetStatisticValue(StatisticType.HomelessCount, 0),
                    unemployed_count = _cityStatistics.GetStatisticValue(StatisticType.Unemployed, 0),
                    crime_count      = _cityStatistics.GetStatisticValue(StatisticType.CrimeCount, 0),
                    crime_rate       = _cityStatistics.GetStatisticValue(StatisticType.CrimeRate, 0),
                };
            }
            catch (Exception ex)
            {
                _log.Warn($"ReadSocialStats failed: {ex.Message}");
                return null;
            }
        }

        // City-wide budget read. Income and ResidentialTaxableIncome are
        // verified against multi-day live data — they move and the residential
        // value drives the bulk of city revenue. city.money already carries
        // the running balance, so the agent can compute net flow from those
        // two plus the previous snapshot's money field.
        //
        // Expense, CommercialTaxableIncome, IndustrialTaxableIncome, and
        // OfficeTaxableIncome all returned 0 against parameter=0 on a city
        // with 60 commercial + 17 industrial buildings and a known-negative
        // net cash flow. They almost certainly need a non-zero parameter to
        // roll up correctly (sub-category sums like Expense-by-service or
        // taxable-income-by-density), the same way MovedAwayReason is keyed
        // by the reason enum. Dropped from the snapshot until we know the
        // right parameter shape — wrong data is worse than missing data.
        // Follow-up: https://github.com/williamlang/city-storytelling-mod/issues
        public object ReadBudgetStats()
        {
            if (_cityStatistics == null) return null;
            try
            {
                return new
                {
                    income_daily    = _cityStatistics.GetStatisticValue(StatisticType.Income, 0),
                    tax_residential = _cityStatistics.GetStatisticValue(StatisticType.ResidentialTaxableIncome, 0),
                };
            }
            catch (Exception ex)
            {
                _log.Warn($"ReadBudgetStats failed: {ex.Message}");
                return null;
            }
        }
    }
}
