namespace CityStoryMod
{
    public enum CityTick
    {
        // No city to read: main menu, editor, or a load in progress.
        NoCity,

        // First tick of a newly loaded city. Reported once per load.
        JustLoaded,

        // The same loaded city as on the previous tick.
        Running,
    }

    // Tracks which loaded game the mod is looking at, and which folder on disk
    // belongs to it.
    //
    // A city's folder is named after the city, so only an export can tell
    // which one a loaded save uses. Until an export of this load has succeeded
    // Dir is null, never the folder of the city loaded before: everything that
    // reads or writes city files goes through it, and a rename is only
    // inferred from it. The previous city's folder left standing here would
    // look like the old name of the new city, and be moved.
    //
    // Pure C# with no game types, so these rules can be unit-tested.
    public sealed class LoadedCity
    {
        bool _loading;
        bool _running;

        // Null when no export of the loaded city has succeeded yet. Survives
        // leaving to the main menu, where the player can still open the folder.
        public string Dir { get; private set; }

        // Bracket the game's own load. Loading a save from inside a running
        // game swaps one city for the other within a single tick, so `ready`
        // never turns false between them and Tick alone can't see it.
        public void LoadStarted()
        {
            _loading = true;
            _running = false;
        }

        public void LoadFinished() => _loading = false;

        // Call once per tick. `ready` is whether the game is in play with a
        // city that can be read.
        public CityTick Tick(bool ready)
        {
            if (_loading || !ready)
            {
                _running = false;
                return CityTick.NoCity;
            }
            if (_running) return CityTick.Running;

            _running = true;
            Dir = null;
            return CityTick.JustLoaded;
        }

        // Call before an export writes to `dir`. Moves the folder along when
        // the player renamed the city since the last export of this load; see
        // CityRename for when that is safe. Dir follows a folder that moved
        // right away, so a failure later in the export can't leave it naming
        // a folder that is gone.
        public CityRenameResult FollowRename(string dir, string cityName)
        {
            CityRenameResult result = CityRename.MigrateIfRenamed(Dir, dir, cityName);
            if (result.Outcome == CityRenameOutcome.Migrated) Dir = dir;
            return result;
        }

        // Call once an export has written its snapshot to `dir`.
        public void Exported(string dir) => Dir = dir;
    }
}
