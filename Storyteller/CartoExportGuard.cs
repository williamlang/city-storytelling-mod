using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    public enum CartoGuardVerdict
    {
        Allow,
        // The last export with this exact Carto build and game build started
        // and never returned — the process died inside it.
        CrashedLastTime,
        // Carto's files are older than the game's, and no export has yet
        // returned with this pairing.
        PredatesGame,
    }

    // Decides whether Ghostwriter may call Carto's export without the player
    // asking for it.
    //
    // Carto ships precompiled Burst code that bakes in the game's component
    // layouts. After a game patch, a Carto that hasn't been rebuilt can crash
    // the process natively inside Export — no managed exception, so no
    // try/catch around the call helps. The automatic first export of a new
    // city turned that into "starting a new game crashes".
    //
    // Two signals, both keyed on the pairing of Carto build and game build:
    //   - A marker file written before the call and updated when it returns.
    //     A marker left at "started" means the call killed the process.
    //   - File times. A Carto written before the game was last updated has
    //     not been rebuilt for it. This is a guess (a patch needn't change
    //     any layout Carto reads), so one export that returns clears it.
    //
    // Only automatic exports are held back. The Refresh map button always
    // runs, which is how a player gets past a wrong guess or retries.
    public sealed class CartoExportGuard
    {
        const string Started = "started";
        const string Returned = "returned";

        readonly string _stateFile;
        readonly string _pairing;
        readonly bool _cartoPredatesGame;

        // Pass default(DateTime) for a write time that couldn't be read; the
        // file-time signal is then skipped and only the marker applies.
        public CartoExportGuard(string stateFile, string cartoVersion, DateTime cartoWrittenUtc, DateTime gameWrittenUtc)
        {
            _stateFile = stateFile;
            _pairing = FormattableString.Invariant($"{cartoVersion}|{cartoWrittenUtc.Ticks}|{gameWrittenUtc.Ticks}");
            _cartoPredatesGame = cartoWrittenUtc != default(DateTime)
                && gameWrittenUtc != default(DateTime)
                && cartoWrittenUtc < gameWrittenUtc;
        }

        public CartoGuardVerdict CheckAutomatic()
        {
            string status = ReadStatusForThisPairing();
            if (status == Returned) return CartoGuardVerdict.Allow;
            if (status == Started) return CartoGuardVerdict.CrashedLastTime;
            return _cartoPredatesGame ? CartoGuardVerdict.PredatesGame : CartoGuardVerdict.Allow;
        }

        // Call immediately before invoking Carto's export.
        public void MarkStarted() => Write(Started);

        // Call once Carto's export has returned, whether or not it succeeded:
        // returning at all is what shows this pairing doesn't crash.
        public void MarkReturned() => Write(Returned);

        // Last write time of a file, or default(DateTime) when the path is
        // empty, missing, or unreadable.
        public static DateTime WriteTimeUtc(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return default(DateTime);
                return File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                return default(DateTime);
            }
        }

        // Null when there is no marker, it can't be read, or it was written
        // for a different Carto or game build.
        string ReadStatusForThisPairing()
        {
            try
            {
                if (!File.Exists(_stateFile)) return null;
                JObject state = JObject.Parse(File.ReadAllText(_stateFile));
                if ((string)state["pairing"] != _pairing) return null;
                return (string)state["status"];
            }
            catch
            {
                return null;
            }
        }

        // Best-effort: a marker that can't be written must not stop the export.
        void Write(string status)
        {
            try
            {
                string dir = Path.GetDirectoryName(_stateFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_stateFile, new JObject { ["pairing"] = _pairing, ["status"] = status }.ToString());
            }
            catch
            {
            }
        }
    }
}
