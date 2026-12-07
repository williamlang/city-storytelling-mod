using System;
using System.Collections.Generic;
using System.Linq;
using CityStoryMod.Snapshot;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    // The snapshot's `diff` block. Assertions go through the serialized JSON
    // because that — key names, nesting, nulls — is the contract the
    // storyteller reads, not the C# objects behind it.
    public class SnapshotDiffTests
    {
        // ---- helpers ----

        static SnapshotFacts Facts(string id = "snapshot-1", string date = "2026-03-01")
        {
            return new SnapshotFacts
            {
                SnapshotId = id,
                IngameDate = DateTime.Parse(date),
                ZoneCounts = new Dictionary<string, int>(),
                DistrictZones = new Dictionary<string, Dictionary<string, int>>(),
                NamedBuildings = new Dictionary<string, NamedBuilding>(),
                AllBuildings = new Dictionary<string, BuildingFingerprint>(),
                OutsideConnections = new Dictionary<string, NameRef>(),
                WaterSources = new Dictionary<string, NameRef>(),
            };
        }

        static JObject Diff(SnapshotFacts previous, SnapshotFacts current) =>
            JObject.FromObject(SnapshotDiff.Compute(previous, current));

        static NamedBuilding Named(string id, string name, string type = "service", string district = null) =>
            new NamedBuilding { Id = id, Name = name, Type = type, DistrictName = district };

        static BuildingFingerprint Building(string type, string district = null) =>
            new BuildingFingerprint { Type = type, DistrictName = district };

        static NameRef Ref(string id, string name) => new NameRef { Id = id, Name = name };

        static PoliticsSummary Politics(string stage = "campaign", string mayor = null, int mayorParty = 0,
            int year = 2026, int month = 11, int winner = -1, string winnerName = null) =>
            new PoliticsSummary
            {
                Present = true, Stage = stage, MayorName = mayor, MayorPartyIndex = mayorParty,
                ElectionYear = year, ElectionMonth = month, WinnerIndex = winner, WinnerName = winnerName,
            };

        // ---- baseline handling ----

        [Fact]
        public void the_first_export_has_no_diff_and_becomes_the_baseline()
        {
            var differ = new SnapshotDiff();

            differ.Advance(Facts("snapshot-1")).Should().BeNull();

            JObject second = JObject.FromObject(differ.Advance(Facts("snapshot-2")));
            second.Value<string>("since_snapshot_id").Should().Be("snapshot-1");
        }

        [Fact]
        public void each_export_is_compared_to_the_one_before_it()
        {
            var differ = new SnapshotDiff();
            differ.Advance(Facts("snapshot-1"));
            differ.Advance(Facts("snapshot-2"));

            JObject third = JObject.FromObject(differ.Advance(Facts("snapshot-3")));

            third.Value<string>("since_snapshot_id").Should().Be("snapshot-2");
        }

        [Fact]
        public void a_reset_drops_the_baseline_so_a_loaded_save_is_not_diffed_against_the_last_one()
        {
            var differ = new SnapshotDiff();
            differ.Advance(Facts("snapshot-1"));

            differ.Reset();

            differ.Advance(Facts("snapshot-2")).Should().BeNull();
            JObject third = JObject.FromObject(differ.Advance(Facts("snapshot-3")));
            third.Value<string>("since_snapshot_id").Should().Be("snapshot-2");
        }

        [Fact]
        public void reports_what_it_was_compared_against_and_the_days_elapsed()
        {
            JObject diff = Diff(Facts("snapshot-1", "2026-03-01"), Facts("snapshot-2", "2026-03-15"));

            diff.Value<string>("since_snapshot_id").Should().Be("snapshot-1");
            diff.Value<string>("since_captured_at_ingame").Should().Be("2026-03-01");
            diff.Value<int>("ingame_days_elapsed").Should().Be(14);
        }

        [Fact]
        public void the_block_keeps_its_documented_key_order()
        {
            JObject diff = Diff(Facts(), Facts());

            diff.Properties().Select(p => p.Name).Should().Equal(
                "since_snapshot_id", "since_captured_at_ingame", "ingame_days_elapsed",
                "zones_delta", "district_zone_deltas", "building_churn",
                "named_buildings", "outside_connections", "water_sources", "politics");
        }

        [Fact]
        public void an_unchanged_city_produces_empty_sections()
        {
            var a = Facts();
            a.ZoneCounts["residential"] = 10;
            a.AllBuildings["1-1"] = Building("residential", "Pine Quarter");
            var b = Facts();
            b.ZoneCounts["residential"] = 10;
            b.AllBuildings["1-1"] = Building("residential", "Pine Quarter");

            JObject diff = Diff(a, b);

            ((JObject)diff["zones_delta"]).Count.Should().Be(0);
            ((JObject)diff["district_zone_deltas"]).Count.Should().Be(0);
            diff["building_churn"].Value<int>("total_demolished").Should().Be(0);
            diff["building_churn"].Value<int>("total_constructed").Should().Be(0);
            ((JArray)diff["named_buildings"]["added"]).Should().BeEmpty();
            diff["politics"].Type.Should().Be(JTokenType.Null);
        }

        // ---- zones ----

        [Fact]
        public void zones_delta_lists_only_the_zone_types_that_changed()
        {
            var a = Facts();
            a.ZoneCounts["residential"] = 100;
            a.ZoneCounts["commercial"] = 20;
            var b = Facts();
            b.ZoneCounts["residential"] = 145;
            b.ZoneCounts["commercial"] = 20;

            JObject zones = (JObject)Diff(a, b)["zones_delta"];

            zones.Properties().Select(p => p.Name).Should().Equal("residential");
            zones["residential"].Value<int>("from").Should().Be(100);
            zones["residential"].Value<int>("to").Should().Be(145);
            zones["residential"].Value<int>("delta").Should().Be(45);
        }

        [Fact]
        public void a_zone_type_that_disappears_is_reported_as_dropping_to_zero()
        {
            var a = Facts();
            a.ZoneCounts["extractor"] = 3;

            JObject zones = (JObject)Diff(a, Facts())["zones_delta"];

            zones["extractor"].Value<int>("from").Should().Be(3);
            zones["extractor"].Value<int>("to").Should().Be(0);
            zones["extractor"].Value<int>("delta").Should().Be(-3);
        }

        [Fact]
        public void district_zone_deltas_cover_changed_and_new_districts_only()
        {
            var a = Facts();
            a.DistrictZones["Pine Quarter"] = new Dictionary<string, int> { ["residential"] = 10, ["commercial"] = 2 };
            a.DistrictZones["Old Town"] = new Dictionary<string, int> { ["residential"] = 30 };
            var b = Facts();
            b.DistrictZones["Pine Quarter"] = new Dictionary<string, int> { ["residential"] = 55, ["commercial"] = 2 };
            b.DistrictZones["Old Town"] = new Dictionary<string, int> { ["residential"] = 30 };
            b.DistrictZones["Harbor"] = new Dictionary<string, int> { ["industrial"] = 4 };

            JObject deltas = (JObject)Diff(a, b)["district_zone_deltas"];

            deltas.Properties().Select(p => p.Name).Should().BeEquivalentTo(new[] { "Pine Quarter", "Harbor" });
            ((JObject)deltas["Pine Quarter"]).Properties().Select(p => p.Name).Should().Equal("residential");
            deltas["Pine Quarter"]["residential"].Value<int>("delta").Should().Be(45);
            deltas["Harbor"]["industrial"].Value<int>("from").Should().Be(0);
            deltas["Harbor"]["industrial"].Value<int>("to").Should().Be(4);
        }

        [Fact]
        public void a_removed_or_renamed_district_reports_its_zones_dropping_to_zero()
        {
            var a = Facts();
            a.DistrictZones["Old Town"] = new Dictionary<string, int> { ["residential"] = 30, ["office"] = 0 };

            JObject deltas = (JObject)Diff(a, Facts())["district_zone_deltas"];

            ((JObject)deltas["Old Town"]).Properties().Select(p => p.Name).Should().Equal("residential");
            deltas["Old Town"]["residential"].Value<int>("delta").Should().Be(-30);
        }

        // ---- buildings ----

        [Fact]
        public void building_churn_reports_gross_movement_per_district_and_type()
        {
            var a = Facts();
            a.AllBuildings["1-1"] = Building("residential", "Pine Quarter");
            a.AllBuildings["2-1"] = Building("residential", "Pine Quarter");
            a.AllBuildings["3-1"] = Building("industrial", "Harbor");
            var b = Facts();
            b.AllBuildings["3-1"] = Building("industrial", "Harbor");
            b.AllBuildings["4-1"] = Building("commercial", "Pine Quarter");

            JToken churn = Diff(a, b)["building_churn"];

            churn.Value<int>("total_demolished").Should().Be(2);
            churn.Value<int>("total_constructed").Should().Be(1);
            churn["demolitions_by_district"]["Pine Quarter"].Value<int>("residential").Should().Be(2);
            churn["constructions_by_district"]["Pine Quarter"].Value<int>("commercial").Should().Be(1);
            ((JObject)churn["demolitions_by_district"]).Property("Harbor").Should().BeNull();
        }

        [Fact]
        public void buildings_outside_any_district_are_binned_as_unassigned()
        {
            var b = Facts();
            b.AllBuildings["9-1"] = Building("other");

            JToken churn = Diff(Facts(), b)["building_churn"];

            churn["constructions_by_district"]["_unassigned"].Value<int>("other").Should().Be(1);
        }

        [Fact]
        public void an_id_that_persists_is_not_churn_even_if_its_type_changed()
        {
            var a = Facts();
            a.AllBuildings["1-1"] = Building("residential", "Pine Quarter");
            var b = Facts();
            b.AllBuildings["1-1"] = Building("commercial", "Pine Quarter");

            JToken churn = Diff(a, b)["building_churn"];

            churn.Value<int>("total_demolished").Should().Be(0);
            churn.Value<int>("total_constructed").Should().Be(0);
        }

        [Fact]
        public void named_buildings_are_split_into_added_removed_and_renamed()
        {
            var a = Facts();
            a.NamedBuildings["1-1"] = Named("1-1", "Fire Station 1", "service", "Old Town");
            a.NamedBuildings["2-1"] = Named("2-1", "Elementary School", "service", "Pine Quarter");
            var b = Facts();
            b.NamedBuildings["2-1"] = Named("2-1", "Inger Brevik Elementary", "service", "Pine Quarter");
            b.NamedBuildings["3-1"] = Named("3-1", "Selkirk Power Transformer", "transformer");

            JToken named = Diff(a, b)["named_buildings"];

            JToken added = named["added"].Should().ContainSingle().Subject;
            added.Value<string>("id").Should().Be("3-1");
            added.Value<string>("name").Should().Be("Selkirk Power Transformer");
            added.Value<string>("type").Should().Be("transformer");
            added["district"].Type.Should().Be(JTokenType.Null);

            JToken removed = named["removed"].Should().ContainSingle().Subject;
            removed.Value<string>("name").Should().Be("Fire Station 1");
            removed.Value<string>("district").Should().Be("Old Town");

            JToken renamed = named["renamed"].Should().ContainSingle().Subject;
            renamed.Value<string>("id").Should().Be("2-1");
            renamed.Value<string>("from").Should().Be("Elementary School");
            renamed.Value<string>("to").Should().Be("Inger Brevik Elementary");
        }

        // ---- simple named entities ----

        [Fact]
        public void outside_connections_report_added_removed_and_renamed_entries()
        {
            var a = Facts();
            a.OutsideConnections["1-1"] = Ref("1-1", "Highway North");
            a.OutsideConnections["2-1"] = Ref("2-1", "Rail East");
            var b = Facts();
            b.OutsideConnections["2-1"] = Ref("2-1", "Coastal Line");
            b.OutsideConnections["3-1"] = Ref("3-1", "Harbor Lane");

            JToken oc = Diff(a, b)["outside_connections"];

            oc["added"].Should().ContainSingle().Which.Value<string>("name").Should().Be("Harbor Lane");
            oc["removed"].Should().ContainSingle().Which.Value<string>("name").Should().Be("Highway North");
            JToken changed = oc["changed"].Should().ContainSingle().Subject;
            changed.Value<string>("name").Should().Be("Coastal Line");
            changed["changes"]["name"].Value<string>("from").Should().Be("Rail East");
            changed["changes"]["name"].Value<string>("to").Should().Be("Coastal Line");
        }

        [Fact]
        public void water_sources_are_diffed_independently_of_outside_connections()
        {
            var a = Facts();
            a.OutsideConnections["1-1"] = Ref("1-1", "Highway North");
            var b = Facts();
            b.OutsideConnections["1-1"] = Ref("1-1", "Highway North");
            b.WaterSources["5-1"] = Ref("5-1", "Mill Creek");

            JObject diff = Diff(a, b);

            ((JArray)diff["outside_connections"]["added"]).Should().BeEmpty();
            diff["water_sources"]["added"].Should().ContainSingle().Which.Value<string>("id").Should().Be("5-1");
        }

        // ---- politics ----

        [Fact]
        public void politics_is_null_unless_elections_was_present_on_both_exports()
        {
            var with = Facts();
            with.Politics = Politics(stage: "voting");

            Diff(Facts(), with)["politics"].Type.Should().Be(JTokenType.Null);
            Diff(with, Facts())["politics"].Type.Should().Be(JTokenType.Null);
        }

        [Fact]
        public void politics_is_null_when_nothing_storyworthy_changed()
        {
            var a = Facts();
            a.Politics = Politics(stage: "campaign", mayor: "Ada Lindqvist");
            var b = Facts();
            b.Politics = Politics(stage: "campaign", mayor: "Ada Lindqvist");

            Diff(a, b)["politics"].Type.Should().Be(JTokenType.Null);
        }

        [Fact]
        public void a_stage_change_is_reported_on_its_own()
        {
            var a = Facts();
            a.Politics = Politics(stage: "campaign");
            var b = Facts();
            b.Politics = Politics(stage: "voting");

            JObject politics = (JObject)Diff(a, b)["politics"];

            politics.Properties().Select(p => p.Name).Should().Equal("stage");
            politics["stage"].Value<string>("from").Should().Be("campaign");
            politics["stage"].Value<string>("to").Should().Be("voting");
        }

        [Fact]
        public void a_new_mayor_reports_whether_the_incumbent_party_held()
        {
            var a = Facts();
            a.Politics = Politics(mayor: "Ada Lindqvist", mayorParty: 1);
            var sameParty = Facts();
            sameParty.Politics = Politics(mayor: "Tomas Reyes", mayorParty: 1);
            var otherParty = Facts();
            otherParty.Politics = Politics(mayor: "Tomas Reyes", mayorParty: 2);

            JToken held = Diff(a, sameParty)["politics"]["new_mayor"];
            held.Value<string>("name").Should().Be("Tomas Reyes");
            held.Value<string>("from").Should().Be("Ada Lindqvist");
            held.Value<bool>("incumbent_party_held").Should().BeTrue();

            Diff(a, otherParty)["politics"]["new_mayor"].Value<bool>("incumbent_party_held").Should().BeFalse();
        }

        [Fact]
        public void the_first_ever_mayor_is_not_an_incumbent_party_hold()
        {
            var a = Facts();
            a.Politics = Politics(mayor: null, mayorParty: 0);
            var b = Facts();
            b.Politics = Politics(mayor: "Ada Lindqvist", mayorParty: 0);

            Diff(a, b)["politics"]["new_mayor"].Value<bool>("incumbent_party_held").Should().BeFalse();
        }

        [Fact]
        public void a_mayor_name_going_blank_is_not_a_new_mayor()
        {
            var a = Facts();
            a.Politics = Politics(mayor: "Ada Lindqvist");
            var b = Facts();
            b.Politics = Politics(mayor: null);

            Diff(a, b)["politics"].Type.Should().Be(JTokenType.Null);
        }

        [Fact]
        public void a_winner_appearing_concludes_the_election()
        {
            var a = Facts();
            a.Politics = Politics(stage: "counting", winner: -1);
            var b = Facts();
            b.Politics = Politics(stage: "counting", year: 2026, month: 11, winner: 2, winnerName: "Tomas Reyes");

            JToken concluded = Diff(a, b)["politics"]["election_concluded"];

            concluded.Value<int>("winner_index").Should().Be(2);
            concluded.Value<string>("winner_name").Should().Be("Tomas Reyes");
            concluded.Value<string>("election").Should().Be("2026-11");
        }

        [Fact]
        public void the_election_year_advancing_concludes_the_previous_cycle()
        {
            var a = Facts();
            a.Politics = Politics(year: 2026, winner: -1);
            var b = Facts();
            b.Politics = Politics(year: 2030, month: 0, winner: -1);

            JToken concluded = Diff(a, b)["politics"]["election_concluded"];

            concluded["winner_index"].Type.Should().Be(JTokenType.Null);
            // A month of 0 is clamped to January rather than producing "2030-00".
            concluded.Value<string>("election").Should().Be("2030-01");
        }
    }
}
