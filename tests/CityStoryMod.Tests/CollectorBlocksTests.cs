using System;
using CityStoryMod.Systems.Collectors;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CityStoryMod.Tests
{
    public class CollectorBlocksTests
    {
        enum Income { TaxResidential, TaxCommercial, FeeHealthcare, Count }
        enum Expense { SubsidyResidential, ImportFireEngineService, Count }

        [Flags]
        enum Flags : short { None = 0, AgeBit1 = 1, Male = 8, Homeless = 0x4000 }

        [Fact]
        public void Budget_totals_every_source_and_keys_them_in_snake_case()
        {
            var json = JObject.FromObject(BudgetBlock.Build<Income, Expense>(i => (i + 1) * 100, e => e == 1 ? 7 : 0));

            var expected = JObject.Parse(@"{
                'income_daily': 600,
                'expenses_daily': 7,
                'income_by_source': { 'tax_residential': 100, 'tax_commercial': 200, 'fee_healthcare': 300 },
                'expenses_by_source': { 'subsidy_residential': 0, 'import_fire_engine_service': 7 }
            }");
            Assert.True(JToken.DeepEquals(expected, json), json.ToString());
        }

        [Fact]
        public void Budget_totals_do_not_overflow_an_int()
        {
            var json = JObject.FromObject(BudgetBlock.Build<Income, Expense>(_ => int.MaxValue, _ => 0));

            Assert.Equal(3L * int.MaxValue, (long)json["income_daily"]);
        }

        [Fact]
        public void Demographics_counts_each_flag_across_states()
        {
            var tally = new DemographicsTally();
            tally.Add((int)(Flags.AgeBit1 | Flags.Male), 50, 60, 3);
            tally.Add((int)(Flags.AgeBit1 | Flags.Male), 70, 80, 9);
            tally.Add((int)(Flags.Male | Flags.Homeless), 60, 70, 1);
            tally.Add(0, 60, 70, 5);

            var counts = tally.FlagCounts<Flags>();

            Assert.Equal(2, counts["AgeBit1"]);
            Assert.Equal(3, counts["Male"]);
            Assert.Equal(1, counts["Homeless"]);
            Assert.Equal(1, counts["None"]);
            Assert.Equal(4, tally.Citizens);
            Assert.Equal(60, tally.AverageWellbeing);
            Assert.Equal(70, tally.AverageHealth);
            Assert.Equal(1, tally.BirthdayMin);
            Assert.Equal(9, tally.BirthdayMax);
        }

        [Fact]
        public void Demographics_of_an_empty_city_has_no_averages()
        {
            var tally = new DemographicsTally();

            Assert.Null(tally.AverageWellbeing);
            Assert.Null(tally.AverageHealth);
            Assert.Null(tally.BirthdayMin);
            Assert.Null(tally.BirthdayMax);
            Assert.Empty(tally.FlagCounts<Flags>());
        }

        [Fact]
        public void TradePrice_keeps_prices_that_one_decimal_would_erase()
        {
            Assert.Equal(0.0123, TradePrice.Clean(0.0123f).Value, 6);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(float.MaxValue)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NaN)]
        public void TradePrice_is_null_when_there_is_no_price(float raw)
        {
            Assert.Null(TradePrice.Clean(raw));
        }
    }
}
