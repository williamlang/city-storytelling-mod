using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CityStoryMod.Storyteller
{
    // Runs one child process to its end: UTF-8 text in on stdin, lines out from
    // stdout and stderr, and on cancel the whole process tree goes. Pure .NET,
    // so the test project can link it.
    public static class ChildProcess
    {
        const int TaskkillTimeoutMs = 5000;

        // How long a cancelled run waits for the output pipes to close.
        const int CancelGraceMs = 3000;

        // Returns the exit code, or null when cancelled. `psi` must redirect all
        // three streams. The line callbacks run on reader threads and stay silent
        // once the run is cancelled. Throws what Process.Start throws.
        public static async Task<int?> RunAsync(
            ProcessStartInfo psi, string input,
            Action<string> onOutput, Action<string> onError, Action<string> warn,
            CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return null;

            // Input goes to the raw stream below, but the writer that Start wraps
            // around it emits its encoding's byte order mark at once, and with a
            // UTF-8 system code page there is one. net48 can't choose that
            // encoding; the game's runtime can.
            typeof(ProcessStartInfo).GetProperty("StandardInputEncoding")?.SetValue(psi, new UTF8Encoding(false));

            var proc = new Process { StartInfo = psi };
            bool silenced = false;
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null && !Volatile.Read(ref silenced)) onOutput(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null && !Volatile.Read(ref silenced)) onError(e.Data);
            };
            try { proc.Start(); }
            catch
            {
                proc.Dispose();
                throw;
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Neither is awaited on its own: a child that never reads its input,
            // or a grandchild that keeps the output pipe open, would block them
            // past a cancel. WaitForExit() returns only when the pipes are closed.
            _ = Task.Run(() => WriteInput(proc, input, warn));
            Task exited = Task.Run(() => proc.WaitForExit());

            // Continuations must not run inside Cancel(), which the main thread calls.
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => cancelled.TrySetResult(true)))
                await Task.WhenAny(exited, cancelled.Task);

            if (!ct.IsCancellationRequested)
            {
                await exited;
                int exitCode = proc.ExitCode;
                proc.Dispose();
                return exitCode;
            }

            Volatile.Write(ref silenced, true);
            await Task.Run(() => KillTree(proc, warn));
            await Task.WhenAny(exited, Task.Delay(CancelGraceMs));
            if (!exited.IsCompleted)
                warn("the process was stopped, but something it started still holds its output; not waiting for it.");
            _ = exited.ContinueWith(_ => proc.Dispose());
            return null;
        }

        static void WriteInput(Process proc, string input, Action<string> warn)
        {
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(input);
                using (Stream stdin = proc.StandardInput.BaseStream)
                    stdin.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex)
            {
                warn($"stdin write failed: {ex.Message}");
            }
        }

        // An npm-installed CLI is a .cmd, so the process we started is cmd.exe
        // and the one doing the work is its child: Process.Kill would leave that
        // running. The open handle in `proc` keeps Windows from giving the pid to
        // another process, so taskkill can't hit a stranger.
        static void KillTree(Process proc, Action<string> warn)
        {
            try
            {
                if (proc.HasExited) return;
                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                    Arguments = $"/PID {proc.Id} /T /F",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using (Process killer = Process.Start(psi))
                {
                    if (!killer.WaitForExit(TaskkillTimeoutMs)) warn("taskkill did not finish in time.");
                    else if (killer.ExitCode != 0) warn($"taskkill exited with code {killer.ExitCode}.");
                }
            }
            catch (Exception ex)
            {
                warn($"taskkill failed: {ex.Message}");
            }

            // Fallback for a machine where taskkill is missing or refused.
            try { if (!proc.WaitForExit(1000)) proc.Kill(); }
            catch (Exception ex) { warn($"kill failed: {ex.Message}"); }
        }
    }
}
