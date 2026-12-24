using System;
using System.Collections.Generic;
using System.IO;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    // The auto-start session stub. Works against a real temp city dir because
    // the behavior under test is which file ends up in sessions/.
    public class SessionStubTests : IDisposable
    {
        static readonly DateTime Today = new DateTime(2026, 7, 12);

        readonly string _cityDir;
        readonly List<string> _warnings = new List<string>();

        public SessionStubTests()
        {
            _cityDir = Path.Combine(Path.GetTempPath(), "csm-stub-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_cityDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_cityDir, recursive: true); } catch { }
        }

        // ---- helpers ----

        string SessionPath(string name) => Path.Combine(_cityDir, "sessions", name);

        void Session(string name, bool closed)
        {
            Directory.CreateDirectory(Path.Combine(_cityDir, "sessions"));
            string ended = closed ? "ended_real_date: 2026-07-01\n" : "";
            File.WriteAllText(SessionPath(name), "---\nsession: 1\nreal_date: 2026-07-01\n" + ended + "---\n\nbody\n");
        }

        string EnsureOpen() => SessionStub.EnsureOpen(_cityDir, Today, _warnings.Add);

        // ---- tests ----

        [Fact]
        public void writes_session_one_into_a_city_with_no_sessions()
        {
            EnsureOpen().Should().Be("S01-2026-07-12-open.md");

            File.ReadAllText(SessionPath("S01-2026-07-12-open.md")).Should().Be(
                "---\nsession: 1\nreal_date: 2026-07-12\nin_world_window: TBD\n---\n\n"
                + "(Session in progress — populated by /session-end.)\n");
        }

        [Fact]
        public void the_stub_it_writes_reads_back_as_an_open_session()
        {
            string name = EnsureOpen();

            TextUtils.FrontmatterHasEndedRealDate(File.ReadAllText(SessionPath(name))).Should().BeFalse();
        }

        [Fact]
        public void numbers_the_stub_after_the_highest_existing_session()
        {
            Session("S02-2026-06-01.md", closed: true);
            Session("S07-2026-06-20.md", closed: true);
            Session("S03-2026-06-05.md", closed: true);

            EnsureOpen().Should().Be("S08-2026-07-12-open.md");
        }

        [Fact]
        public void does_nothing_while_an_earlier_session_is_still_open()
        {
            Session("S01-2026-06-01.md", closed: true);
            Session("S02-2026-06-20-open.md", closed: false);

            EnsureOpen().Should().BeNull();

            Directory.GetFiles(Path.Combine(_cityDir, "sessions")).Should().HaveCount(2);
        }

        [Fact]
        public void calling_it_twice_does_not_stack_a_second_stub()
        {
            EnsureOpen().Should().NotBeNull();

            EnsureOpen().Should().BeNull();
        }

        [Fact]
        public void files_that_are_not_session_files_are_ignored()
        {
            Directory.CreateDirectory(Path.Combine(_cityDir, "sessions"));
            File.WriteAllText(SessionPath("README.md"), "no frontmatter here");
            File.WriteAllText(SessionPath("notes-S99.md"), "no frontmatter here");
            File.WriteAllText(SessionPath("Some-notes.md"), "no frontmatter here");

            EnsureOpen().Should().Be("S01-2026-07-12-open.md");
        }

        [Fact]
        public void an_older_session_that_was_never_closed_does_not_block_a_new_one()
        {
            Session("S05-2026-06-01-open.md", closed: false);
            Session("S07-2026-06-20.md", closed: true);

            EnsureOpen().Should().Be("S08-2026-07-12-open.md");
        }

        [Fact]
        public void it_agrees_with_the_open_session_pointer()
        {
            Session("S05-2026-06-01-open.md", closed: false);
            Session("S07-2026-06-20.md", closed: true);
            CityPointers.ResolveOpenSession(_cityDir).Should().BeNull();

            string stub = EnsureOpen();

            CityPointers.ResolveOpenSession(_cityDir).Should().Be("sessions/" + stub);
            EnsureOpen().Should().BeNull();
        }

        [Fact]
        public void a_session_that_cannot_be_read_is_reported_and_counts_as_closed()
        {
            Session("S07-2026-06-20-open.md", closed: false);

            using (new FileStream(SessionPath("S07-2026-06-20-open.md"), FileMode.Open, FileAccess.Read, FileShare.None))
                EnsureOpen().Should().Be("S08-2026-07-12-open.md");

            _warnings.Should().ContainSingle().Which.Should().Contain("S07-2026-06-20-open.md");
        }

        [Fact]
        public void the_date_ignores_the_calendar_of_the_current_culture()
        {
            using (new CultureScope("th-TH"))
                EnsureOpen().Should().Be("S01-2026-07-12-open.md");

            File.ReadAllText(SessionPath("S01-2026-07-12-open.md")).Should().Contain("real_date: 2026-07-12\n");
        }
    }

    public class CityRenameTests : IDisposable
    {
        readonly string _root;

        public CityRenameTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "csm-rename-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        // ---- helpers ----

        string Dir(string slug) => Path.Combine(_root, slug);

        string ExistingCity(string slug, string marker = "canon")
        {
            Directory.CreateDirectory(Path.Combine(Dir(slug), "canon"));
            File.WriteAllText(Path.Combine(Dir(slug), "canon", "city.md"), marker);
            return Dir(slug);
        }

        // ---- tests ----

        [Fact]
        public void a_mid_session_rename_moves_the_folder_and_its_contents()
        {
            string previous = ExistingCity("harrow");

            CityRenameResult result = CityRename.MigrateIfRenamed(previous, Dir("new-harrow"), "New Harrow");

            result.Outcome.Should().Be(CityRenameOutcome.Migrated);
            Directory.Exists(previous).Should().BeFalse();
            File.ReadAllText(Path.Combine(Dir("new-harrow"), "canon", "city.md")).Should().Be("canon");
        }

        [Fact]
        public void an_existing_target_is_never_overwritten()
        {
            string previous = ExistingCity("harrow", "harrow canon");
            ExistingCity("oxford", "oxford canon");

            CityRenameResult result = CityRename.MigrateIfRenamed(previous, Dir("oxford"), "Oxford");

            result.Outcome.Should().Be(CityRenameOutcome.TargetExists);
            File.ReadAllText(Path.Combine(previous, "canon", "city.md")).Should().Be("harrow canon");
            File.ReadAllText(Path.Combine(Dir("oxford"), "canon", "city.md")).Should().Be("oxford canon");
        }

        [Fact]
        public void the_same_folder_is_not_a_rename_even_if_the_casing_differs()
        {
            string previous = ExistingCity("harrow");

            CityRename.MigrateIfRenamed(previous, previous.ToUpperInvariant(), "Harrow")
                .Outcome.Should().Be(CityRenameOutcome.NotARename);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void the_first_export_of_a_run_has_nothing_to_migrate(string previousDir)
        {
            CityRename.MigrateIfRenamed(previousDir, Dir("harrow"), "Harrow")
                .Outcome.Should().Be(CityRenameOutcome.NotARename);
        }

        [Fact]
        public void a_previous_folder_that_is_gone_is_not_migrated()
        {
            CityRename.MigrateIfRenamed(Dir("vanished"), Dir("harrow"), "Harrow")
                .Outcome.Should().Be(CityRenameOutcome.NotARename);

            Directory.Exists(Dir("harrow")).Should().BeFalse();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void a_blank_city_name_is_a_placeholder_not_a_rename(string cityName)
        {
            string previous = ExistingCity("harrow");

            CityRename.MigrateIfRenamed(previous, Dir("_unnamed"), cityName)
                .Outcome.Should().Be(CityRenameOutcome.NotARename);

            Directory.Exists(previous).Should().BeTrue();
        }
    }

    // Which save is loaded, and which folder it may touch. A mistake here moves
    // or overwrites another city's story.
    public class LoadedCityTests : IDisposable
    {
        readonly string _root;
        readonly LoadedCity _city = new LoadedCity();

        public LoadedCityTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "csm-loaded-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        // ---- helpers ----

        string Dir(string slug) => Path.Combine(_root, slug);

        // What an export does with the folder, up to writing the snapshot.
        CityRenameOutcome Export(string slug, string cityName, bool fails = false)
        {
            CityRenameOutcome outcome = _city.FollowRename(Dir(slug), cityName).Outcome;
            if (fails) return outcome;
            Directory.CreateDirectory(Dir(slug));
            _city.Exported(Dir(slug));
            return outcome;
        }

        void LoadSave()
        {
            _city.LoadStarted();
            _city.LoadFinished();
            _city.Tick(ready: true).Should().Be(CityTick.JustLoaded);
        }

        // ---- the save-load edge ----

        [Fact]
        public void a_city_is_just_loaded_on_its_first_tick_only()
        {
            _city.Tick(ready: false).Should().Be(CityTick.NoCity);
            _city.Tick(ready: true).Should().Be(CityTick.JustLoaded);
            _city.Tick(ready: true).Should().Be(CityTick.Running);
        }

        [Fact]
        public void coming_back_from_the_main_menu_is_a_load()
        {
            LoadSave();
            _city.Tick(ready: false);

            _city.Tick(ready: true).Should().Be(CityTick.JustLoaded);
        }

        [Fact]
        public void loading_a_save_from_inside_a_game_is_a_load_although_a_city_is_always_ready()
        {
            LoadSave();
            _city.Tick(ready: true).Should().Be(CityTick.Running);

            _city.LoadStarted();
            // Still the old city's world, but already the new city's name.
            _city.Tick(ready: true).Should().Be(CityTick.NoCity);
            _city.LoadFinished();

            _city.Tick(ready: true).Should().Be(CityTick.JustLoaded);
            _city.Tick(ready: true).Should().Be(CityTick.Running);
        }

        [Fact]
        public void a_load_that_starts_and_finishes_between_two_ticks_is_noticed()
        {
            LoadSave();
            _city.LoadStarted();
            _city.LoadFinished();

            _city.Tick(ready: true).Should().Be(CityTick.JustLoaded);
        }

        // ---- the folder ----

        [Fact]
        public void the_folder_is_unknown_until_an_export_of_this_load_succeeds()
        {
            LoadSave();
            Export("harrow", "Harrow");
            _city.Dir.Should().Be(Dir("harrow"));

            LoadSave();
            _city.Dir.Should().BeNull();

            Export("oxford", "Oxford", fails: true);
            _city.Dir.Should().BeNull();

            Export("oxford", "Oxford");
            _city.Dir.Should().Be(Dir("oxford"));
        }

        [Fact]
        public void a_failed_first_export_does_not_make_the_next_one_a_rename_of_the_previous_city()
        {
            LoadSave();
            Export("harrow", "Harrow");
            LoadSave();
            Export("oxford", "Oxford", fails: true);
            Export("oxford", "Oxford", fails: true);

            Export("oxford", "Oxford").Should().Be(CityRenameOutcome.NotARename);

            Directory.Exists(Dir("harrow")).Should().BeTrue();
        }

        [Fact]
        public void a_rename_between_two_exports_of_one_load_moves_the_folder()
        {
            LoadSave();
            Export("harrow", "Harrow");

            Export("new-harrow", "New Harrow").Should().Be(CityRenameOutcome.Migrated);

            Directory.Exists(Dir("harrow")).Should().BeFalse();
            _city.Dir.Should().Be(Dir("new-harrow"));
        }

        [Fact]
        public void the_folder_follows_a_rename_even_if_the_export_then_fails()
        {
            LoadSave();
            Export("harrow", "Harrow");

            Export("new-harrow", "New Harrow", fails: true).Should().Be(CityRenameOutcome.Migrated);

            _city.Dir.Should().Be(Dir("new-harrow"));
        }

        [Fact]
        public void the_folder_stays_known_in_the_main_menu()
        {
            LoadSave();
            Export("harrow", "Harrow");

            _city.LoadStarted();
            _city.LoadFinished();
            _city.Tick(ready: false);

            _city.Dir.Should().Be(Dir("harrow"));
        }
    }
}
