using System;
using System.Collections.Generic;
using System.IO;

namespace CityStoryMod.Storyteller
{
    // One `events/*.md` file whose frontmatter says `status: open`.
    public sealed class OpenEvent
    {
        public string Path;       // city-dir-relative, forward slashes
        public string Title;      // `title:`, or the filename stem without one
        public string Date;       // `date:`, or ""
        public string Deadline;   // `in_world_deadline:`, or ""
        public string Type;       // `type:`, or ""

        // Elections are civic events the mod itself mirrors into the city, so
        // they don't use up a slot of the autonomous loop's open-event cap.
        public bool IsElection => string.Equals(Type, "election", StringComparison.OrdinalIgnoreCase);
    }

    // The single reader for open events: the panel's inbox and the autonomous
    // loop's cap must agree on what counts as open. Pure .NET, so the test
    // project can link it.
    public static class OpenEvents
    {
        // Ordered by deadline, earliest first; events without one come last.
        // Never throws: an unreadable file is skipped, and a folder that can't
        // be listed is reported through `warn` and read as empty.
        public static List<OpenEvent> Scan(string cityDir, Action<string> warn = null)
        {
            var open = new List<OpenEvent>();
            if (string.IsNullOrEmpty(cityDir)) return open;
            string eventsDir = System.IO.Path.Combine(cityDir, "events");
            if (!Directory.Exists(eventsDir)) return open;

            string[] files;
            try { files = Directory.GetFiles(eventsDir, "*.md"); }
            catch (Exception ex)
            {
                warn?.Invoke($"Open-events scan: listing {eventsDir} failed: {ex.Message}");
                return open;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                string content = TryRead(file);
                string status = TextUtils.GetFrontmatterField(content, "status");
                if (!string.Equals(status, "open", StringComparison.OrdinalIgnoreCase)) continue;

                open.Add(new OpenEvent
                {
                    Path = "events/" + System.IO.Path.GetFileName(file),
                    Title = TextUtils.GetFrontmatterField(content, "title")
                        ?? System.IO.Path.GetFileNameWithoutExtension(file),
                    Date = TextUtils.GetFrontmatterField(content, "date") ?? "",
                    Deadline = TextUtils.GetFrontmatterField(content, "in_world_deadline") ?? "",
                    Type = TextUtils.GetFrontmatterField(content, "type") ?? "",
                });
            }

            // Insertion sort: List.Sort isn't stable, and equal deadlines must
            // keep file order or the inbox reshuffles between scans.
            for (int i = 1; i < open.Count; i++)
            {
                OpenEvent item = open[i];
                int j = i - 1;
                while (j >= 0 && ComparesAfter(open[j].Deadline, item.Deadline))
                {
                    open[j + 1] = open[j];
                    j--;
                }
                open[j + 1] = item;
            }
            return open;
        }

        static bool ComparesAfter(string a, string b)
        {
            if (a.Length == 0) return b.Length > 0;
            return b.Length > 0 && string.CompareOrdinal(a, b) > 0;
        }

        // Shared read: the agent may be writing the file at this moment.
        static string TryRead(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    return sr.ReadToEnd();
            }
            catch (Exception) { return null; }
        }
    }
}
