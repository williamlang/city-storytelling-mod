using System;

namespace CityStoryMod.Storyteller
{
    public struct RunResult
    {
        public bool Success;
        public string Message;
        public int FilesWritten;
        public TimeSpan Duration;

        // Accumulated token usage across every model turn in this run. Zero for
        // cancelled runs and for failed ones that never reached the model.
        // Surfaced to the UI / settings status line.
        public TokenUsage TotalUsage;

        public static RunResult Ok(int filesWritten) =>
            new RunResult { Success = true, FilesWritten = filesWritten };

        public static RunResult Failed(string err) =>
            new RunResult { Success = false, Message = err };

        public static RunResult Cancelled() =>
            new RunResult { Success = false, Message = "Cancelled" };

        public RunResult WithDuration(TimeSpan d)
        {
            Duration = d;
            return this;
        }

        public RunResult WithFilesWritten(int n)
        {
            FilesWritten = n;
            return this;
        }

        public RunResult WithMessage(string m)
        {
            Message = m;
            return this;
        }

        public RunResult WithUsage(TokenUsage u)
        {
            TotalUsage = u;
            return this;
        }
    }
}
