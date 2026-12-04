using System;
using System.IO;

namespace CityStoryMod
{
    // Writes the open-session stub the auto-start setting drops into a city's
    // sessions/ folder when a save is loaded. The agent's open-session "pid"
    // rule picks it up, so opening Claude afterwards lands in a live session
    // without the player invoking /session-start.
    public static class SessionStub
    {
        // Writes sessions/SXX-YYYY-MM-DD-open.md with the next session number
        // and returns its filename — or returns null without writing when a
        // prior session is still open (the agent will prompt /session-end).
        // A session file is open while its frontmatter has no
        // `ended_real_date:` line; /session-end adds that field on close. A
        // session file that can't be read is reported through `warn` and
        // treated as closed.
        public static string EnsureOpen(string cityDir, DateTime today, Action<string> warn = null)
        {
            string sessionsDir = Path.Combine(cityDir, "sessions");
            Directory.CreateDirectory(sessionsDir);

            int maxN = 0;
            bool anyOpen = false;
            foreach (string path in Directory.GetFiles(sessionsDir, "S*-*.md"))
            {
                string name = Path.GetFileName(path);
                int dash = name.IndexOf('-');
                if (dash > 1 && name.StartsWith("S", StringComparison.Ordinal)
                    && int.TryParse(name.Substring(1, dash - 1), out int n)
                    && n > maxN)
                {
                    maxN = n;
                }

                try
                {
                    if (!TextUtils.FrontmatterHasEndedRealDate(File.ReadAllText(path))) anyOpen = true;
                }
                catch (Exception ex)
                {
                    warn?.Invoke($"Could not read session file {name} for open-session check: {ex.Message}");
                }
            }

            if (anyOpen) return null;

            int nextN = maxN + 1;
            string date = today.ToString("yyyy-MM-dd");
            string filename = $"S{nextN:D2}-{date}-open.md";
            string body =
                "---\n" +
                $"session: {nextN}\n" +
                $"real_date: {date}\n" +
                "in_world_window: TBD\n" +
                "---\n" +
                "\n" +
                "(Session in progress — populated by /session-end.)\n";
            File.WriteAllText(Path.Combine(sessionsDir, filename), body);
            return filename;
        }
    }
}
