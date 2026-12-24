using System;
using System.Threading;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class RunSlotTests
    {
        readonly RunSlot _slot = new RunSlot();

        static Task<RunResult> Done(int files) => Task.FromResult(RunResult.Ok(files));

        // Waits for the task to end without taking its result, which is the gap
        // between a run finishing and the main thread's next tick.
        void StartAndLetEnd(Func<CancellationToken, Task<RunResult>> run, Action<Exception> onError = null)
        {
            var ended = new ManualResetEventSlim();
            _slot.Start(async ct =>
            {
                try { return await run(ct); }
                finally { ended.Set(); }
            }, onError).Should().BeTrue();
            ended.Wait(5000).Should().BeTrue();
        }

        RunResult Take()
        {
            RunResult result = default;
            SpinWait.SpinUntil(() => _slot.TryFinish(out result), 5000).Should().BeTrue();
            return result;
        }

        [Fact]
        public void an_inner_timeout_is_not_reported_as_a_cancel()
        {
            StartAndLetEnd(_ => throw new TaskCanceledException("timed out"));

            RunResult result = Take();
            result.Success.Should().BeFalse();
            result.Message.Should().NotBe("Cancelled").And.Contain("timed out");
        }

        [Fact]
        public void shutdown_waits_for_a_cancelled_run_to_clean_up()
        {
            bool cleanedUp = false;
            _slot.Start(async ct =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { Thread.Sleep(100); cleanedUp = true; }
                return RunResult.Ok(0);
            }, null);

            _slot.CancelAndWait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            cleanedUp.Should().BeTrue();
        }

        [Fact]
        public void shutdown_gives_up_on_a_run_that_ignores_the_cancel()
        {
            var release = new ManualResetEventSlim();
            _slot.CancelAndWait(TimeSpan.Zero).Should().BeTrue("nothing is running");
            _slot.Start(_ => { release.Wait(5000); return Done(0); }, null);

            _slot.CancelAndWait(TimeSpan.FromMilliseconds(50)).Should().BeFalse();
            release.Set();
        }

        [Fact]
        public void a_result_comes_out_once_and_frees_the_slot()
        {
            StartAndLetEnd(_ => Done(3));

            Take().FilesWritten.Should().Be(3);
            _slot.TryFinish(out _).Should().BeFalse();
            _slot.IsBusy.Should().BeFalse();
            _slot.Elapsed.Should().BeNull();
        }

        [Fact]
        public void a_start_between_the_end_and_the_tick_does_not_replace_the_result()
        {
            StartAndLetEnd(_ => Done(1));
            Thread.Sleep(50);

            _slot.IsBusy.Should().BeTrue();
            _slot.Start(_ => Done(2), null).Should().BeFalse();

            Take().FilesWritten.Should().Be(1);
            _slot.Start(_ => Done(2), null).Should().BeTrue();
            Take().FilesWritten.Should().Be(2);
        }

        [Fact]
        public void cancel_reaches_the_run_and_does_nothing_when_idle()
        {
            _slot.Cancel();
            _slot.Start(async ct => { await Task.Delay(-1, ct); return default; }, null);
            _slot.Cancel();

            RunResult result = Take();
            result.Success.Should().BeFalse();
            result.Message.Should().Be("Cancelled");
        }

        [Fact]
        public void a_failure_reports_a_short_message_and_hands_over_the_exception()
        {
            Exception seen = null;
            StartAndLetEnd(_ => throw new Exception("API key is empty."), ex => seen = ex);

            RunResult result = Take();
            result.Success.Should().BeFalse();
            result.Message.Should().Be("API key is empty.");
            seen.Should().NotBeNull();
            seen.StackTrace.Should().NotBeNullOrEmpty();
        }
    }
}
