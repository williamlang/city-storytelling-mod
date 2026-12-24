# 09 — Peer-mod bridges

Three static classes connect the mod to other people's mods without a compile-time reference: `ElectionsBridge` and `InfoLoomBridge` read state into the snapshot, `CustomChirpsBridge` posts messages to the in-game Chirper. Output shapes are in [06](06-snapshot-schema.md); `PoliticsSummary` is in [08](08-snapshot-diff.md). The Carto bridge follows the same pattern and is in [10](10-carto-export.md).

Files: `Storyteller/ElectionsBridge.cs`, `Storyteller/InfoLoomBridge.cs`, `Storyteller/CustomChirpsBridge.cs`, namespace `CityStoryMod.Storyteller`. None is unit-tested.

| Peer mod | Assembly | Paradox Mods id | Used for |
|---|---|---|---|
| Elections (ruzbeh0) | `Elections` | 146816 | `politics`, `diff.politics` |
| InfoLoom (bruceyboy24804) | `InfoLoomTwo` | 91433 | `trade`, `labor` |
| Custom Chirps (CleyraMods) | `CustomChirps` | 121812 | posting chirps |

Member names below were checked against Elections 1.0.0.0 (build 146816_7), InfoLoomTwo (build 91433_49) and CustomChirps (build 121812_9).

## Shared pattern

Everything is resolved by name at run time, so this mod's DLL keeps working when a peer mod is rebuilt, updated or absent.

**Detection.** `EnsureResolved` runs at the top of every public member:

1. If already resolved, return.
2. If `GameManager.instance?.modManager` is null, return *without* marking as resolved. An early call during loading must not record "absent" for the whole session.
3. Enumerate the mod manager as `ModManager.ModInfo`, read `mod.asset?.assembly` (skip entries where that throws), and take the first assembly whose `GetName().Name` equals the peer's assembly name, ordinal.
4. Resolve the types the bridge needs, set availability, mark as resolved. The result holds until the game restarts.
5. An exception is logged as an error, and the bridge is marked resolved and unavailable.

Match on the assembly name, not `ModInfo.name`: for subscribed mods the latter is the download folder, such as `146816_42`.

**Public state.** `public static bool IsAvailable { get; }` and `public static string Version { get; }` (the peer's assembly version, or null).

**Logging.** One info line when the peer is absent or detected, one warning when it is present but expected types are missing.

**Drift.** A missing method, property or field gives a default (0, false, null) for that value and never throws.

## ElectionsBridge

```csharp
public static class ElectionsBridge
{
    public static bool IsAvailable { get; }
    public static string Version { get; }
    public sealed class Reading { public object Block; public PoliticsSummary Diffable; }
    public static Reading TryRead(EntityManager em, Func<Entity, string> resolveName, ILog log);
}
```

`resolveName` is `NameSystem.GetRenderedLabelName`, passed in by the caller. `Block` becomes `snapshot.politics`; `Diffable` feeds the diff.

### Resolution

| Name | Kind | If missing |
|---|---|---|
| `Elections.Components.ElectionState` | struct, `IComponentData` | bridge unavailable |
| `ActiveCandidateCount` | public int property on it | 0 candidates |
| `Elections.Models.ElectionLegislationType` | enum | empty `legislation` |

### Reading

The whole election is one singleton component. `TryRead` creates a query with `em.CreateEntityQuery(ComponentType.ReadOnly(stateType))`, returns null if it is empty, reads the first entity's component as a boxed value, and disposes the query in a `finally`. The generic `EntityManager.GetComponentData<T>(Entity)` is found by reflection (one parameter of type `Entity`) and closed over the state type. Any exception logs a warning and returns null.

Read through the struct's accessor methods where one exists, and through public fields only where none does. Why: the author changes the field layout between versions (layout 25 in the checked build) but keeps the accessors.

Methods (looked up by name and parameter count, cached):

| Method | Returns |
|---|---|
| `GetPartyName(int)` | string |
| `GetPartyColor(int)`, `GetPartyReputation(int)`, `GetPartyConsecutiveTerms(int)`, `GetPartyWins(int)` | int |
| `GetPartyTagId(int party, int slot)` | int |
| `GetCandidate(int)` | `Entity` |
| `GetCandidatePartyIndex(int)`, `GetCandidateTagId(int)`, `GetCandidateAge(int)`, `GetCandidateEducation(int)`, `GetCandidateWorkType(int)`, `GetCandidateWealth(int)`, `GetCandidateSupportModifierPercent(int)`, `GetCandidateDonation(int)`, `GetCandidatePollVotes(int)`, `GetCandidateVotes(int)`, `GetCandidateCorruptionRiskSteps(int)` | int |
| `GetCandidateNegativeSoftened(int)` | bool |
| `HasLegislation(ElectionLegislationType)` | bool |

Fields:

| Type | Names |
|---|---|
| enum `ElectionCampaignStage` | `stage` |
| int | `selectionYear`, `selectionMonth`, `pollYear`, `pollMonth`, `electionYear`, `electionMonth`, `mayorTermYear`, `mayorPartyIndex`, `mayorTagId`, `mayorEffectTermYear`, `mayorBribeTotal`, `pollUndecided`, `victoryPartyWinnerIndex`, `voteRequests`, `voteArrivals`, `outgoingMayorBribeTotal` |
| bool | `acceleratedCycle`, `runoffActive`, `strictVotingIdLawPassed` |
| `Entity` | `mayor`, `outgoingMayor`, `voteTamperingCandidate`, `corruptionInvestigationMayor` |

### Mapping

| Output | Source |
|---|---|
| `source`, `mod_version` | `"Elections"`, `Version` |
| `stage` | enum name, `"None"` if the field is missing |
| `accelerated_cycle`, `runoff_active` | fields of the same name |
| `schedule.selection`, `.poll`, `.election` | the year and month pairs, as below |
| `schedule.mayor_term_year` | `mayorTermYear` |
| `mayor` | null when `mayor` is `Entity.Null`; else `resolveName(mayor)`, `mayorPartyIndex`, `GetPartyName(mayorPartyIndex)`, tag of `mayorTagId`, `mayorEffectTermYear`, `mayorBribeTotal` |
| `parties` | slots 0–3 with a non-blank `GetPartyName(i)` |
| `candidates` | `i` from 0 to `ActiveCandidateCount - 1`, skipping `Entity.Null`; `party` is `GetPartyName(party_index)`, or null when `parties` is empty. Elections returns a default name for an unnamed slot, so that takes a missing accessor |
| `poll_undecided` | `pollUndecided` |
| `result.winner_index` | `victoryPartyWinnerIndex`, or null when negative or the field is missing |
| `result.winner_name` | name of `GetCandidate(winner index)`, else null |
| `result.turnout_requests`, `.turnout_arrivals` | `voteRequests`, `voteArrivals` |
| `result.outgoing_mayor`, `.outgoing_mayor_bribe_total` | name of `outgoingMayor`, `outgoingMayorBribeTotal` |
| `legislation` | enum names, in enum order, for which `HasLegislation` is true |
| `integrity.mayor_bribe_total`, `.strict_voting_id_law_passed` | `mayorBribeTotal`, `strictVotingIdLawPassed` |
| `integrity.vote_tampering_active`, `.corruption_investigation_active` | `voteTamperingCandidate` or `corruptionInvestigationMayor` is not `Entity.Null` |

- Year and month: null when the year is 0 or less, else `YYYY-MM` with the month at least 1.
- Color: `#` plus six lower-case hex digits of `rgb & 0xFFFFFF`; null when the value is 0.
- Names: null for `Entity.Null`.

`Diffable`: `Present = true`, `Stage`, `MayorName`, `MayorPartyIndex`, `ElectionYear`, `ElectionMonth`, `RunoffActive`, `WinnerIndex` (-1 when unset), `WinnerName`, from the same values.

Known enum values: `ElectionCampaignStage` is `None`, `CandidatesSelected`, `PollReleased`, `Voting`. `ElectionLegislationType` is `VoterIdentification`, `PropertyOwnerBallotNotification`, `YouthCivicRegistration`, `NeighborhoodAccessVoting`, `ContinuityOfGovernance`.

### Labels

The peer mod's own labels go through its localization, so the bridge has its own English tables.

| Value | Labels, from index 0 | Out of range |
|---|---|---|
| education | `Uneducated`, `Poorly Educated`, `Educated`, `Well Educated`, `Highly Educated` | null |
| wealth | `Struggling`, `Modest income`, `Middle income`, `Comfortable`, `Wealthy` | null |
| age band | `Child`, `Teen`, `Adult`, `Elderly` | null |

`work` is a threshold: 30 or more is `Student`, 10 or more is `Working`, anything lower is `Non-working`.

Tag ids start at 1. 0 or less is null; an id past the end of the table is `tag-#<id>`.

Candidate tags: 1 `Corrupt`, 2 `Honest`, 3 `Humble Beginnings`, 4 `Controversial Past`, 5 `Scientist`, 6 `Frugal`, 7 `Lavish`, 8 `Grassroots`, 9 `Fundraiser`, 10 `Poor Speaker`, 11 `Charismatic`, 12 `Union Organizer`, 13 `Student Favorite`, 14 `Elder Statesperson`, 15 `Young Reformer`, 16 `Technocrat`, 17 `Populist`, 18 `Elite Connections`, 19 `Transit Advocate`, 20 `Motorist Advocate`, 21 `Law and Order`, 22 `Environmentalist`, 23 `Business Friendly`, 24 `Neighborhood Champion`, 25 `Polarizing`, 26 `Revolutionary`, 27 `Cautious`.

Party tags (three slots per party, empty slots left out): 1 `Civic Trust`, 2 `Reform Slate`, 3 `Organized Machine`, 4 `Transit Coalition`, 5 `Civil Liberties`, 6 `Local Roots`, 7 `Pragmatic`, 8 `Student Outreach`, 9 `Jobs Focused`, 10 `Business Friendly`, 11 `Unproven`, 12 `Ideological`, 13 `Divided`, 14 `Old Guard`, 15 `Overconfident`, 16 `Complacent`, 17 `Elitist`, 18 `Scandal Prone`, 19 `Disorganized`, 20 `Out of Touch`.

## InfoLoomBridge

```csharp
public static class InfoLoomBridge
{
    public static bool IsAvailable { get; }
    public static string Version { get; }
    public sealed class Reading { public object Trade; public object Labor; }
    public static Reading TryRead(World world, ILog log);
}
```

### Resolution

| Type | Used for |
|---|---|
| `InfoLoomTwo.Systems.TradeCostData.TradeCostsSystem` | `trade` |
| `InfoLoomTwo.Systems.WorkforceData.WorkforceSystem` | `labor.workforce` |
| `InfoLoomTwo.Systems.DemographicsData.Demographics` | `labor.age_distribution` |

The bridge is available when the trade or the workforce type resolves. A type that doesn't resolve leaves its part null.

System instances come from `World.GetExistingSystemManaged<T>()`, called by reflection, so nothing is created on InfoLoom's behalf. InfoLoom registers its systems in the same world.

### Forced recalculation

InfoLoom's systems only update while their own panel is open, so a cold read returns zeros or old values. Before reading, call the public method that recalculates and completes its jobs in the same call:

| System | Method | Then read |
|---|---|---|
| `TradeCostsSystem` | `UpdateAllTradeCosts()` | `GetSortedResourceTradeCosts()` |
| `WorkforceSystem` | `RecalculateNow()` | field `m_Results` |
| `Demographics` | `UpdateDemographics()` | fields `m_LifecycleDetails`, `m_Totals` |

The last two have a public `Entity SelectedDistrict` property, set by the player in InfoLoom's panel. Save it, set `Entity.Null` (city-wide), recalculate, read, and restore it in a `finally`, so a throwing recalculation or read leaves the player's selection as it was.

The result fields are public `NativeArray<T>`. Read them through the boxed value as `IEnumerable`, after checking `IsCreated`; a disposed array reads as null.

### Failure handling

`TryRead` returns null when the bridge is unavailable, `world` is null, or both parts are null. Trade and labor are built in separate try blocks that log a warning. If `UpdateAllTradeCosts` throws, the existing values are still read. If recalculating or reading the workforce or demographics arrays throws, that part is null.

With a null reading, or a null `Trade`, the snapshot uses `{ imports: [], exports: [] }`.

### Mapping

Row members are looked up as a public property, then a public field; a missing one is 0.

**Trade.** Each row has `Resource` (string), `BuyCost`, `SellCost`, `ImportAmount`, `ExportAmount` (floats). Skip rows with an empty resource. A row is an import when `ImportAmount >= 1` and an export when `ExportAmount >= 1`; it can be both. `amount_per_day` is rounded to an int. The cost goes through `TradePrice.Clean`: 6 decimals, or null unless it is above 0 and below 1e30. Each list is sorted by amount, descending, and the counts of rows and priced rows are logged.

`BuyCost` and `SellCost` are what `Game.Simulation.TradeSystem.GetBestTradePriceAmongTypes` returns: a per-unit price from the resource's weight, the transport type and the city's trade balance, far below 1. The system's price cache is not saved, so it holds 0 until the simulation has run after a load, and it returns `float.MaxValue` when the selected transport types match nothing.

**Workforce.** `m_Results` has six rows: `Uneducated`, `PoorlyEducated`, `Educated`, `WellEducated`, `HighlyEducated`, `Totals`. The last becomes `totals`; the others go into `by_education_level`.

| Key | Member |
|---|---|
| `total` | `Total` |
| `employed` | `Worker` |
| `unemployed` | `Unemployed` |
| `unemployment_rate` | `UnemploymentRate`, 1 decimal |
| `employable` | `Employable` |
| `commuting_out` | `Outside` |
| `underemployed` | `Under` |
| `homeless` | `Homeless` |

**Age bands.** `m_LifecycleDetails` has four rows: `Child`, `Teen`, `Adult`, `Elderly`. `total` = `Total`, `working` = `Work`, `students` = `School1` + `School2` + `School3` + `School4`, `unemployed` = `Unemployed`, `retired` = `Retired`; education from `Uneducated`, `PoorlyEducated`, `Educated`, `WellEducated`, `HighlyEducated`.

**Totals.** `m_Totals` is an int array, used when it has at least 10 entries:

| Index | Key | Index | Key |
|---|---|---|---|
| 0 | `all_citizens` | 5 | `workers` |
| 1 | `locals` | 6 | `oldest_citizen_age_days` |
| 2 | `tourists` | 7 | `moving_away` |
| 3 | `commuters` | 8 | `dead` |
| 4 | `students` | 9 | `homeless` |

`age_distribution` is null when there are no bands and no totals; `labor` is null when both halves are. Both `trade` and `labor` start with `source: "InfoLoomTwo"` and `mod_version`.

Why the systems and not InfoLoom's CSV export: that export runs only from a button in InfoLoom's settings, per data type, and deletes its own files.

## CustomChirpsBridge

```csharp
public static class CustomChirpsBridge
{
    public static bool IsAvailable { get; }
    public static string Version { get; }
    public static IReadOnlyList<string> DepartmentNames { get; }   // empty when unavailable
    public static bool PostChirp(string text, string department, string senderName,
        out string resolvedDepartment, out string error);
}
```

### Resolution

| Name | Kind |
|---|---|
| `CustomChirps.Systems.CustomChirpApiSystem` | class |
| `CustomChirps.Systems.DepartmentAccount` | enum |
| `PostChirp(string text, DepartmentAccount dept, Entity targetEntity, string customSenderName)` | public static method on the class |

All three are required. The method must match on name and all four parameter types, so that a later overload is never picked up by accident.

`DepartmentAccount` values: `Electricity`, `FireRescue`, `Roads`, `Water`, `Communications`, `Police`, `PropertyAssessmentOffice`, `Post`, `BusinessNews`, `CensusBureau`, `ParkAndRec`, `EnvironmentalProtectionAgency`, `Healthcare`, `LivingStandardsAssociation`, `Garbage`, `TourismBoard`, `Transportation`, `Education`.

### Posting

1. Unavailable: return false with error `Custom Chirps not installed`.
2. Blank text: return false with error `empty chirp text`.
3. Department: trimmed, parsed case-insensitively. Blank or unknown falls back to `BusinessNews`. `resolvedDepartment` is the enum name actually used.
4. Sender: trimmed; blank becomes null, which lets Custom Chirps show the department's own name.
5. Call `PostChirp` with the trimmed text and `Entity.Null` as the target, and return true. The peer method only adds to a thread-safe queue, so true means accepted, not shown.
6. On an exception return false, with the inner exception's message as `error`.

Chirps have no clickable target, because the agent has no way to name a game entity.

The caller, `ChirpRequests`, owns the request file, the limit of 6 per pass and the results file ([04](04-export-system.md)). Whether to post at all is the agent's decision, tied to `"customchirps"` in the city's `integrations[]`; the mod posts whatever it is asked to.

## Known issues

- **Tag tables go stale silently.** New tags show as `tag-#<id>`. A renumbered tag would show the wrong label.
