using System;
using System.Collections.Generic;
using System.Globalization;

namespace CityStoryMod.Snapshot
{
    // Slim fingerprint for every building, kept between snapshots so the
    // diff can surface per-district demolitions and constructions
    // separately from the existing net `district_zone_deltas`. The agent
    // needs the *churn* (e.g. "6 down, 4 up") to write displacement
    // stories, not just the net change.
    public struct BuildingFingerprint
    {
        public string Type;             // "residential" / "industrial" / ...
        public string DistrictName;     // null if outside any district
    }

    // Slim per-export record of a CustomName-tagged building. Backs the
    // churn diff that surfaces "Inger Brevik Elementary opened in March".
    // Type comes from BuildingTypeFromMarkers so the agent can react
    // differently to a new school vs a new low-density house being named
    // by the player.
    public struct NamedBuilding
    {
        public string Id;
        public string Name;
        public string Type;
        public string DistrictName;   // null if not in any district
    }

    // Lightweight id+name pair used for renaming/add/remove detection on
    // the simple entity classes that stay in the snapshot.
    public struct NameRef
    {
        public string Id;
        public string Name;
    }

    // The facts from one export that the next export's diff compares against.
    // Deliberately slim — ids, names and counts, not the snapshot itself — so
    // holding one between exports costs little even on a large city.
    public sealed class SnapshotFacts
    {
        public string SnapshotId;
        public DateTime IngameDate;
        public Dictionary<string, int> ZoneCounts;
        public Dictionary<string, Dictionary<string, int>> DistrictZones;   // districtName → {zoneType → count}
        public Dictionary<string, NamedBuilding> NamedBuildings;            // entityId → fingerprint
        public Dictionary<string, BuildingFingerprint> AllBuildings;        // entityId → slim fingerprint for churn
        public Dictionary<string, NameRef> OutsideConnections;
        public Dictionary<string, NameRef> WaterSources;
        // Default (Present=false) until an export sees the Elections peer mod.
        public PoliticsSummary Politics;
    }

    // The snapshot's `diff` block: bulk signals that surface temporal change
    // between snapshots. Spatial geometry stays in carto/processed/; this is
    // where "what just happened in the city" lives.
    //
    // Holds the previous export's facts in memory, so the baseline resets on
    // mod reload (CS2 launch), and ExportSystem calls Reset on every save
    // load. Cross-session diffs would need the last on-disk snapshot read
    // back on first export.
    //
    // No game types in here on purpose: the comparison is the part of the
    // export that can be unit-tested, so it lives apart from the ECS code
    // that gathers the facts.
    public sealed class SnapshotDiff
    {
        SnapshotFacts _baseline;

        // Returns the diff of `current` against the baseline, or null when
        // there is none to compare against. Leaves the baseline alone.
        public object CompareToBaseline(SnapshotFacts current)
        {
            return _baseline != null ? Compute(_baseline, current) : null;
        }

        // Makes `written` what the next export is compared to. Call only once
        // its snapshot file is on disk: the diff names the baseline by id, and
        // changes since a snapshot nobody can read would be lost.
        public void SetBaseline(SnapshotFacts written)
        {
            _baseline = written;
        }

        // Drops the baseline, so the next export has no diff. Called when a
        // save is loaded: the loaded world is a different city, or the same
        // city at another point in time, and a comparison across that edge
        // would report the whole difference as demolition and construction.
        public void Reset()
        {
            _baseline = null;
        }

        public static object Compute(SnapshotFacts previous, SnapshotFacts current)
        {
            int? ingameDaysElapsed = (int)(current.IngameDate - previous.IngameDate).TotalDays;

            // City-wide zone changes. Only emit zones that actually changed.
            var zonesDelta = new Dictionary<string, object>();
            if (previous.ZoneCounts != null)
            {
                foreach (var kv in current.ZoneCounts)
                {
                    previous.ZoneCounts.TryGetValue(kv.Key, out int prev);
                    if (prev != kv.Value)
                        zonesDelta[kv.Key] = new { from = prev, to = kv.Value, delta = kv.Value - prev };
                }
                foreach (var kv in previous.ZoneCounts)
                {
                    if (!current.ZoneCounts.ContainsKey(kv.Key) && kv.Value != 0)
                        zonesDelta[kv.Key] = new { from = kv.Value, to = 0, delta = -kv.Value };
                }
            }

            // Per-district zone changes. Surfaces subdivision-opening signals
            // ("Pine Quarter +45 residential"). Only emits districts where at
            // least one zone type changed; within a district, only the changed
            // zone types appear.
            var districtZoneDeltas = new Dictionary<string, object>();
            if (previous.DistrictZones != null)
            {
                foreach (var kv in current.DistrictZones)
                {
                    var perZone = new Dictionary<string, object>();
                    previous.DistrictZones.TryGetValue(kv.Key, out var prevZones);
                    foreach (var zk in kv.Value)
                    {
                        int prev = 0;
                        prevZones?.TryGetValue(zk.Key, out prev);
                        if (prev != zk.Value)
                            perZone[zk.Key] = new { from = prev, to = zk.Value, delta = zk.Value - prev };
                    }
                    // Zone types that existed before and dropped to 0 / missing now.
                    if (prevZones != null)
                    {
                        foreach (var pz in prevZones)
                        {
                            if (!kv.Value.ContainsKey(pz.Key) && pz.Value != 0)
                                perZone[pz.Key] = new { from = pz.Value, to = 0, delta = -pz.Value };
                        }
                    }
                    if (perZone.Count > 0) districtZoneDeltas[kv.Key] = perZone;
                }
                // Districts that existed before but are gone now (renamed or removed).
                foreach (var pv in previous.DistrictZones)
                {
                    if (current.DistrictZones.ContainsKey(pv.Key)) continue;
                    var dropped = new Dictionary<string, object>();
                    foreach (var pz in pv.Value)
                    {
                        if (pz.Value != 0)
                            dropped[pz.Key] = new { from = pz.Value, to = 0, delta = -pz.Value };
                    }
                    if (dropped.Count > 0) districtZoneDeltas[pv.Key] = dropped;
                }
            }

            // Named-building churn. Catches CS2's auto-named civic buildings
            // ("Halverson Crossing High School" appearing) AND player-renamed
            // buildings (intentional canon links). Type comes from
            // BuildingTypeFromMarkers so the agent can react differently to a
            // new school vs a new low-density house.
            var nbAdded = new List<object>();
            var nbRemoved = new List<object>();
            var nbRenamed = new List<object>();
            if (previous.NamedBuildings != null)
            {
                foreach (var kv in current.NamedBuildings)
                {
                    if (!previous.NamedBuildings.TryGetValue(kv.Key, out var prev))
                    {
                        nbAdded.Add(new { id = kv.Value.Id, name = kv.Value.Name, type = kv.Value.Type, district = kv.Value.DistrictName });
                        continue;
                    }
                    if (prev.Name != kv.Value.Name)
                    {
                        nbRenamed.Add(new { id = kv.Value.Id, from = prev.Name, to = kv.Value.Name, type = kv.Value.Type, district = kv.Value.DistrictName });
                    }
                }
                foreach (var pv in previous.NamedBuildings)
                {
                    if (!current.NamedBuildings.ContainsKey(pv.Key))
                        nbRemoved.Add(new { id = pv.Value.Id, name = pv.Value.Name, type = pv.Value.Type, district = pv.Value.DistrictName });
                }
            }

            var ocDiff = DiffNameRefs(previous.OutsideConnections, current.OutsideConnections);
            var wsDiff = DiffNameRefs(previous.WaterSources, current.WaterSources);

            // Elections peer mod (#43). Surfaces the transitions worth a canon
            // event: the campaign moving stage, a new mayor taking office, and a
            // concluded election. Null when Elections isn't loaded (or wasn't on
            // the previous export — no baseline to compare).
            object politicsDiff = ComputePoliticsDiff(previous.Politics, current.Politics);

            // v0.4 — per-district demolition/construction churn. Sits next to
            // (not replacing) district_zone_deltas: the latter is net change,
            // this is gross movement on both sides. Stories about
            // displacement, gentrification, or industrial cleanup need to
            // know both buildings appeared AND others disappeared, not just
            // the net.
            object buildingChurn = previous.AllBuildings != null
                ? ComputeBuildingChurn(previous.AllBuildings, current.AllBuildings)
                : null;

            return new
            {
                since_snapshot_id = previous.SnapshotId,
                since_captured_at_ingame = previous.IngameDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ingame_days_elapsed = ingameDaysElapsed,
                zones_delta = zonesDelta,
                district_zone_deltas = districtZoneDeltas,
                building_churn = buildingChurn,
                named_buildings = new { added = nbAdded, removed = nbRemoved, renamed = nbRenamed },
                outside_connections = new { added = ocDiff.added, removed = ocDiff.removed, changed = ocDiff.changed },
                water_sources = new { added = wsDiff.added, removed = wsDiff.removed, changed = wsDiff.changed },
                politics = politicsDiff,
            };
        }

        // Election transitions between two snapshots. Returns null unless
        // Elections was present on BOTH exports and at least one storyworthy
        // change occurred — so the agent only sees this key when there's an
        // event to write. The mayor change reports party for the
        // power-changed-hands framing; the concluded election reports the
        // winner so /events-resolve can land a results-night piece.
        static object ComputePoliticsDiff(PoliticsSummary prev, PoliticsSummary cur)
        {
            if (!prev.Present || !cur.Present) return null;

            var changes = new Dictionary<string, object>();

            if (prev.Stage != cur.Stage)
                changes["stage"] = new { from = prev.Stage, to = cur.Stage };

            // New mayor: the name changed (an election was certified, or the
            // first mayor took office). Skip null→null and transient nulls.
            if (!string.IsNullOrEmpty(cur.MayorName) && cur.MayorName != prev.MayorName)
                changes["new_mayor"] = new
                {
                    name = cur.MayorName,
                    party_index = cur.MayorPartyIndex,
                    from = prev.MayorName,
                    incumbent_party_held = cur.MayorPartyIndex == prev.MayorPartyIndex && !string.IsNullOrEmpty(prev.MayorName),
                };

            // Concluded election, reported once. Either its result is there now
            // and wasn't before, or the schedule has moved on to a later year
            // without us ever seeing the result: Elections clears the winner
            // when it schedules the next campaign, so exports far apart can miss
            // it. In that case it is the previous election that concluded, and
            // who won it is unknown. A runoff also moves the date, but settles
            // nothing.
            bool sameElection = cur.ElectionYear == prev.ElectionYear && cur.ElectionMonth == prev.ElectionMonth;
            if (HasResult(cur))
            {
                if (!HasResult(prev) || !sameElection)
                    changes["election_concluded"] = new
                    {
                        winner_index = (int?)cur.WinnerIndex,
                        winner_name = cur.WinnerName,
                        election = ElectionDate(cur),
                    };
            }
            else if (!HasResult(prev) && !cur.RunoffActive
                && prev.ElectionYear > 0 && cur.ElectionYear > prev.ElectionYear)
            {
                changes["election_concluded"] = new
                {
                    winner_index = (int?)null,
                    winner_name = (string)null,
                    election = ElectionDate(prev),
                };
            }

            return changes.Count > 0 ? changes : null;
        }

        // Elections sets the winner index an hour before it announces the
        // results, from the votes counted so far. It is final once the stage
        // has left Voting.
        static bool HasResult(PoliticsSummary p) => p.WinnerIndex >= 0 && p.Stage != "Voting";

        static string ElectionDate(PoliticsSummary p) => p.ElectionYear > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0:D4}-{1:D2}", p.ElectionYear, Math.Max(1, p.ElectionMonth))
            : null;

        // Generic added/removed/renamed diff for the simple id+name entity classes.
        static (List<object> added, List<object> removed, List<object> changed) DiffNameRefs(
            Dictionary<string, NameRef> prev,
            Dictionary<string, NameRef> current)
        {
            var added = new List<object>();
            var removed = new List<object>();
            var changed = new List<object>();
            if (prev == null) prev = new Dictionary<string, NameRef>();

            foreach (var kv in current)
            {
                if (!prev.TryGetValue(kv.Key, out var p))
                    added.Add(new { id = kv.Value.Id, name = kv.Value.Name });
                else if (p.Name != kv.Value.Name)
                    changed.Add(new { id = kv.Value.Id, name = kv.Value.Name, changes = new { name = new { from = p.Name, to = kv.Value.Name } } });
            }
            foreach (var kv in prev)
            {
                if (!current.ContainsKey(kv.Key))
                    removed.Add(new { id = kv.Value.Id, name = kv.Value.Name });
            }
            return (added, removed, changed);
        }

        // Gross churn: ids present last time but gone now = demolition;
        // present now but not last time = construction. Aggregated by
        // (district, zone-type) so the agent gets a story-sized signal,
        // not a per-id event stream. Buildings without a resolved district
        // get binned under "_unassigned" so the totals stay honest.
        static object ComputeBuildingChurn(
            Dictionary<string, BuildingFingerprint> prev,
            Dictionary<string, BuildingFingerprint> current)
        {
            var demolitions  = new Dictionary<string, Dictionary<string, int>>();
            var constructions = new Dictionary<string, Dictionary<string, int>>();
            int totalDemo = 0, totalCons = 0;

            foreach (var kv in prev)
            {
                if (current.ContainsKey(kv.Key)) continue;
                string district = kv.Value.DistrictName ?? "_unassigned";
                if (!demolitions.TryGetValue(district, out var byType))
                {
                    byType = new Dictionary<string, int>();
                    demolitions[district] = byType;
                }
                byType.TryGetValue(kv.Value.Type, out int n);
                byType[kv.Value.Type] = n + 1;
                totalDemo++;
            }
            foreach (var kv in current)
            {
                if (prev.ContainsKey(kv.Key)) continue;
                string district = kv.Value.DistrictName ?? "_unassigned";
                if (!constructions.TryGetValue(district, out var byType))
                {
                    byType = new Dictionary<string, int>();
                    constructions[district] = byType;
                }
                byType.TryGetValue(kv.Value.Type, out int n);
                byType[kv.Value.Type] = n + 1;
                totalCons++;
            }

            return new
            {
                total_demolished = totalDemo,
                total_constructed = totalCons,
                demolitions_by_district = demolitions,
                constructions_by_district = constructions,
            };
        }
    }
}
