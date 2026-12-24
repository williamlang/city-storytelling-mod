using System;
using System.Globalization;
using System.Threading;

namespace CityStoryMod.Tests
{
    // Runs a block under another culture. th-TH counts years in the Buddhist
    // calendar, so a date formatted without a culture comes out 543 years off.
    sealed class CultureScope : IDisposable
    {
        readonly CultureInfo _before = Thread.CurrentThread.CurrentCulture;

        public CultureScope(string name) => Thread.CurrentThread.CurrentCulture = new CultureInfo(name);

        public void Dispose() => Thread.CurrentThread.CurrentCulture = _before;
    }
}
