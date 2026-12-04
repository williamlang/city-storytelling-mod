using System;
using System.IO;

namespace CityStoryMod.Snapshot
{
    // Prunes old snapshot files from a city's snapshots/ directory.
    //
    // At a 5-minute cadence a week is ~2,000 files; the agent only ever reads
    // the latest snapshot and the most-recent prior one, and the diff works
    // off in-memory state, not old files — so nothing the mod or agent does
    // needs week-old snapshots on disk.
    public static class SnapshotRetention
    {
        // Easy to promote to a Settings slider later if anyone wants longer
        // history.
        public const int DefaultRetentionDays = 7;

        // Deletes snapshot-<unixTs>.json files older than the retention window
        // and returns how many were removed. Age comes from the unix timestamp
        // baked into the filename (the export's real-world capture time); if a
        // name doesn't parse, falls back to the file's last-write time.
        // Best-effort per file — a locked or unreadable file is reported
        // through `warn` and skipped, and retried on the next export. Only
        // touches snapshot-*.json, so clock.json and the request files are safe.
        public static int Prune(string snapshotsDir, int retentionDays, DateTime nowUtc, Action<string> warn = null)
        {
            DateTime cutoffUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc).AddDays(-retentionDays);
            long cutoffUnix = new DateTimeOffset(cutoffUtc).ToUnixTimeSeconds();

            string[] files;
            try { files = Directory.GetFiles(snapshotsDir, "snapshot-*.json"); }
            catch (Exception ex)
            {
                warn?.Invoke($"Snapshot cleanup: could not list {snapshotsDir}: {ex.Message}");
                return 0;
            }

            int deleted = 0;
            foreach (string path in files)
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(path);   // snapshot-<ts>
                    int dash = name.IndexOf('-');
                    bool old = (dash >= 0 && long.TryParse(name.Substring(dash + 1), out long ts))
                        ? ts < cutoffUnix
                        : File.GetLastWriteTimeUtc(path) < cutoffUtc;

                    if (old) { File.Delete(path); deleted++; }
                }
                catch (Exception ex)
                {
                    warn?.Invoke($"Snapshot cleanup: could not delete {Path.GetFileName(path)}: {ex.Message}");
                }
            }
            return deleted;
        }
    }
}
