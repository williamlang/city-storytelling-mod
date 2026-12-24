using System;

namespace CityStoryMod.Systems
{
    // Bookkeeping behind ActiveEventsSystem: when the next autonomous event is
    // due and whether an export asked for a resolve. The countdown is wall clock
    // that stands still while the loop is frozen and starts over whenever the
    // feature is switched on. Pure .NET, so the test project can link it.
    public sealed class ActiveEventsCadence
    {
        // The interval counts from here.
        DateTime _anchorUtc;
        // null when running normally; otherwise when the current freeze began.
        // Leaving the freeze moves the anchor by its length, so the countdown
        // picks up where it was instead of having drained meanwhile.
        DateTime? _frozenSinceUtc;

        public bool Enabled { get; private set; }
        public bool IsFrozen => _frozenSinceUtc.HasValue;
        public bool ResolveQueued { get; private set; }

        // Called every tick with the current setting. Returns true on the tick
        // the feature comes on.
        public bool SetEnabled(bool enabled, DateTime nowUtc)
        {
            if (!enabled)
            {
                Enabled = false;
                // A stale freeze would over-correct the anchor on the next
                // unpause, and a stale resolve would run against an export
                // from long ago.
                _frozenSinceUtc = null;
                ResolveQueued = false;
                return false;
            }
            if (Enabled) return false;
            Enabled = true;
            _anchorUtc = nowUtc;
            return true;
        }

        public void SetFrozen(bool frozen, DateTime nowUtc)
        {
            if (frozen == IsFrozen) return;
            if (!frozen) _anchorUtc += nowUtc - _frozenSinceUtc.Value;
            _frozenSinceUtc = frozen ? nowUtc : (DateTime?)null;
        }

        // Several exports before the resolve starts come to one run. Ignored
        // while the feature is off.
        public void QueueResolve() => ResolveQueued = Enabled;

        public void ResolveHandled() => ResolveQueued = false;

        public void RestartInterval(DateTime nowUtc) => _anchorUtc = nowUtc;

        // null while the feature is off.
        public DateTime? NextDueUtc(double intervalMinutes) =>
            Enabled ? _anchorUtc.AddMinutes(intervalMinutes) : (DateTime?)null;

        public bool IsDue(double intervalMinutes, DateTime nowUtc) =>
            Enabled && !IsFrozen && nowUtc >= _anchorUtc.AddMinutes(intervalMinutes);
    }
}
