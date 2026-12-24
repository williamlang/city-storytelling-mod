using System;
using System.Collections.Generic;

namespace CityStoryMod.Snapshot
{
    // Maps raw game values to the string labels the snapshot uses. Kept free
    // of game types so the mappings can be unit-tested.
    public static class SnapshotLabels
    {
        // SchoolData.m_EducationLevel → CS2's three education tiers, matching how
        // the game pools school capacity: elementary, secondary (high school),
        // and higher_education (college + university share a pool). Observed
        // m_EducationLevel values: 1 = elementary, 2 = high school, and
        // college/university assets report 3+ (vanilla up to 4; some building
        // packs use 5). So anything ≥ 3 is higher_education. The raw
        // `education_level` byte is also emitted per school, so this label is a
        // convenience grouping, not the source of truth.
        public static string SchoolTier(int level) => level switch
        {
            <= 1 => "elementary",
            2 => "secondary",
            _ => "higher_education",
        };

        // Citizen.GetEducationLevel() → the snapshot's education label.
        public static string CitizenEducation(int level) => level switch
        {
            1 => "poorly_educated",
            2 => "educated",
            3 => "well_educated",
            4 => "highly_educated",
            _ => "uneducated",
        };

        // Coarse category for a civic building from its prefab name. The
        // fallback for services that have no marker component to check; the
        // order matters where a name has words of several categories
        // ("HydroPowerWaterDam" is power, not water).
        //
        // Matches whole words, not fragments: "Sports" is not a port and
        // "Business" is not a bus.
        public static string CivicCategoryFromPrefabName(string prefabName)
        {
            List<string> words = SplitWords(prefabName);
            foreach ((string category, string[] keywords) in CivicKeywords)
            {
                for (int i = 0; i < words.Count; i++)
                {
                    // Names disagree on where compounds are split ("CityHall",
                    // "Cityhall"; "WasteWater", "Wastewater"), so try each word
                    // joined to the next one as well.
                    string joined = i + 1 < words.Count ? words[i] + words[i + 1] : null;
                    foreach (string keyword in keywords)
                    {
                        if (IsWordFor(words[i], keyword)) return category;
                        if (joined != null && IsWordFor(joined, keyword)) return category;
                    }
                }
            }
            return "other";
        }

        static readonly (string category, string[] keywords)[] CivicKeywords =
        {
            ("power", new[] { "transformer", "power", "hydropower", "substation", "solar", "windturbine", "battery", "batteries" }),
            ("water", new[] { "water", "wastewater", "groundwater", "stormwater", "sewage", "pumping" }),
            ("deathcare", new[] { "cemetery", "cemeteries", "crematorium", "mortuary", "deathcare" }),
            ("transit", new[] { "transit", "transport", "transportation", "bus", "train", "subway", "metro", "depot", "airport", "heliport", "seaport", "spaceport", "harbor", "port" }),
            ("administration", new[] { "admin", "administration", "administrative", "cityhall", "townhall" }),
            ("welfare", new[] { "welfare", "shelter" }),
            ("telecom", new[] { "telecom", "telecommunication", "cell", "cellular", "internet" }),
            ("prison", new[] { "prison", "jail" }),
            ("postal", new[] { "post", "postal" }),
            ("landmark", new[] { "landmark", "signature" }),
        };

        // What may follow a keyword inside one word: a plural, or the kind of
        // building in a compound written without capitals ("busstation").
        static readonly string[] CompoundEndings =
        {
            "s", "es", "station", "depot", "stop", "terminal", "yard", "line",
            "plant", "farm", "tower", "office",
        };

        static bool IsWordFor(string word, string keyword)
        {
            if (!word.StartsWith(keyword, StringComparison.Ordinal)) return false;
            if (word.Length == keyword.Length) return true;
            string rest = word.Substring(keyword.Length);
            return Array.IndexOf(CompoundEndings, rest) >= 0;
        }

        // Lower-cased words of a prefab name. A word ends at anything that
        // isn't a letter, before a capital that follows a small letter
        // ("BusDepot"), and before the last capital of a run that leads into a
        // small letter ("USBusDepot").
        static List<string> SplitWords(string name)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(name)) return words;

            int start = -1;
            for (int i = 0; i <= name.Length; i++)
            {
                bool letter = i < name.Length && char.IsLetter(name[i]);
                bool boundary = !letter
                    || (start >= 0 && char.IsUpper(name[i])
                        && (!char.IsUpper(name[i - 1])
                            || (i + 1 < name.Length && char.IsLower(name[i + 1]))));
                if (boundary && start >= 0)
                {
                    words.Add(name.Substring(start, i - start).ToLowerInvariant());
                    start = -1;
                }
                if (letter && start < 0) start = i;
            }
            return words;
        }
    }
}
