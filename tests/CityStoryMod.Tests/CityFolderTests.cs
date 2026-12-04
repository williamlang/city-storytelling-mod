using System;
using System.Collections.Generic;
using System.IO;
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

            EnsureOpen().Should().Be("S01-2026-07-12-open.md");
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

            CityRenameResult result = CityRename.MigrateIfRenamed(previous, Dir("new-harrow"), "New Harrow", isSaveLoadEdge: false);

            result.Outcome.Should().Be(CityRenameOutcome.Migrated);
            Directory.Exists(previous).Should().BeFalse();
            File.ReadAllText(Path.Combine(Dir("new-harrow"), "canon", "city.md")).Should().Be("canon");
        }

        [Fact]
        public void an_existing_target_is_never_overwritten()
        {
            string previous = ExistingCity("harrow", "harrow canon");
            ExistingCity("oxford", "oxford canon");

            CityRenameResult result = CityRename.MigrateIfRenamed(previous, Dir("oxford"), "Oxford", isSaveLoadEdge: false);

            result.Outcome.Should().Be(CityRenameOutcome.TargetExists);
            File.ReadAllText(Path.Combine(previous, "canon", "city.md")).Should().Be("harrow canon");
            File.ReadAllText(Path.Combine(Dir("oxford"), "canon", "city.md")).Should().Be("oxford canon");
        }

        [Fact]
        public void a_different_city_on_a_save_load_edge_is_a_different_save_not_a_rename()
        {
            string previous = ExistingCity("harrow");

            CityRenameResult result = CityRename.MigrateIfRenamed(previous, Dir("oxford"), "Oxford", isSaveLoadEdge: true);

            result.Outcome.Should().Be(CityRenameOutcome.NotARename);
            Directory.Exists(previous).Should().BeTrue();
            Directory.Exists(Dir("oxford")).Should().BeFalse();
        }

        [Fact]
        public void the_same_folder_is_not_a_rename_even_if_the_casing_differs()
        {
            string previous = ExistingCity("harrow");

            CityRename.MigrateIfRenamed(previous, previous.ToUpperInvariant(), "Harrow", isSaveLoadEdge: false)
                .Outcome.Should().Be(CityRenameOutcome.NotARename);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void the_first_export_of_a_run_has_nothing_to_migrate(string previousDir)
        {
            CityRename.MigrateIfRenamed(previousDir, Dir("harrow"), "Harrow", isSaveLoadEdge: false)
                .Outcome.Should().Be(CityRenameOutcome.NotARename);
        }

        [Fact]
        public void a_previous_folder_that_is_gone_is_not_migrated()
        {
            CityRename.MigrateIfRenamed(Dir("vanished"), Dir("harrow"), "Harrow", isSaveLoadEdge: false)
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

            CityRename.MigrateIfRenamed(previous, Dir("_unnamed"), cityName, isSaveLoadEdge: false)
                .Outcome.Should().Be(CityRenameOutcome.NotARename);

            Directory.Exists(previous).Should().BeTrue();
        }
    }
}
