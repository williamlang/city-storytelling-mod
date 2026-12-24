using System;
using CityStoryMod.Systems;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class ActiveEventsCadenceTests
    {
        const double Interval = 10;
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        static DateTime At(double minutes) => T0.AddMinutes(minutes);

        readonly ActiveEventsCadence _cadence = new ActiveEventsCadence();

        [Fact]
        public void switching_on_starts_a_full_interval_that_the_countdown_shows()
        {
            _cadence.SetEnabled(false, At(0)).Should().BeFalse();
            _cadence.NextDueUtc(Interval).Should().BeNull();

            _cadence.SetEnabled(true, At(60)).Should().BeTrue();
            _cadence.NextDueUtc(Interval).Should().Be(At(70));
            _cadence.IsDue(Interval, At(60)).Should().BeFalse();
            _cadence.IsDue(Interval, At(69.9)).Should().BeFalse();
            _cadence.IsDue(Interval, At(70)).Should().BeTrue();
        }

        [Fact]
        public void switching_off_and_on_again_starts_over()
        {
            _cadence.SetEnabled(true, At(0));
            _cadence.SetEnabled(true, At(5)).Should().BeFalse();
            _cadence.NextDueUtc(Interval).Should().Be(At(10));

            _cadence.SetEnabled(false, At(6));
            _cadence.IsDue(Interval, At(30)).Should().BeFalse();
            _cadence.SetEnabled(true, At(30));
            _cadence.NextDueUtc(Interval).Should().Be(At(40));
        }

        [Fact]
        public void a_freeze_stops_the_countdown_and_a_stale_one_does_not_carry_over()
        {
            _cadence.SetEnabled(true, At(0));
            _cadence.SetFrozen(true, At(4));
            _cadence.SetFrozen(true, At(20));
            _cadence.IsDue(Interval, At(30)).Should().BeFalse();
            _cadence.SetFrozen(false, At(34));
            _cadence.NextDueUtc(Interval).Should().Be(At(40));

            _cadence.SetFrozen(true, At(35));
            _cadence.SetEnabled(false, At(36));
            _cadence.IsFrozen.Should().BeFalse();
            _cadence.SetEnabled(true, At(100));
            _cadence.SetFrozen(false, At(101));
            _cadence.NextDueUtc(Interval).Should().Be(At(110));
        }

        [Fact]
        public void a_resolve_is_only_queued_while_on_and_dropped_when_switched_off()
        {
            _cadence.QueueResolve();
            _cadence.SetEnabled(true, At(0));
            _cadence.ResolveQueued.Should().BeFalse();

            _cadence.QueueResolve();
            _cadence.QueueResolve();
            _cadence.ResolveQueued.Should().BeTrue();
            _cadence.ResolveHandled();
            _cadence.ResolveQueued.Should().BeFalse();

            _cadence.QueueResolve();
            _cadence.SetEnabled(false, At(1));
            _cadence.SetEnabled(true, At(2));
            _cadence.ResolveQueued.Should().BeFalse();
        }
    }
}
