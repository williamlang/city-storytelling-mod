using System;

namespace CityStoryMod.Snapshot
{
    // Maps CS2's simulation clock onto the calendar date the player sees on
    // the HUD.
    //
    // TimeSystem.GetCurrentDateTime() can't be used for this: it treats the
    // in-game "day" as a day-of-month from Jan 1, but that value is actually
    // a day-of-year over a 12-day game year (daysPerYear = 12), so every
    // date it returns collapses into the first ~12 days of January (in-game
    // "day 6" came back as Jan 6). The HUD instead maps the year fraction
    // onto a 12-month calendar — day 6 of 12 reads as June. We reproduce that
    // by mapping normalizedDate (fraction of the year elapsed, 0..1) onto a
    // real 365/366-day calendar, so the month/day matches the HUD;
    // normalizedTime gives the time of day. Independent of daysPerYear.
    public static class IngameCalendar
    {
        // year, normalizedDate and normalizedTime are TimeSystem's properties
        // of the same names. Out-of-range input is clamped rather than
        // rejected: the values come from a live simulation, and a nonsense
        // date is better than a failed export.
        public static DateTime ToDate(int year, float normalizedDate, float normalizedTime)
        {
            year = Math.Min(Math.Max(year, 1), 9999);
            float toy = Math.Min(Math.Max(normalizedDate, 0f), 0.999999f);
            // Wrap into [0, 1): a time of 1.25 is a quarter of the way through the day.
            // The upper bound matters: a tiny negative time wraps to a float that
            // rounds to exactly 1, which would be midnight of the next day.
            float tod = normalizedTime - (float)Math.Floor(normalizedTime);
            tod = Math.Min(Math.Max(tod, 0f), 0.999999f);

            int daysInYear = DateTime.IsLeapYear(year) ? 366 : 365;
            int dayOfYear = (int)(toy * daysInYear);   // 0-based offset from Jan 1
            return new DateTime(year, 1, 1)
                .AddDays(dayOfYear)
                .AddHours(24.0 * tod);
        }
    }
}
