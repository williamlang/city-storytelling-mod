using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    // Stand-ins for the npm `claude.cmd`: a batch file whose child does the work.
    public class ChildProcessTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "csm-child-" + Guid.NewGuid().ToString("N"));
        readonly ConcurrentQueue<string> _out = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _warnings = new ConcurrentQueue<string>();
        Process _child;

        // Reports its own pid, then outlives the test unless something stops it.
        const string Sleeper = "powershell -NoProfile -Command \"Set-Content child.pid $PID; Start-Sleep 60\"";

        public ChildProcessTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            if (_child != null && !_child.HasExited)
            {
                _child.Kill();
                _child.WaitForExit(5000);
            }
            try { Directory.Delete(_dir, recursive: true); } catch { }
        }

        Task<int?> Run(string script, string input, CancellationToken ct)
        {
            string cmd = Path.Combine(_dir, "claude.cmd");
            File.WriteAllText(cmd, "@echo off\r\n" + script + "\r\n");
            return ChildProcess.RunAsync(new ProcessStartInfo
            {
                FileName = cmd,
                WorkingDirectory = _dir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            }, input, _out.Enqueue, _ => { }, _warnings.Enqueue, ct);
        }

        void WaitForSleeper()
        {
            SpinWait.SpinUntil(() =>
            {
                try
                {
                    _child = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(_dir, "child.pid"))));
                    // An open handle keeps the pid from being reused.
                    return _child.Handle != IntPtr.Zero;
                }
                catch (Exception)
                {
                    Thread.Sleep(20);
                    return false;
                }
            }, 20000).Should().BeTrue();
        }

        [Fact]
        public async Task returns_the_exit_code_and_the_output()
        {
            (await Run("echo one\r\necho two\r\nexit /b 3", "", CancellationToken.None)).Should().Be(3);
            _out.Should().Equal("one", "two");
        }

        [Fact]
        public async Task input_arrives_as_utf8_without_a_byte_order_mark()
        {
            const string prompt = "/story-driven Łódź — “naïve” 日本 🏙\nline two";
            string dumpHex = "powershell -NoProfile -Command \"$m = New-Object IO.MemoryStream; "
                + "[Console]::OpenStandardInput().CopyTo($m); [BitConverter]::ToString($m.ToArray())\"";

            // In a UTF-8 console net48 writes a mark of its own before anyone can
            // stop it. The game's runtime can be told not to.
            byte[] expected = Console.InputEncoding.GetPreamble()
                .Concat(new UTF8Encoding(false).GetBytes(prompt)).ToArray();

            (await Run(dumpHex, prompt, CancellationToken.None)).Should().Be(0);
            _out.Single().Should().Be(BitConverter.ToString(expected));
        }

        [Fact]
        public async Task cancel_stops_the_child_behind_the_batch_file()
        {
            using (var cts = new CancellationTokenSource())
            {
                Task<int?> run = Run(Sleeper, "", cts.Token);
                WaitForSleeper();

                cts.Cancel();
                (await run).Should().BeNull();
                _child.WaitForExit(1000).Should().BeTrue();
                _warnings.Should().BeEmpty();
            }
        }

        [Fact]
        public async Task cancel_returns_even_if_a_detached_process_holds_the_output()
        {
            using (var cts = new CancellationTokenSource())
            {
                // The inner cmd exits at once, so the sleeper has no living parent
                // and isn't part of the tree any more, but it inherited stdout.
                Task<int?> run = Run("cmd /c start /b " + Sleeper, "", cts.Token);
                WaitForSleeper();
                await Task.Delay(500);
                run.IsCompleted.Should().BeFalse();

                cts.Cancel();
                (await Task.WhenAny(run, Task.Delay(15000))).Should().BeSameAs(run);
                (await run).Should().BeNull();
                _child.HasExited.Should().BeFalse();
                _warnings.Should().ContainSingle(w => w.Contains("still holds its output"));
            }
        }

        [Fact]
        public async Task cancel_does_not_wait_for_a_child_that_ignores_its_input()
        {
            using (var cts = new CancellationTokenSource())
            {
                Task<int?> run = Run(Sleeper, new string('x', 1000000), cts.Token);
                WaitForSleeper();

                cts.Cancel();
                (await Task.WhenAny(run, Task.Delay(15000))).Should().BeSameAs(run);
                _child.WaitForExit(1000).Should().BeTrue();
            }
        }
    }
}
