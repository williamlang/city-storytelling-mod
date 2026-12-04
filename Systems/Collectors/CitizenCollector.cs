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
    // Everything read by walking Citizen entities: the demographics rollup,
    // the per-citizen sample, and the per-district crime and tourist counts.
    sealed class CitizenCollector
    {
        readonly CityContext _city;
        readonly ExportDiagnostics _diagnostics;
        EntityManager EntityManager => _city.EntityManager;

        public CitizenCollector(CityContext city, ExportDiagnostics diagnostics)
        {
            _city = city;
            _diagnostics = diagnostics;
        }

        // True for a living resident, with the household they belong to. Same
        // rule as Game.Citizens.CitizenUtils.IsResident — no tourists,
        // commuters or citizens on their way out of the city — plus a check
        // for the dead, whom the agent shouldn't reference as if they were
        // still around.
        bool TryGetResidentHousehold(Entity c, out Entity household)
        {
            household = Entity.Null;
            if (!_city.TryGet<Citizen>(c, out var citizen)) return false;
            if ((citizen.m_State & (CitizenFlags.Tourist | CitizenFlags.Commuter | CitizenFlags.MovingAwayReachOC)) != 0) return false;
            if (!EntityManager.HasComponent<HouseholdMember>(c)) return false;
            Entity hh = EntityManager.GetComponentData<HouseholdMember>(c).m_Household;
            if (EntityManager.HasComponent<TouristHousehold>(hh)) return false;
            if (EntityManager.HasComponent<CommuterHousehold>(hh)) return false;
            if (IsDead(c)) return false;
            household = hh;
            return true;
        }

        bool IsDead(Entity c)
        {
            return _city.TryGet<HealthProblem>(c, out var hp)
                && (hp.m_Flags & HealthProblemFlags.Dead) != 0;
        }

        // The household's residence building, or Entity.Null. Mirrors the
        // CitizenUIUtils.GetResidenceEntity resolution order: PropertyRenter
        // (normal renter) first, then HomelessHousehold.m_TempHome.
        Entity HomeBuildingOf(Entity household)
        {
            if (_city.TryGet<Game.Buildings.PropertyRenter>(household, out var renter)
                && EntityManager.Exists(renter.m_Property))
            {
                return renter.m_Property;
            }
            if (_city.TryGet<HomelessHousehold>(household, out var homeless)
                && EntityManager.Exists(homeless.m_TempHome))
            {
                return homeless.m_TempHome;
            }
            return Entity.Null;
        }

        // Cap on how many citizens the demographics rollup walks. Past it the
        // block reports `truncated: true`.
        const int MaxCitizensSampled = 5000;

        // Aggregate citizen-level signals into a snapshot demographics block.
        // CitizenFlags (m_State) is treated opaquely: we split its ToString into named
        // flags (AgeBit1, Male, EducationBit2, ...) and count each. The agent can
        // interpret the flag names without us needing to decode the bit layout.
        public object CollectDemographics()
        {
            var flagCounts = new Dictionary<string, int>();
            long wellbeingSum = 0, healthSum = 0;
            int wellbeingN = 0, healthN = 0;
            int employed = 0;
            int birthdayMin = int.MaxValue, birthdayMax = int.MinValue;
            bool sawBirthday = false;

            const BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var stateField     = typeof(Citizen).GetField("m_State", bf);
            var wellbeingField = typeof(Citizen).GetField("m_WellBeing", bf);
            var healthField    = typeof(Citizen).GetField("m_Health", bf);
            var birthdayField  = typeof(Citizen).GetField("m_BirthDay", bf);
            var workerWorkplaceField = typeof(Worker).GetField("m_Workplace", bf);

            using var entities = _city.Citizens.ToEntityArray(Allocator.Temp);
            int totalEntities = entities.Length;
            int cap = Math.Min(totalEntities, MaxCitizensSampled);

            bool diagged = false;
            for (int i = 0; i < cap; i++)
            {
                var e = entities[i];
                if (!EntityManager.HasComponent<Citizen>(e)) continue;
                var c = EntityManager.GetComponentData<Citizen>(e);

                if (stateField != null)
                {
                    string flags = stateField.GetValue(c)?.ToString() ?? "";
                    foreach (var part in flags.Split(','))
                    {
                        var trimmed = part.Trim();
                        if (trimmed.Length == 0) continue;
                        flagCounts.TryGetValue(trimmed, out int prev);
                        flagCounts[trimmed] = prev + 1;
                    }
                }
                if (wellbeingField != null) { wellbeingSum += Convert.ToInt64(wellbeingField.GetValue(c)); wellbeingN++; }
                if (healthField != null)    { healthSum    += Convert.ToInt64(healthField.GetValue(c));    healthN++; }
                if (birthdayField != null)
                {
                    int bday = Convert.ToInt32(birthdayField.GetValue(c));
                    if (bday < birthdayMin) birthdayMin = bday;
                    if (bday > birthdayMax) birthdayMax = bday;
                    sawBirthday = true;
                }

                // Worker / HasJobSeeker / CarKeeper / CrimeVictim etc. are passive marker
                // components on (nearly) every citizen, not state flags. The real "is
                // employed" signal is Worker.m_Workplace pointing at a non-null entity.
                if (workerWorkplaceField != null && EntityManager.HasComponent<Worker>(e))
                {
                    if (!diagged) { diagged = true; _diagnostics.DumpFieldsOnce<Worker>(e, "citizen"); }
                    var w = EntityManager.GetComponentData<Worker>(e);
                    var workplace = (Entity)workerWorkplaceField.GetValue(w);
                    if (workplace != Entity.Null) employed++;
                }
            }

            return new
            {
                citizens_total = totalEntities,
                sampled = cap,
                truncated = totalEntities > cap,

                flag_counts = flagCounts,
                avg_wellbeing = wellbeingN > 0 ? (double?)((double)wellbeingSum / wellbeingN) : null,
                avg_health    = healthN > 0    ? (double?)((double)healthSum    / healthN)    : null,
                birthday_min = sawBirthday ? (int?)birthdayMin : null,
                birthday_max = sawBirthday ? (int?)birthdayMax : null,

                // Citizens with Worker.m_Workplace pointing at a non-null entity.
                // Worker is added on employment, so this equals "currently employed".
                // Non-employed = citizens_total - employed (includes kids, retirees, students,
                // job-seekers; can't be split further without parsing m_State age bits).
                employed = employed,
            };
        }

        // Per-citizen sample. Walks every Citizen entity, filters down to
        // residents (skips tourists, commuters, moving-away, dead), then
        // builds the output by:
        //   1. always including every Followed citizen (rare — the player
        //      has explicitly opted in to tracking them, so they're the
        //      ones most likely to anchor a story),
        //   2. randomly filling the remaining slots up to MaxSample, seeded
        //      by the export's unix timestamp so each snapshot's sample is
        //      reproducible-from-the-filename while still rotating over time.
        //
        // Per-citizen fields cover the storyteller's "who are these people"
        // anchors: rendered name, age band, education, home district,
        // workplace, school. Wealth tier requires a CitizenHappinessParameterData
        // singleton join we don't do yet — punted to a follow-up.
        const int CitizensSampleMaxSize = 30;

        public object CollectCitizensSample(DistrictIndex districts, int sampleSeed)
        {
            var followed = new List<Entity>();
            var others = new List<Entity>();

            using var entities = _city.Citizens.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var c = entities[i];
                if (!TryGetResidentHousehold(c, out _)) continue;

                if (EntityManager.HasComponent<Followed>(c))
                    followed.Add(c);
                else
                    others.Add(c);
            }

            int eligibleTotal = followed.Count + others.Count;

            var picked = new List<Entity>(followed);
            if (picked.Count < CitizensSampleMaxSize && others.Count > 0)
            {
                int needed = CitizensSampleMaxSize - picked.Count;
                if (others.Count <= needed)
                {
                    picked.AddRange(others);
                }
                else
                {
                    var rand = new System.Random(sampleSeed);
                    // Fisher-Yates partial shuffle: first `needed` slots
                    // of `others` after the loop is a uniform random subset.
                    for (int i = 0; i < needed; i++)
                    {
                        int j = rand.Next(i, others.Count);
                        (others[i], others[j]) = (others[j], others[i]);
                        picked.Add(others[i]);
                    }
                }
            }

            var citizens = new List<object>(picked.Count);
            for (int i = 0; i < picked.Count; i++)
            {
                var c = picked[i];
                var citizen = EntityManager.GetComponentData<Citizen>(c);
                var hh = EntityManager.GetComponentData<HouseholdMember>(c).m_Household;

                string name = _city.Names.GetRenderedLabelName(c);

                // Home: the household's residence building, binned by district.
                Entity homeBuilding = HomeBuildingOf(hh);
                string homeDistrict = homeBuilding != Entity.Null ? districts.NameOf(homeBuilding) : null;

                // Workplace: Worker.m_Workplace is the company entity; if
                // the company carries PropertyRenter, the rented building
                // is the human-readable name we want (e.g. "Brevik Lumber Co.").
                string workplace = null;
                if (_city.TryGet<Worker>(c, out var worker)
                    && EntityManager.Exists(worker.m_Workplace))
                {
                    Entity wp = worker.m_Workplace;
                    if (_city.TryGet<Game.Buildings.PropertyRenter>(wp, out var wrenter)
                        && EntityManager.Exists(wrenter.m_Property))
                    {
                        workplace = _city.Names.GetRenderedLabelName(wrenter.m_Property);
                    }
                    else
                    {
                        workplace = _city.Names.GetRenderedLabelName(wp);
                    }
                }

                string school = null;
                if (_city.TryGet<Game.Citizens.Student>(c, out var student)
                    && EntityManager.Exists(student.m_School))
                {
                    school = _city.Names.GetRenderedLabelName(student.m_School);
                }

                citizens.Add(new
                {
                    id = $"{c.Index}-{c.Version}",
                    name = name,
                    gender = (citizen.m_State & CitizenFlags.Male) != 0 ? "male" : "female",
                    age = citizen.GetAge().ToString().ToLowerInvariant(),
                    education = SnapshotLabels.CitizenEducation(citizen.GetEducationLevel()),
                    happiness = citizen.Happiness,
                    home_district = homeDistrict,
                    workplace = workplace,
                    school = school,
                    followed = EntityManager.HasComponent<Followed>(c),
                    is_criminal = EntityManager.HasComponent<Criminal>(c),
                });
            }

            return new
            {
                sampled = citizens.Count,
                eligible_total = eligibleTotal,
                followed_count = followed.Count,
                citizens = citizens,
            };
        }

        // Counts active criminals (citizens carrying Game.Citizens.Criminal),
        // binned by home district. Replaces the v0.6 CrimeProducer.m_Crime
        // accumulator, which saturated everywhere and gave no spatial signal —
        // ~all buildings carry CrimeProducer and the per-building counter
        // climbs over time regardless of district. Active criminals concentrate
        // in specific home districts so the agent gets the "rough neighborhood"
        // signal it needs.
        //
        // Applies the same resident filter as CollectCitizensSample (skips
        // tourists, commuters, moving-away, dead). City-wide count is the
        // unfiltered total of active resident criminals; per-district counts
        // only include those whose home district resolves.
        public object CollectCrimeByDistrict(DistrictIndex districts)
        {
            int cityCount = 0;
            var byDistrictCounts = new Dictionary<string, int>();

            using var entities = _city.Citizens.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var c = entities[i];
                if (!EntityManager.HasComponent<Criminal>(c)) continue;
                if (!TryGetResidentHousehold(c, out Entity hh)) continue;

                cityCount++;

                Entity homeBuilding = HomeBuildingOf(hh);
                string districtName = homeBuilding != Entity.Null ? districts.NameOf(homeBuilding) : null;
                if (districtName != null)
                {
                    byDistrictCounts.TryGetValue(districtName, out int n);
                    byDistrictCounts[districtName] = n + 1;
                }
            }

            var byDistrict = new Dictionary<string, object>();
            foreach (var kv in byDistrictCounts)
                byDistrict[kv.Key] = new { active_criminals = kv.Value };

            return new
            {
                city = new { active_criminals = cityCount },
                by_district = byDistrict,
            };
        }

        // Per-district tourist density (#34 part 1). Walks every citizen
        // carrying CitizenFlags.Tourist, resolves where they currently are via
        // CurrentBuilding.m_CurrentBuilding, and bins that building by
        // CurrentDistrict — the same per-entity → bin-by-district pattern as
        // PollutionCollector / LandValueCollector / CollectCrimeByDistrict.
        //
        // Tourists are explicitly filtered *out* of citizens_sample (residents
        // only), so spatially they were invisible: the city knew "312 visitors"
        // but not where they were. This is the where.
        //
        // `total` is the walked count of every live tourist. It can differ from
        // city.tourists_current, which comes from the game's own TouristSystem
        // metric rather than a citizen walk — this block is the spatial
        // breakdown, not a replacement for that headline number. Tourists with
        // no resolvable current building (in transit between places, leaving the
        // city) count toward `total` but land in no district, so the by_district
        // counts can sum to less than `total`.
        public object CollectTourists(DistrictIndex districts)
        {
            int cityTotal = 0;
            var byDistrictCounts = new Dictionary<string, int>();

            using var entities = _city.Citizens.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var c = entities[i];
                if (!_city.TryGet<Citizen>(c, out var citizen)) continue;
                if ((citizen.m_State & CitizenFlags.Tourist) == 0) continue;
                if (IsDead(c)) continue;

                cityTotal++;

                if (!_city.TryGet<CurrentBuilding>(c, out var cb)) continue;
                Entity building = cb.m_CurrentBuilding;
                if (building == Entity.Null || !EntityManager.Exists(building)) continue;
                string districtName = districts.NameOf(building);
                if (districtName != null)
                {
                    byDistrictCounts.TryGetValue(districtName, out int n);
                    byDistrictCounts[districtName] = n + 1;
                }
            }

            var byDistrict = new Dictionary<string, object>();
            foreach (var kv in byDistrictCounts)
                byDistrict[kv.Key] = new { count = kv.Value };

            return new
            {
                city = new { total = cityTotal },
                by_district = byDistrict,
            };
        }
    }
}
