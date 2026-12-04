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
        // order matters where fragments overlap ("waterpumping" is water, not
        // power).
        public static string CivicCategoryFromPrefabName(string prefabName)
        {
            string n = (prefabName ?? "").ToLowerInvariant();
            if (n.Contains("transformer") || n.Contains("power") || n.Contains("substation") || n.Contains("solar") || n.Contains("windturbine") || n.Contains("battery")) return "power";
            if (n.Contains("water") || n.Contains("sewage") || n.Contains("pumping")) return "water";
            if (n.Contains("cemetery") || n.Contains("crematorium") || n.Contains("mortuary") || n.Contains("deathcare")) return "deathcare";
            if (n.Contains("transit") || n.Contains("transport") || n.Contains("bus") || n.Contains("train") || n.Contains("subway") || n.Contains("metro") || n.Contains("depot") || n.Contains("airport") || n.Contains("harbor") || n.Contains("port")) return "transit";
            if (n.Contains("admin") || n.Contains("cityhall") || n.Contains("townhall")) return "administration";
            if (n.Contains("welfare") || n.Contains("shelter")) return "welfare";
            if (n.Contains("telecom") || n.Contains("cell") || n.Contains("internet")) return "telecom";
            if (n.Contains("prison") || n.Contains("jail")) return "prison";
            if (n.Contains("post")) return "postal";
            if (n.Contains("landmark") || n.Contains("signature")) return "landmark";
            return "other";
        }
    }
}
