using System;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using CityStoryMod.Storyteller;
using CityStoryMod.Systems;
using Game;
using Game.Modding;
using Game.SceneFlow;

namespace CityStoryMod
{
    public class Mod : IMod
    {
        public static readonly ILog Log = LogManager
            .GetLogger(nameof(CityStoryMod))
            .SetShowsErrorsInUI(true);

        public static Settings Settings { get; private set; }
        public static StorytellerDispatcher Storyteller { get; private set; }

        // Which loaded game we are looking at. ExportSystem drives it.
        public static readonly LoadedCity City = new LoadedCity();

        // The loaded city's folder, and the only way other code should find it.
        // Null until the first successful export after a save load, which every
        // reader has to treat as "no city yet". Settings' Open Story Folder
        // button uses this so the player lands in the right per-city folder when
        // they click it mid-game.
        public static string LastExportedCityDir => City.Dir;

        // Set once when the mod loads (CS2 launch). Every snapshot in this play session
        // carries this id so the storytelling agent can bucket snapshots without inferring
        // session boundaries from time gaps.
        public static string SessionId { get; private set; }
        public static DateTime SessionStartedAtUtc { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            SessionStartedAtUtc = DateTime.UtcNow;
            SessionId = FormattableString.Invariant($"session-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

            Settings = new Settings(this);
            Settings.RegisterInOptionsUI();
            AssetDatabase.global.LoadSettings(nameof(CityStoryMod), Settings, new Settings(this));
            // Never start a session with the API key revealed — masked is the
            // safe default for streams/screenshots. The player re-reveals per
            // session via the Options toggle. See Settings.RevealApiKey.
            Settings.RevealApiKey = false;

            Storyteller = new StorytellerDispatcher(Log);

            GameManager.instance.localizationManager.AddSource("en-US", new Locale(Locale.EnglishEntries()));

            updateSystem.UpdateBefore<ExportSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<PromptUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<ActiveEventsSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<CameraNavSystem>(SystemUpdatePhase.UIUpdate);

            Log.Info($"CityStoryMod loaded. session_id={SessionId}");
        }

        public void OnDispose()
        {
            Storyteller?.Shutdown();
            Storyteller = null;

            Settings?.UnregisterInOptionsUI();
            Settings = null;

            Log.Info("CityStoryMod disposed.");
        }
    }
}
