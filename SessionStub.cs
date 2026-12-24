using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace CityStoryMod
{
    // Writes the open-session stub the auto-start setting drops into a city's
    // sessions/ folder when a save is loaded. The agent's open-session "pid"
    // rule picks it up, so opening Claude afterwards lands in a live session
    // without the player invoking /session-start.
    public static class SessionStub
    {
        // Writes sessions/SXX-YYYY-MM-DD-open.md with the next session number
        // and returns its filename — or returns null without writing when the
        // newest session is still open (the agent will prompt /session-end).
        // A session file that can't be read is reported through `warn` and
        // treated as closed.
        public static string EnsureOpen(string cityDir, DateTime today, Action<string> warn = null)
        {
            string sessionsDir = Path.Combine(cityDir, "sessions");
            Directory.CreateDirectory(sessionsDir);

            NewestSession newest = NewestSession.Find(sessionsDir, warn);
            if (newest.IsOpen) return null;

            int nextN = newest.Number + 1;
            string date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string filename = FormattableString.Invariant($"S{nextN:D2}-{date}-open.md");
            string body =
                "---\n" +
                FormattableString.Invariant($"session: {nextN}\n") +
                $"real_date: {date}\n" +
                "in_world_window: TBD\n" +
                "---\n" +
                "\n" +
                "(Session in progress — populated by /session-end.)\n";
            File.WriteAllText(Path.Combine(sessionsDir, filename), body);
            return filename;
        }
    }

    // The most recent file in a city's sessions/ folder, and whether that
    // session is still open.
    //
    // The one place that decides this for the mod, by the rule the agent
    // follows too: only files named S<number>-….md are sessions, the highest
    // number is the current one, and it is open until its frontmatter has an
    // `ended_real_date:`. An older session nobody closed (the player force-quit
    // long ago) is history: it neither makes a session live nor keeps a new one
    // from starting.
    public struct NewestSession
    {
        static readonly Regex SessionFile = new Regex(
            @"^S([0-9]+)-.*\.md$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public string FileName;   // null when there are no sessions
        public int Number;        // 0 when there are no sessions
        public bool IsOpen;

        // Reads only the newest file, so the clock heartbeat stays cheap
        // however long the playthrough has run. Throws when the folder can't be
        // listed; a session that can't be read is reported through `warn` and
        // counts as closed.
        public static NewestSession Find(string sessionsDir, Action<string> warn = null)
        {
            var newest = new NewestSession();
            foreach (string path in Directory.GetFiles(sessionsDir, "S*-*.md"))
            {
                string name = Path.GetFileName(path);
                Match match = SessionFile.Match(name);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) continue;
                // Ties (two files claiming the same number) resolve by name so the
                // answer is stable across ticks rather than filesystem order.
                if (newest.FileName == null || n > newest.Number
                    || (n == newest.Number && string.CompareOrdinal(name, newest.FileName) > 0))
                {
                    newest.FileName = name;
                    newest.Number = n;
                }
            }
            if (newest.FileName == null) return newest;

            try
            {
                newest.IsOpen = !TextUtils.FrontmatterHasEndedRealDate(
                    File.ReadAllText(Path.Combine(sessionsDir, newest.FileName)));
            }
            catch (Exception ex)
            {
                warn?.Invoke($"Could not read session file {newest.FileName} for open-session check: {ex.Message}");
            }
            return newest;
        }
    }
}
