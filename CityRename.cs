using System;
using System.IO;

namespace CityStoryMod
{
    public enum CityRenameOutcome
    {
        // Nothing to do: same folder as last export, or no previous folder.
        NotARename,

        // The previous folder was moved to the new name.
        Migrated,

        // The move was attempted and threw; see CityRenameResult.Error. Both
        // names may now exist on disk.
        MoveFailed,

        // A folder already exists under the new name, so nothing was moved.
        TargetExists,
    }

    public struct CityRenameResult
    {
        public CityRenameOutcome Outcome;
        public Exception Error;   // set only for MoveFailed
    }

    // Carries a city's folder along when the player renames the city in-game.
    // A city's folder is named after the city, so without this a rename would
    // strand its canon, snapshots and Carto state under the old name.
    public static class CityRename
    {
        // previousDir is the folder the last export of this loaded game wrote
        // to (null on the first export after a load); dir is where the current
        // one will go. Never pass the folder of a city that was loaded before:
        // it would be moved to the new city's name. LoadedCity guarantees that.
        // An empty city name is a placeholder, never a rename.
        //
        // The folder is only moved when the target doesn't exist. If it does,
        // both are left alone: better to surprise the player with a warning
        // than silently destroy a folder's worth of canon.
        public static CityRenameResult MigrateIfRenamed(
            string previousDir, string dir, string cityName)
        {
            bool sameDir = !string.IsNullOrEmpty(previousDir)
                           && string.Equals(previousDir, dir, StringComparison.OrdinalIgnoreCase);
            if (sameDir
                || string.IsNullOrEmpty(previousDir)
                || !Directory.Exists(previousDir)
                || string.IsNullOrWhiteSpace(cityName))
            {
                return new CityRenameResult { Outcome = CityRenameOutcome.NotARename };
            }

            if (Directory.Exists(dir))
                return new CityRenameResult { Outcome = CityRenameOutcome.TargetExists };

            try
            {
                Directory.Move(previousDir, dir);
                return new CityRenameResult { Outcome = CityRenameOutcome.Migrated };
            }
            catch (Exception ex)
            {
                return new CityRenameResult { Outcome = CityRenameOutcome.MoveFailed, Error = ex };
            }
        }
    }
}
