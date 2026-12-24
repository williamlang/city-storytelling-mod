using System;
using System.Collections.Generic;
using System.Text;

namespace CityStoryMod.Systems.Collectors
{
    // snapshot.city.budget. The game keeps income and expenses per source, so
    // the block carries every source and the two totals. Sources are taken
    // from the enums at runtime, which keeps a source added by a game patch in
    // the totals. Plain C#, so the shape is unit-testable.
    static class BudgetBlock
    {
        // income / expense: the value for one enum value of the matching enum.
        public static object Build<TIncome, TExpense>(Func<int, int> income, Func<int, int> expense)
            where TIncome : struct, Enum
            where TExpense : struct, Enum
        {
            var incomeBySource = BySource<TIncome>(income, out long incomeTotal);
            var expensesBySource = BySource<TExpense>(expense, out long expensesTotal);
            return new
            {
                income_daily = incomeTotal,
                expenses_daily = expensesTotal,
                income_by_source = incomeBySource,
                expenses_by_source = expensesBySource,
            };
        }

        static Dictionary<string, int> BySource<T>(Func<int, int> read, out long total) where T : struct, Enum
        {
            var bySource = new Dictionary<string, int>();
            total = 0;
            foreach (object source in Enum.GetValues(typeof(T)))
            {
                string name = source.ToString();
                if (name == "Count") continue;
                int value = read(Convert.ToInt32(source));
                bySource[SnakeCase(name)] = value;
                total += value;
            }
            return bySource;
        }

        static string SnakeCase(string name)
        {
            var sb = new StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(name[i]));
            }
            return sb.ToString();
        }
    }
}
