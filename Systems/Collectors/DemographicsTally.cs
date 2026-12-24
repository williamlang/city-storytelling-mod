using System;
using System.Collections.Generic;

namespace CityStoryMod.Systems.Collectors
{
    // Running totals for snapshot.demographics. It is fed once per citizen in
    // the city, so Add is integer work only: flag names are expanded at the
    // end, once per distinct state value instead of once per citizen. Plain
    // C#, so the counting is unit-testable.
    sealed class DemographicsTally
    {
        readonly Dictionary<int, int> _states = new Dictionary<int, int>();
        long _wellbeingSum, _healthSum;
        int _birthdayMin = int.MaxValue, _birthdayMax = int.MinValue;

        public int Citizens { get; private set; }
        public int Employed { get; set; }

        public void Add(int state, int wellbeing, int health, int birthday)
        {
            Citizens++;
            _states.TryGetValue(state, out int n);
            _states[state] = n + 1;
            _wellbeingSum += wellbeing;
            _healthSum += health;
            if (birthday < _birthdayMin) _birthdayMin = birthday;
            if (birthday > _birthdayMax) _birthdayMax = birthday;
        }

        public double? AverageWellbeing => Citizens > 0 ? (double?)((double)_wellbeingSum / Citizens) : null;
        public double? AverageHealth => Citizens > 0 ? (double?)((double)_healthSum / Citizens) : null;
        public int? BirthdayMin => Citizens > 0 ? (int?)_birthdayMin : null;
        public int? BirthdayMax => Citizens > 0 ? (int?)_birthdayMax : null;

        // How many citizens carry each flag, keyed by the flag's name. A
        // citizen with no flags counts under the enum's name for zero.
        public Dictionary<string, int> FlagCounts<TFlags>() where TFlags : struct, Enum
        {
            var counts = new Dictionary<string, int>();
            foreach (var state in _states)
            {
                foreach (var part in Enum.ToObject(typeof(TFlags), state.Key).ToString().Split(','))
                {
                    string name = part.Trim();
                    if (name.Length == 0) continue;
                    counts.TryGetValue(name, out int n);
                    counts[name] = n + state.Value;
                }
            }
            return counts;
        }
    }
}
