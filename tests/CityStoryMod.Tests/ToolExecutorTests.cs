using System;
using System.IO;
using System.Linq;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    // The write-side tools the API agent uses on a city dir. Each test works
    // against a real temp directory because the behavior under test is what
    // ends up on disk.
    public class ToolExecutorTests : IDisposable
    {
        readonly string _cityDir;
        readonly ToolExecutor _tools;

        public ToolExecutorTests()
        {
            _cityDir = Path.Combine(Path.GetTempPath(), "csm-tools-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_cityDir);
            _tools = new ToolExecutor(_cityDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_cityDir, recursive: true); } catch { }
        }

        // ---- helpers ----

        string Full(string rel) => Path.Combine(_cityDir, rel.Replace('/', Path.DirectorySeparatorChar));

        void Seed(string rel, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(rel)));
            File.WriteAllText(Full(rel), content);
        }

        string Read(string rel) => File.ReadAllText(Full(rel));

        string Edit(string rel, string oldText, string newText) =>
            _tools.Execute("edit_file", new JObject { ["path"] = rel, ["old_string"] = oldText, ["new_string"] = newText });

        // ---- edit_file ----

        [Fact]
        public void edit_file_replaces_the_one_matching_passage()
        {
            Seed("canon/city.md", "# Harrow\n\nPopulation: 1200\nFounded: 1911\n");

            Edit("canon/city.md", "Population: 1200", "Population: 4800");

            Read("canon/city.md").Should().Be("# Harrow\n\nPopulation: 4800\nFounded: 1911\n");
            _tools.FilesWritten.Should().Be(1);
        }

        [Fact]
        public void edit_file_with_empty_new_string_deletes_the_passage()
        {
            Seed("notes.md", "keep\ndrop\nkeep too\n");

            Edit("notes.md", "drop\n", "");

            Read("notes.md").Should().Be("keep\nkeep too\n");
        }

        [Fact]
        public void edit_file_rejects_text_that_is_not_in_the_file()
        {
            Seed("notes.md", "alpha\n");

            Action act = () => Edit("notes.md", "beta", "gamma");

            act.Should().Throw<Exception>().WithMessage("*not found*");
            Read("notes.md").Should().Be("alpha\n");
            _tools.FilesWritten.Should().Be(0);
        }

        [Fact]
        public void edit_file_rejects_an_ambiguous_match_and_leaves_the_file_alone()
        {
            Seed("notes.md", "status: open\n\nstatus: open\n");

            Action act = () => Edit("notes.md", "status: open", "status: closed");

            act.Should().Throw<Exception>().WithMessage("*more than one*");
            Read("notes.md").Should().Be("status: open\n\nstatus: open\n");
        }

        [Fact]
        public void edit_file_matches_lf_input_against_a_crlf_file_and_keeps_crlf()
        {
            Seed("canon/era.md", "line one\r\nline two\r\nline three\r\n");

            Edit("canon/era.md", "line one\nline two", "first\nsecond");

            Read("canon/era.md").Should().Be("first\r\nsecond\r\nline three\r\n");
        }

        [Fact]
        public void edit_file_rejects_a_missing_file()
        {
            Action act = () => Edit("nope.md", "a", "b");

            act.Should().Throw<Exception>().WithMessage("*File not found*");
        }

        [Fact]
        public void edit_file_rejects_empty_and_no_op_edits()
        {
            Seed("notes.md", "alpha\n");

            ((Action)(() => Edit("notes.md", "", "x"))).Should().Throw<Exception>().WithMessage("*empty*");
            ((Action)(() => Edit("notes.md", "alpha", "alpha"))).Should().Throw<Exception>().WithMessage("*identical*");
        }

        [Fact]
        public void edit_file_cannot_reach_outside_the_city_dir()
        {
            Action act = () => Edit("../outside.md", "a", "b");

            act.Should().Throw<Exception>();
        }

        // ---- append_file ----

        [Fact]
        public void append_file_adds_to_the_end_of_an_existing_file()
        {
            Seed("sessions/log.md", "first\n");

            _tools.Execute("append_file", new JObject { ["path"] = "sessions/log.md", ["content"] = "second\n" });

            Read("sessions/log.md").Should().Be("first\nsecond\n");
            _tools.FilesWritten.Should().Be(1);
        }

        [Fact]
        public void append_file_creates_the_file_and_its_directories()
        {
            _tools.Execute("append_file", new JObject { ["path"] = "stories/new/part.md", ["content"] = "opening" });

            Read("stories/new/part.md").Should().Be("opening");
        }

        [Fact]
        public void write_then_append_builds_one_file_in_parts()
        {
            _tools.Execute("write_file", new JObject { ["path"] = "stories/long.md", ["content"] = "part one\n" });
            _tools.Execute("append_file", new JObject { ["path"] = "stories/long.md", ["content"] = "part two\n" });

            Read("stories/long.md").Should().Be("part one\npart two\n");
        }

        // ---- missing arguments ----

        [Fact]
        public void write_file_without_content_fails_instead_of_saving_an_empty_file()
        {
            Seed("canon/city.md", "existing canon\n");

            Action act = () => _tools.Execute("write_file", new JObject { ["path"] = "canon/city.md" });

            act.Should().Throw<Exception>().WithMessage("*content*");
            Read("canon/city.md").Should().Be("existing canon\n");
        }

        [Fact]
        public void write_file_accepts_an_explicitly_empty_string()
        {
            _tools.Execute("write_file", new JObject { ["path"] = "empty.md", ["content"] = "" });

            Read("empty.md").Should().BeEmpty();
        }

        // ---- path guard ----

        string Run(string tool, string key, string value) =>
            _tools.Execute(tool, new JObject { [key] = value, ["content"] = "x" });

        [Theory]
        [InlineData("wait..md")]
        [InlineData("stories/and then...there.md")]
        [InlineData("/canon/city.md")]
        [InlineData("./canon/city.md")]
        public void names_that_stay_inside_are_accepted(string path)
        {
            Run("write_file", "path", path).Should().StartWith("Wrote");
        }

        [Theory]
        // traversal, either separator
        [InlineData("..")]
        [InlineData("../outside.md")]
        [InlineData("canon\\..\\..\\outside.md")]
        [InlineData("/../outside.md")]
        // trailing dots and spaces, which Windows strips
        [InlineData(".. /outside.md")]
        [InlineData("canon/.../outside.md")]
        [InlineData("canon/.. ./outside.md")]
        [InlineData("canon./city.md")]
        [InlineData("canon/city.md ")]
        // drive-absolute and drive-relative
        [InlineData("C:\\Windows\\win.ini")]
        [InlineData("C:outside.md")]
        [InlineData("/C:outside.md")]
        // alternate data streams
        [InlineData("canon/city.md:hidden")]
        [InlineData("canon::$INDEX_ALLOCATION/city.md")]
        // UNC and device paths
        [InlineData("\\\\server\\share\\a.md")]
        [InlineData("//server/share/a.md")]
        [InlineData("\\\\?\\C:\\a.md")]
        [InlineData("\\\\.\\pipe\\a")]
        [InlineData("NUL")]
        [InlineData("canon/con.md")]
        [InlineData("COM1 .txt")]
        // characters no file name can hold
        [InlineData("canon/a*.md")]
        [InlineData("canon/a\0.md")]
        public void unsafe_paths_are_rejected_with_a_tool_error(string path)
        {
            System.Exception error = Record.Exception(() => Run("write_file", "path", path));

            // A bare Exception is the guard's own; .NET's are subclasses.
            error.Should().NotBeNull();
            error.GetType().Should().Be(typeof(System.Exception));
            _tools.FilesWritten.Should().Be(0);
        }

        [Fact]
        public void a_sibling_folder_sharing_the_prefix_is_outside()
        {
            ToolExecutor.IsInside(_cityDir, _cityDir).Should().BeTrue();
            ToolExecutor.IsInside(_cityDir, Path.Combine(_cityDir, "a.md")).Should().BeTrue();
            ToolExecutor.IsInside(_cityDir, _cityDir + "-old" + Path.DirectorySeparatorChar + "a.md").Should().BeFalse();

            string sibling = "../" + Path.GetFileName(_cityDir) + "-old/a.md";
            ((Action)(() => Run("write_file", "path", sibling))).Should().Throw<Exception>().WithMessage("*'..'*");
        }

        // ---- glob ----

        [Theory]
        [InlineData("canon/*.md")]
        [InlineData("/canon/*.md")]
        [InlineData("canon\\*.md")]
        [InlineData("canon/**/*.md")]
        [InlineData("**/*.md")]
        public void glob_finds_files(string pattern)
        {
            Seed("canon/city.md", "x");

            Run("glob", "pattern", pattern).Trim().Should().Be("canon/city.md");
        }

        [Fact]
        public void glob_of_a_missing_directory_has_no_matches()
        {
            Run("glob", "pattern", "nope/*.md").Should().Be("(no matches)");
        }

        [Theory]
        [InlineData("../*")]
        [InlineData("canon/../../*")]
        [InlineData(".**/./*")]
        [InlineData("..")]
        [InlineData("C:/*")]
        [InlineData("C:*")]
        [InlineData("//server/share/*")]
        [InlineData("canon/*/a.md")]
        [InlineData("canon/")]
        [InlineData("a|b")]
        [InlineData("")]
        public void glob_rejects_bad_patterns_with_a_tool_error(string pattern)
        {
            System.Exception error = Record.Exception(() => Run("glob", "pattern", pattern));

            error.Should().NotBeNull();
            error.GetType().Should().Be(typeof(System.Exception));
        }

        [Fact]
        public void glob_without_a_pattern_names_the_missing_argument()
        {
            ((Action)(() => _tools.Execute("glob", new JObject()))).Should().Throw<Exception>().WithMessage("*'pattern'*");
        }

        // ---- schema / executor agreement ----

        [Fact]
        public void every_advertised_tool_is_implemented()
        {
            foreach (string name in ToolSchemas.Default.Select(t => t.Name))
            {
                // Empty input makes each tool fail on its arguments; the only
                // failure that matters here is the executor not knowing the name.
                try { _tools.Execute(name, new JObject()); }
                catch (Exception ex) { ex.Message.Should().NotContain("Unknown tool", $"'{name}' is in ToolSchemas.Default"); }
            }
        }
    }
}
