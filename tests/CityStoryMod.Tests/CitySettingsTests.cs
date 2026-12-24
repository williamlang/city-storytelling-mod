using System;
using System.Collections.Generic;
using System.IO;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    public class CitySettingsTests
    {
        [Theory]
        [InlineData(@"{""bootstrapped"":true}", true)]
        [InlineData(@"{""bootstrapped"":""true""}", true)]
        [InlineData(@"{""bootstrapped"":false}", false)]
        [InlineData(@"{""bootstrapped"":""false""}", false)]
        [InlineData(@"{""bootstrapped"":""yes""}", false)]
        [InlineData(@"{""bootstrapped"":1}", false)]
        [InlineData(@"{""bootstrapped"":null}", false)]
        [InlineData(@"{""bootstrapped"":{}}", false)]
        [InlineData(@"{""bootstrapped"":[true]}", false)]
        [InlineData(@"{}", false)]
        public void OnlyTrueCountsAsBootstrapped(string json, bool expected)
        {
            CitySettings.IsBootstrapped(JObject.Parse(json)).Should().Be(expected);
        }

        [Fact]
        public void NoSettingsIsNotBootstrapped()
        {
            CitySettings.IsBootstrapped(null).Should().BeFalse();
        }

        [Theory]
        [InlineData(@"{""k"":""shown""}", "shown")]
        [InlineData(@"{""k"":[""shown""]}", null)]
        [InlineData(@"{""k"":{}}", null)]
        [InlineData(@"{""k"":true}", null)]
        [InlineData(@"{""k"":null}", null)]
        [InlineData(@"{}", null)]
        public void GetStringReadsOnlyStrings(string json, string expected)
        {
            CitySettings.GetString(JObject.Parse(json), "k").Should().Be(expected);
        }

        [Fact]
        public void ReadReturnsNullAndWarnsOnlyForAnUnparseableFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "citysettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var warnings = new List<string>();
                CitySettings.Read(dir, warnings.Add).Should().BeNull();
                warnings.Should().BeEmpty();

                File.WriteAllText(Path.Combine(dir, "settings.json"), "[1]");
                CitySettings.Read(dir, warnings.Add).Should().BeNull();
                warnings.Should().HaveCount(1);

                File.WriteAllText(Path.Combine(dir, "settings.json"), @"{""bootstrapped"":true}");
                CitySettings.IsBootstrapped(CitySettings.Read(dir)).Should().BeTrue();
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void AnUnreadableFileIsNotOfferedForUpdate()
        {
            string dir = Path.Combine(Path.GetTempPath(), "citysettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                CitySettings.TryReadForUpdate(dir, out JObject missing, out _).Should().BeTrue();
                missing.Should().BeEmpty();

                File.WriteAllText(Path.Combine(dir, "settings.json"), @"{""bootstrapped"":true,");
                CitySettings.TryReadForUpdate(dir, out _, out string error).Should().BeFalse();
                error.Should().NotBeNullOrEmpty();

                File.WriteAllText(Path.Combine(dir, "settings.json"), @"{""mine"":1}");
                CitySettings.TryReadForUpdate(dir, out JObject settings, out _).Should().BeTrue();
                settings.Value<int>("mine").Should().Be(1);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
