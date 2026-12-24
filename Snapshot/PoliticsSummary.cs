namespace CityStoryMod.Snapshot
{
    // Slim, comparable summary of the Elections peer mod's state — kept
    // between exports so the diff block can surface transitions (stage
    // change, election concluded, new mayor) without re-reading the previous
    // snapshot file. Filled by ElectionsBridge.
    public struct PoliticsSummary
    {
        public bool Present;
        public string Stage;
        public string MayorName;
        public int MayorPartyIndex;
        public int ElectionYear;
        public int ElectionMonth;
        public bool RunoffActive;   // no majority: the date is now the runoff's
        public int WinnerIndex;     // victoryPartyWinnerIndex, -1 when unset
        public string WinnerName;
    }
}
