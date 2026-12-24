using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Tolerant reads of <cityDir>/settings.json. The agent and the player both
    // edit the file by hand, and the panel reads it inside OnUpdate, so a value
    // of an unexpected type has to read as unset instead of throwing.
    public static class CitySettings
    {
        // Null when there is no city, no file, or the file isn't a JSON object;
        // only the last is worth a warning.
        public static JObject Read(string cityDir, Action<string> warn = null)
        {
            if (string.IsNullOrEmpty(cityDir)) return null;
            string path = Path.Combine(cityDir, "settings.json");
            if (!File.Exists(path)) return null;
            try { return JObject.Parse(File.ReadAllText(path)); }
            catch (Exception ex)
            {
                warn?.Invoke($"Failed to parse settings.json at {path}: {ex.Message}");
                return null;
            }
        }

        // For read-modify-write: false when a file is there but can't be read
        // or isn't a JSON object. Writing over it would throw away every key
        // the caller doesn't know about. A missing file gives an empty object.
        public static bool TryReadForUpdate(string cityDir, out JObject settings, out string error)
        {
            settings = null;
            error = null;
            string path = Path.Combine(cityDir, "settings.json");
            try
            {
                settings = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // Only `true` or `"true"` counts.
        public static bool IsBootstrapped(JObject settings)
        {
            JToken token = settings?["bootstrapped"];
            if (token == null) return false;
            if (token.Type == JTokenType.Boolean) return token.Value<bool>();
            return token.Type == JTokenType.String && token.Value<string>() == "true";
        }

        // The value when it is a JSON string, otherwise null.
        public static string GetString(JObject settings, string key)
        {
            JToken token = settings?[key];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }
    }
}
