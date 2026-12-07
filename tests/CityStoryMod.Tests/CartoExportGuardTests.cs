using System;
using System.IO;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class CartoExportGuardTests : IDisposable
    {
        static readonly DateTime GamePatched = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        static readonly DateTime BeforePatch = GamePatched.AddDays(-50);
        static readonly DateTime AfterPatch = GamePatched.AddDays(1);

        readonly string _dir;
        readonly string _stateFile;

        public CartoExportGuardTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "csm-carto-guard-" + Guid.NewGuid().ToString("N"));
            _stateFile = Path.Combine(_dir, "carto-guard.json");
        }

        public void Dispose()
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }

        CartoExportGuard Guard(DateTime cartoWritten, string version = "1.0.18.0", DateTime? gameWritten = null) =>
            new CartoExportGuard(_stateFile, version, cartoWritten, gameWritten ?? GamePatched);

        [Fact]
        public void a_carto_written_after_the_game_is_allowed()
        {
            Guard(AfterPatch).CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);
        }

        [Fact]
        public void a_carto_older_than_the_game_is_held_back()
        {
            Guard(BeforePatch).CheckAutomatic().Should().Be(CartoGuardVerdict.PredatesGame);
        }

        [Fact]
        public void an_export_that_returned_clears_an_older_carto_for_that_pairing()
        {
            CartoExportGuard guard = Guard(BeforePatch);
            guard.MarkStarted();
            guard.MarkReturned();

            Guard(BeforePatch).CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);
        }

        [Fact]
        public void an_export_that_never_returned_blocks_the_same_pairing()
        {
            Guard(AfterPatch).MarkStarted();

            Guard(AfterPatch).CheckAutomatic().Should().Be(CartoGuardVerdict.CrashedLastTime);
        }

        [Fact]
        public void a_crash_marker_does_not_outlive_a_carto_rebuild()
        {
            Guard(BeforePatch).MarkStarted();

            Guard(AfterPatch).CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);
        }

        [Fact]
        public void a_crash_marker_does_not_outlive_a_carto_version_change()
        {
            Guard(AfterPatch, "1.0.18.0").MarkStarted();

            Guard(AfterPatch, "1.0.19.0").CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);
        }

        [Fact]
        public void a_game_update_puts_a_previously_cleared_carto_back_under_suspicion()
        {
            CartoExportGuard guard = Guard(BeforePatch);
            guard.MarkStarted();
            guard.MarkReturned();

            Guard(BeforePatch, gameWritten: GamePatched.AddDays(30)).CheckAutomatic()
                .Should().Be(CartoGuardVerdict.PredatesGame);
        }

        [Fact]
        public void unknown_file_times_skip_the_age_check_but_not_the_crash_marker()
        {
            CartoExportGuard guard = Guard(default(DateTime));
            guard.CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);

            guard.MarkStarted();

            Guard(default(DateTime)).CheckAutomatic().Should().Be(CartoGuardVerdict.CrashedLastTime);
        }

        [Fact]
        public void a_corrupt_marker_is_treated_as_no_marker()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(_stateFile, "{ not json");

            Guard(AfterPatch).CheckAutomatic().Should().Be(CartoGuardVerdict.Allow);
        }

        [Fact]
        public void write_time_is_default_for_a_missing_or_empty_path()
        {
            CartoExportGuard.WriteTimeUtc(null).Should().Be(default(DateTime));
            CartoExportGuard.WriteTimeUtc(Path.Combine(_dir, "nope.dll")).Should().Be(default(DateTime));
        }
    }
}
