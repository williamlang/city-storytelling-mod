using System;
using System.Threading;
using System.Threading.Tasks;

namespace CityStoryMod.Storyteller
{
    // The one place a storyteller run can occupy. Holds the background task from
    // Start until TryFinish hands its result out, so every run that starts is
    // finished exactly once. All members belong to the main thread; only the run
    // itself executes elsewhere. Pure .NET, so the test project can link it.
    public sealed class RunSlot
    {
        Task<RunResult> _task;
        CancellationTokenSource _cts;
        DateTime _startedAtUtc;

        // Stays true after the task has ended, until its result is taken. A
        // second run let in during that gap would replace the first one's result.
        public bool IsBusy => _task != null;

        public TimeSpan? Elapsed => IsBusy ? DateTime.UtcNow - _startedAtUtc : (TimeSpan?)null;

        // Returns false, without running anything, when the slot is taken.
        // `onError` gets the exception behind a failed run, on the worker thread.
        public bool Start(Func<CancellationToken, Task<RunResult>> run, Action<Exception> onError)
        {
            if (IsBusy) return false;
            _cts = new CancellationTokenSource();
            _startedAtUtc = DateTime.UtcNow;
            CancellationToken token = _cts.Token;
            DateTime startedAt = _startedAtUtc;
            // On a thread of its own: the pool is shared with the game, and a run
            // could sit in its queue for many seconds (see ChildProcess).
            _task = Task.Factory.StartNew(async () =>
            {
                RunResult result;
                try
                {
                    result = await run(token);
                }
                // A timeout inside the run can surface as the same exception; the
                // player cancelled nothing then.
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    result = RunResult.Cancelled();
                }
                catch (Exception ex)
                {
                    onError?.Invoke(ex);
                    result = RunResult.Failed(RunError.Describe(ex));
                }
                return result.WithDuration(DateTime.UtcNow - startedAt);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            return true;
        }

        public void Cancel() => _cts?.Cancel();

        // For shutdown: gives a cancelled run a moment to clean up after itself
        // (the CLI path has a process tree to kill), because its worker thread
        // dies with the game. Returns false if it was still going at the timeout.
        public bool CancelAndWait(TimeSpan timeout)
        {
            if (_task == null) return true;
            _cts.Cancel();
            return _task.Wait(timeout);
        }

        // Hands out a finished run's result and frees the slot. Returns false
        // when there is nothing to hand out, so each result comes out once.
        public bool TryFinish(out RunResult result)
        {
            result = default;
            if (_task == null || !_task.IsCompleted) return false;
            result = _task.Result;
            _task = null;
            _cts.Dispose();
            _cts = null;
            return true;
        }
    }
}
