using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    // The published version lives in two files that nothing else keeps in step.
    // Snapshots report the assembly's, players see the manifest's.
    public class VersionTests
    {
        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "CityStoryMod.csproj"))) return dir.FullName;
            throw new InvalidOperationException("CityStoryMod.csproj not found above the test assembly.");
        }

        static string ProjectProperty(string name) =>
            XDocument.Load(Path.Combine(RepoRoot(), "CityStoryMod.csproj")).Descendants(name).Single().Value;

        [Fact]
        public void the_assembly_carries_the_published_version()
        {
            string published = XDocument
                .Load(Path.Combine(RepoRoot(), "Properties", "PublishConfiguration.xml"))
                .Descendants("ModVersion").Single().Attribute("Value").Value;

            ProjectProperty("Version").Should().Be(published);
            ProjectProperty("FileVersion").Should().Be(published);
            ProjectProperty("AssemblyVersion").Should().Be(published + ".0");
        }
    }
}
