using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    // Takes the whole process's thread pool away, so nothing may run beside it.
    [CollectionDefinition("Without thread pool", DisableParallelization = true)]
    public class WithoutThreadPoolCollection { }

    // In the game the shared pool can be busy for longer than Claude Code waits
    // for its prompt. Here it has no worker left and can't grow, so a step that
    // needs one never happens.
    [Collection("Without thread pool")]
    public class ChildProcessWithoutPoolTests : IDisposable
    {
        const int TimeoutMs = 15000;

        readonly string _dir = Path.Combine(Path.GetTempPath(), "csm-pool-" + Guid.NewGuid().ToString("N"));
        readonly ConcurrentQueue<string> _out = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _err = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _warnings = new ConcurrentQueue<string>();
        readonly ManualResetEvent _release = new ManualResetEvent(false);
        readonly int _maxWorkers, _maxIo;

        public ChildProcessWithoutPoolTests()
        {
            Directory.CreateDirectory(_dir);
            ThreadPool.GetMaxThreads(out _maxWorkers, out _maxIo);
            ThreadPool.GetMinThreads(out int minWorkers, out _);
            ThreadPool.SetMaxThreads(minWorkers, _maxIo).Should().BeTrue();
            for (int i = 0; i < minWorkers; i++) ThreadPool.QueueUserWorkItem(_ => _release.WaitOne());
            SpinWait.SpinUntil(() =>
            {
                ThreadPool.GetAvailableThreads(out int free, out int _);
                return free == 0;
            }, TimeoutMs).Should().BeTrue();
        }

        public void Dispose()
        {
            _release.Set();
            ThreadPool.SetMaxThreads(_maxWorkers, _maxIo);
            try { Directory.Delete(_dir, recursive: true); } catch { }
        }

        Task<int?> Run(string script, string input, CancellationToken ct)
        {
            string cmd = Path.Combine(_dir, "claude.cmd");
            File.WriteAllText(cmd, "@echo off\r\n" + script + "\r\n");
            var psi = new ProcessStartInfo
            {
                FileName = cmd,
                WorkingDirectory = _dir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            // Off the test's thread, whose synchronization context would hold the
            // continuations back. RunSlot starts a run the same way.
            return Task.Factory.StartNew(
                () => ChildProcess.RunAsync(psi, input, _out.Enqueue, _err.Enqueue, _warnings.Enqueue, ct),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        }

        [Fact]
        public void delivers_the_input_and_both_outputs()
        {
            Task<int?> run = Run("findstr prompt\r\necho oops 1>&2\r\nexit /b 3", "the prompt\r\n", CancellationToken.None);

            run.Wait(TimeoutMs).Should().BeTrue();
            run.Result.Should().Be(3);
            _out.Should().ContainSingle().Which.Should().EndWith("the prompt");
            _err.Should().ContainSingle().Which.Trim().Should().Be("oops");
            _warnings.Should().BeEmpty();
        }

        [Fact]
        public void cancel_stops_the_child()
        {
            using (var cts = new CancellationTokenSource())
            {
                Task<int?> run = Run("echo up\r\nping -n 60 127.0.0.1 >nul", "", cts.Token);
                SpinWait.SpinUntil(() => !_out.IsEmpty, TimeoutMs).Should().BeTrue();

                cts.Cancel();
                run.Wait(TimeoutMs).Should().BeTrue();
                run.Result.Should().BeNull();
                _warnings.Should().BeEmpty();
            }
        }
    }
}
