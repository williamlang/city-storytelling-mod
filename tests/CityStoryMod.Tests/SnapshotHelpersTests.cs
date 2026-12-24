using System;
using System.Collections.Generic;
using System.IO;
using CityStoryMod.Snapshot;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class IngameCalendarTests
    {
        [Fact]
        public void the_start_of_the_year_is_january_first()
        {
            IngameCalendar.ToDate(2026, 0f, 0f).Should().Be(new DateTime(2026, 1, 1));
        }

        [Fact]
        public void the_year_fraction_maps_onto_a_real_calendar()
        {
            // Halfway through a 365-day year is day offset 182: July 2.
            IngameCalendar.ToDate(2026, 0.5f, 0f).Should().Be(new DateTime(2026, 7, 2));
        }

        [Fact]
        public void leap_years_use_366_days()
        {
            // Offset (int)(0.5 * 366) = 183 from Jan 1, with February having 29 days.
            IngameCalendar.ToDate(2028, 0.5f, 0f).Should().Be(new DateTime(2028, 7, 2));
            IngameCalendar.ToDate(2028, 0.999999f, 0f).Should().Be(new DateTime(2028, 12, 31));
        }

        [Fact]
        public void the_end_of_the_year_stays_in_december()
        {
            IngameCalendar.ToDate(2026, 1f, 0f).Should().Be(new DateTime(2026, 12, 31));
            IngameCalendar.ToDate(2026, 7f, 0f).Should().Be(new DateTime(2026, 12, 31));
        }

        [Fact]
        public void a_negative_year_fraction_clamps_to_january_first()
        {
            IngameCalendar.ToDate(2026, -0.3f, 0f).Should().Be(new DateTime(2026, 1, 1));
        }

        [Fact]
        public void normalized_time_is_the_time_of_day()
        {
            IngameCalendar.ToDate(2026, 0f, 0.5f).Should().Be(new DateTime(2026, 1, 1, 12, 0, 0));
            IngameCalendar.ToDate(2026, 0f, 0.25f).Should().Be(new DateTime(2026, 1, 1, 6, 0, 0));
        }

        [Fact]
        public void a_time_past_one_wraps_instead_of_spilling_into_the_next_day()
        {
            IngameCalendar.ToDate(2026, 0f, 1.25f).Should().Be(new DateTime(2026, 1, 1, 6, 0, 0));
        }

        [Theory]
        [InlineData(-1e-9f)]
        [InlineData(0.99999994f)]
        public void a_time_just_short_of_midnight_stays_on_its_day(float normalizedTime)
        {
            // -1e-9 wraps to 0.999999999, which a float rounds to exactly 1.
            IngameCalendar.ToDate(2026, 0f, normalizedTime).Date.Should().Be(new DateTime(2026, 1, 1));
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(-50, 1)]
        [InlineData(20000, 9999)]
        public void the_year_is_clamped_to_what_datetime_can_hold(int year, int expected)
        {
            IngameCalendar.ToDate(year, 0f, 0f).Year.Should().Be(expected);
        }
    }

    public class SnapshotLabelsTests
    {
        [Theory]
        [InlineData(0, "elementary")]
        [InlineData(1, "elementary")]
        [InlineData(2, "secondary")]
        [InlineData(3, "higher_education")]
        [InlineData(4, "higher_education")]
        [InlineData(5, "higher_education")]
        public void school_tier(int level, string expected)
        {
            SnapshotLabels.SchoolTier(level).Should().Be(expected);
        }

        [Theory]
        [InlineData(0, "uneducated")]
        [InlineData(1, "poorly_educated")]
        [InlineData(2, "educated")]
        [InlineData(3, "well_educated")]
        [InlineData(4, "highly_educated")]
        [InlineData(9, "uneducated")]
        public void citizen_education(int level, string expected)
        {
            SnapshotLabels.CitizenEducation(level).Should().Be(expected);
        }

        [Theory]
        [InlineData("ElectricityTransformer01", "power")]
        [InlineData("SolarPowerStation01", "power")]
        [InlineData("WaterPumpingStation01", "water")]
        [InlineData("SewageOutlet01", "water")]
        [InlineData("Crematorium01", "deathcare")]
        [InlineData("BusDepot01", "transit")]
        [InlineData("InternationalAirport01", "transit")]
        [InlineData("CityHall01", "administration")]
        [InlineData("WelfareOffice01", "welfare")]
        [InlineData("TelecomTower01", "telecom")]
        [InlineData("Prison01", "prison")]
        [InlineData("PostOffice01", "postal")]
        [InlineData("SignatureBuilding07", "landmark")]
        [InlineData("RadioMast01", "other")]
        [InlineData("", "other")]
        [InlineData(null, "other")]
        public void civic_category_from_prefab_name(string prefabName, string expected)
        {
            SnapshotLabels.CivicCategoryFromPrefabName(prefabName).Should().Be(expected);
        }

        // Asset names from the game and its content packs, plus the ways custom
        // assets write the same words.
        [Theory]
        [InlineData("WindTurbine01", "power")]
        [InlineData("Hydroelectric_Power_Plant_01 Dam", "power")]
        [InlineData("EmergencyBatteryStation01", "power")]
        [InlineData("ElectricalSubstation01", "power")]
        [InlineData("powerplant_02", "power")]
        [InlineData("SpareBatteries", "power")]
        [InlineData("WastewaterTreatmentPlant01", "water")]
        [InlineData("WasteWaterTreatmentPlant", "water")]
        [InlineData("GroundwaterPumpingStation01", "water")]
        [InlineData("USNE_WaterTower01", "water")]
        [InlineData("Cemetery02", "deathcare")]
        [InlineData("ServiceBuildingHeliport", "transit")]
        [InlineData("CargoTrainTerminal01", "transit")]
        [InlineData("CCP5_TrainStation", "transit")]
        [InlineData("Pack7-SubwayStation01", "transit")]
        [InlineData("CargoHarbor01", "transit")]
        [InlineData("TaxiDepot01", "transit")]
        [InlineData("BridgesAndPorts", "transit")]
        [InlineData("TransportationHub", "transit")]
        [InlineData("USBusDepot", "transit")]
        [InlineData("BUSStation", "transit")]
        [InlineData("busstation01", "transit")]
        [InlineData("RS_CityHall01", "administration")]
        [InlineData("Cityhall", "administration")]
        [InlineData("AdministrationBuilding01", "administration")]
        [InlineData("LargeEmergencyShelter01", "welfare")]
        [InlineData("RS_TelecomBuilding01", "telecom")]
        [InlineData("CellTower01", "telecom")]
        [InlineData("PoliceHeadquarters01 Extra Jails", "prison")]
        [InlineData("PostSortingFacility01", "postal")]
        [InlineData("Pack10-PostOffice01", "postal")]
        public void civic_category_recognises_real_names(string prefabName, string expected)
        {
            SnapshotLabels.CivicCategoryFromPrefabName(prefabName).Should().Be(expected);
        }

        [Theory]
        [InlineData("HighSchool01 Sports Field")]
        [InlineData("Pier01PillarSupport01")]
        [InlineData("Carport01")]
        [InlineData("BusinessCenter01")]
        [InlineData("FlowerBushCity01")]
        [InlineData("FireStation01 Training Facilities")]
        [InlineData("WineCellar01")]
        [InlineData("ParkSignpost01")]
        [InlineData("PosterLarge01")]
        [InlineData("Tiled Transition")]
        public void civic_category_ignores_keywords_inside_other_words(string prefabName)
        {
            SnapshotLabels.CivicCategoryFromPrefabName(prefabName).Should().Be("other");
        }

        [Fact]
        public void civic_category_takes_the_first_matching_group()
        {
            // Contains both "water" and "power"; power is checked first.
            SnapshotLabels.CivicCategoryFromPrefabName("HydroPowerWaterDam01").Should().Be("power");
        }
    }

    public class SnapshotRetentionTests : IDisposable
    {
        static readonly DateTime Now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

        readonly string _dir;
        readonly List<string> _warnings = new List<string>();

        public SnapshotRetentionTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "csm-retention-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { }
        }

        // ---- helpers ----

        string Snapshot(double daysOld)
        {
            long ts = new DateTimeOffset(Now.AddDays(-daysOld)).ToUnixTimeSeconds();
            return Touch($"snapshot-{ts}.json");
        }

        string Touch(string name, DateTime? lastWriteUtc = null)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, "{}");
            if (lastWriteUtc.HasValue) File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
            return path;
        }

        int Prune(int days = 7) => SnapshotRetention.Prune(_dir, days, Now, _warnings.Add);

        // ---- tests ----

        [Fact]
        public void deletes_snapshots_older_than_the_window_and_keeps_the_rest()
        {
            string old = Snapshot(daysOld: 8);
            string older = Snapshot(daysOld: 40);
            string recent = Snapshot(daysOld: 6.9);
            string fresh = Snapshot(daysOld: 0);

            Prune().Should().Be(2);

            File.Exists(old).Should().BeFalse();
            File.Exists(older).Should().BeFalse();
            File.Exists(recent).Should().BeTrue();
            File.Exists(fresh).Should().BeTrue();
            _warnings.Should().BeEmpty();
        }

        [Fact]
        public void age_comes_from_the_filename_not_the_file_time()
        {
            // An old capture whose file was touched just now (copied, synced)
            // is still old.
            string path = Snapshot(daysOld: 30);
            File.SetLastWriteTimeUtc(path, Now);

            Prune().Should().Be(1);

            File.Exists(path).Should().BeFalse();
        }

        [Fact]
        public void an_unparseable_name_falls_back_to_the_last_write_time()
        {
            string oldByTime = Touch("snapshot-latest.json", Now.AddDays(-30));
            string newByTime = Touch("snapshot-backup.json", Now.AddDays(-1));

            Prune().Should().Be(1);

            File.Exists(oldByTime).Should().BeFalse();
            File.Exists(newByTime).Should().BeTrue();
        }

        [Fact]
        public void only_snapshot_files_are_touched()
        {
            string clock = Touch("clock.json", Now.AddDays(-90));
            string notes = Touch("notes.md", Now.AddDays(-90));

            Prune().Should().Be(0);

            File.Exists(clock).Should().BeTrue();
            File.Exists(notes).Should().BeTrue();
        }

        [Fact]
        public void the_window_is_configurable()
        {
            string path = Snapshot(daysOld: 3);

            Prune(days: 7).Should().Be(0);
            Prune(days: 2).Should().Be(1);

            File.Exists(path).Should().BeFalse();
        }

        [Fact]
        public void a_missing_directory_is_reported_not_thrown()
        {
            int deleted = SnapshotRetention.Prune(Path.Combine(_dir, "nope"), 7, Now, _warnings.Add);

            deleted.Should().Be(0);
            _warnings.Should().ContainSingle().Which.Should().Contain("could not list");
        }
    }
}
