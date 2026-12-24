using System;

namespace CityStoryMod.Systems.Collectors
{
    // Cleans one of InfoLoom's per-unit trade prices. Plain C#, so it is
    // unit-testable.
    static class TradePrice
    {
        // The prices are a small fraction of a money unit, so they need many
        // decimals. Null when there is no price: the game holds 0 until its
        // trade system has run after a load, and float.MaxValue (or infinity
        // once a modifier is applied) when no transport type matches. Neither
        // is a price, and infinity is not valid JSON.
        public static double? Clean(float raw)
        {
            if (!(raw > 0f && raw < 1e30f)) return null;
            return Math.Round((double)raw, 6);
        }
    }
}
