using System;
using System.IO;
using System.Linq;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class OpenEventsTests : IDisposable
    {
        readonly string _cityDir = Path.Combine(Path.GetTempPath(), "csm-events-" + Guid.NewGuid().ToString("N"));

        public OpenEventsTests() => Directory.CreateDirectory(Path.Combine(_cityDir, "events"));

        public void Dispose()
        {
            try { Directory.Delete(_cityDir, recursive: true); } catch { }
        }

        void Event(string name, string frontmatter, string body = "") =>
            File.WriteAllText(Path.Combine(_cityDir, "events", name), "---\n" + frontmatter + "\n---\n" + body);

        [Fact]
        public void is_empty_without_a_city_or_an_events_folder()
        {
            OpenEvents.Scan(null).Should().BeEmpty();
            OpenEvents.Scan(Path.Combine(_cityDir, "nowhere")).Should().BeEmpty();
        }

        [Fact]
        public void returns_only_open_events_with_their_fields()
        {
            Event("a.md", "type: labor\ntitle: Dock strike\nstatus: open\ndate: 2026-03-01\nin_world_deadline: 2026-04-01");
            Event("b.md", "title: Done\nstatus: resolved");
            Event("c.md", "title: No status");
            File.WriteAllText(Path.Combine(_cityDir, "events", "d.md"), "status: open, but in the body\n");

            OpenEvent e = OpenEvents.Scan(_cityDir).Should().ContainSingle().Subject;
            e.Path.Should().Be("events/a.md");
            e.Title.Should().Be("Dock strike");
            e.Date.Should().Be("2026-03-01");
            e.Deadline.Should().Be("2026-04-01");
            e.Type.Should().Be("labor");
            e.IsElection.Should().BeFalse();
        }

        [Theory]
        [InlineData("status: \"open\"")]
        [InlineData("status: 'open'")]
        [InlineData("status: open   # open | resolved")]
        [InlineData("status: Open")]
        public void accepts_the_ways_a_model_writes_open(string line)
        {
            Event("a.md", line);
            OpenEvents.Scan(_cityDir).Should().ContainSingle();
        }

        [Fact]
        public void keeps_a_number_sign_in_a_title()
        {
            Event("a.md", "title: Route #9 closes\nstatus: open");
            OpenEvents.Scan(_cityDir).Single().Title.Should().Be("Route #9 closes");
        }

        [Fact]
        public void falls_back_to_the_filename_and_empty_strings()
        {
            Event("2026-03-dock-strike.md", "status: open");
            OpenEvent e = OpenEvents.Scan(_cityDir).Single();
            e.Title.Should().Be("2026-03-dock-strike");
            e.Date.Should().BeEmpty();
            e.Deadline.Should().BeEmpty();
        }

        [Fact]
        public void reads_frontmatter_longer_than_four_kilobytes()
        {
            Event("a.md", "summary: " + new string('x', 6000) + "\nstatus: open");
            OpenEvents.Scan(_cityDir).Should().ContainSingle();
        }

        [Fact]
        public void a_nested_key_does_not_shadow_the_top_level_one()
        {
            Event("a.md", "options:\n  - id: a\n    title: Pay up\n    status: rejected\ntitle: Dock strike\nstatus: open");
            OpenEvents.Scan(_cityDir).Single().Title.Should().Be("Dock strike");
        }

        [Fact]
        public void sorts_by_deadline_with_undated_events_last_and_ties_in_file_order()
        {
            Event("a.md", "status: open");
            Event("b.md", "status: open\nin_world_deadline: 2026-09-01");
            Event("c.md", "status: open\nin_world_deadline: 2026-04-01");
            Event("d.md", "status: open\nin_world_deadline: 2026-09-01");
            Event("e.md", "status: open");
            OpenEvents.Scan(_cityDir).Select(e => e.Path)
                .Should().Equal("events/c.md", "events/b.md", "events/d.md", "events/a.md", "events/e.md");
        }

        [Fact]
        public void marks_elections()
        {
            Event("a.md", "type: election\nstatus: open");
            OpenEvents.Scan(_cityDir).Single().IsElection.Should().BeTrue();
        }
    }
}
