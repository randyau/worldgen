<!-- AUTO-GENERATED — do not edit. Run: python3 scripts/gen-interface-contracts.py -->

# Interface Contracts Snapshot — events

## SimEvent
**File:** `WorldEngine.Sim/World/SimEvent.cs:9`  
**Kind:** `class`

```csharp
public sealed record SimEvent
{
    public required EventId Id { get; init; }
    public required EventType Type { get; init; }
    public required string TypeName { get; init; }
    public required string Domain { get; init; }
    public required int Year { get; init; }
    public required Season Season { get; init; }
    public required long Tick { get; init; }
    public TileCoord? Location { get; init; }
    public IReadOnlyList<EntityId> PrimaryEntities { get; init; } = Array.Empty<EntityId>();
    public IReadOnlyList<EntityId> SecondaryEntities { get; init; } = Array.Empty<EntityId>();
    public required EventTier TierInvolvement { get; init; }
    public required VerbClass VerbClass { get; init; }
    public required PopulationImpact PopulationImpact { get; init; }
    public required bool IsFirstOfKind { get; init; }
    public required bool IsGodMode { get; init; }
    public long ActorId { get; init; }
    public string? ActorName { get; init; }
    public long CivId { get; init; }
    public string? SettlementName { get; init; }
    public required string PayloadJson { get; init; }
    public float SignificanceScore { get; init; } = 0f;
    public string? GeneratedProse { get; init; }  // V2: LLM generation
}
```

## IHistoryGraphReadOnly
**File:** `WorldEngine.Sim/World/IHistoryGraphReadOnly.cs:8`  
**Kind:** `interface`

```csharp
public interface IHistoryGraphReadOnly
{
    SimEvent? GetEvent(EventId id);
    IEnumerable<SimEvent> GetEventsByYear(int year);
    IEnumerable<SimEvent> GetEventsByYearRange(int fromYear, int toYear);
    IEnumerable<SimEvent> GetHeadlineEvents(int fromYear, int toYear);
    IEnumerable<SimEvent> GetEventsByLocation(TileCoord coord, int radiusWorldTiles = 0);
    IEnumerable<SimEvent> GetCausalPredecessors(EventId eventId);
    IEnumerable<SimEvent> GetCausalSuccessors(EventId eventId);
    IEnumerable<SimEvent> GetCausalChain(EventId eventId, int maxDepth = 10);
    IEnumerable<SimEvent> GetEventsByType(EventType type, int fromYear = 0, int toYear = int.MaxValue);
    IEnumerable<SimEvent> GetEventsByTier(EventTier tier, int fromYear = 0, int toYear = int.MaxValue);
    IEnumerable<SimEvent> GetEventsByVerbClass(VerbClass verbClass, int fromYear = 0, int toYear = int.MaxValue);
    IEnumerable<SimEvent> GetFirstOfKindEvents(int fromYear = 0, int toYear = int.MaxValue);
}
```

## IHistoryQuery
**File:** `WorldEngine.Sim/World/IHistoryQuery.cs:10`  
**Kind:** `interface`

```csharp
public interface IHistoryQuery
{
    CivSummary? GetCivSummary(CivId civId);

    CharacterSummary? GetCharacterSummary(EntityId charId);

    IReadOnlyList<CharacterSummary> GetRulersOfCiv(CivId civId);

    CharacterSummary? GetRulerAtYear(CivId civId, int year);

    IReadOnlyList<SimEvent> GetCivHistory(CivId civId, int startYear, int endYear);

    IReadOnlyList<SimEvent> GetCharacterHistory(EntityId charId);

    IReadOnlyList<SimEvent> GetSignificantEvents(int startYear, int endYear, EventTier minTier);

    IReadOnlyList<ConflictRecord> GetConflictHistory(CivId civA, CivId civB);

    IReadOnlyList<CharacterSummary> FindCharactersByName(string name);

    IReadOnlyList<CivSummary> GetAllCivSummaries();

    IReadOnlyList<(long CauseEventId, SimEvent CauseEvent, string EdgeType)> GetCausalChain(long effectEventId, int maxDepth = 3);

    IReadOnlyList<(SimEvent Event, string LinkToNext)> GetRootCausePath(long eventId);

    IReadOnlyList<(SimEvent Event, int Depth, string LinkKind)> GetConsequences(long eventId, int maxDepth = 4, int maxResults = 50);

    Dictionary<int, int> GetEventCountByDecade(int startYear, int endYear);

    IReadOnlyList<SimEvent> GetTileHistory(TileCoord coord, int maxEvents = 10);
}
```

## EventType
**File:** `WorldEngine.Sim/Core/Enumerations.cs:132`  
**Kind:** `enum`

```csharp
public enum EventType
{
    // Environmental (1000–1099) — locked, never renumber
    VolcanicEruption    = 1001,
    EarthquakeOccurred  = 1002,
    WildfireOccurred    = 1003,
    FloodOccurred       = 1004,
    DroughtBegan        = 1005,
    DroughtEnded        = 1006,
    SeaLevelChanged     = 1007,
    BiomeChanged        = 1008,
    ClimateShifted      = 1009,
    ResourceRecovered   = 1010,
    ImprovementDestroyed        = 1011,  // M16 16.0 — a TileImprovement destroyed by a disaster
    SettlementDamagedByDisaster = 1012,  // M16 16.0 — non-lethal disaster Health damage to a settlement
    BlightBegan                 = 1013,  // M16 16.1 — crop disease struck a settlement
    HarshWinterBegan            = 1014,  // M16 16.1b — global seasonal disaster
    // Beast events (2001–2099) — M2.1
    BeastSpawned        = 2001,
    BeastAwakened       = 2002,
    BeastDied           = 2003,
    BeastSlain          = 2004,
    BeastReproduced     = 2005,
    BeastEncountered    = 2006,
    BeastAttackedChar   = 2007,  // beast attacked a Tier 1 character

    // M2+ character lifecycle (3000-range)
    CharacterBorn           = 3001,
    CharacterDied           = 3002,
    CharacterMarried        = 3003,
    CharacterExiled         = 3004,
    CharacterGrieved        = 3005,  // trusted companion died; character enters grief
    CharacterFlourishing    = 3006,  // Wellbeing crossed +0.7; character is thriving
    CharacterSpiraling      = 3007,  // Wellbeing crossed -0.7; crisis state

    // M2+ character actions (3100-range)
    AllianceFormed          = 3101,
    AllianceBroken          = 3102,
    WarDeclared             = 3103,
    WarEnded                = 3104,
    BattleOccurred          = 3105,
    RivalryFormed           = 3106,
    Negotiated              = 3107,
    ArtworkCreated          = 3108,  // character created something (art, craft, discovery)
    GoalFormed              = 3109,  // notable goal formed (Bond, Avenge, Create)
    GoalResolved            = 3110,  // notable goal achieved or abandoned
    DebtIncurred            = 3111,  // M13 13.2: one character materially aided another, creating an obligation
    DebtForgiven            = 3112,  // M13 13.2: a creditor released a debtor from their obligation
    RivalryPlacated         = 3113,  // M13 13.1: a character appeased a feared rival instead of confronting them
    CharacterDefected       = 3114,  // M13 13.4: a distressed character abandoned their civ for a trusted foreign confidant's
    RivalsReconciled        = 3115,  // M13 13.5: a placated rivalry cooled enough (low Fear, positive Trust) to end outright
    RivalryEscalatedToFeud  = 3116,  // M13 13.5: a rivalry re-declared while already active deepened into a Feud
    CharacterEstranged      = 3117,  // M13 13.5: a married couple's Trust decayed far enough to end the marriage
    OathBroken              = 3118,  // M13 13.5: a debtor warred/raided their own creditor's civ instead of honoring the debt

    // M2+ civilization/settlement (3200-range)
    CivilizationFounded     = 3201,
    CivilizationCollapsed   = 3202,
    SettlementFounded       = 3203,
    SettlementDestroyed     = 3204,
    SuccessionOccurred      = 3205,
    SettlementStraining     = 3206,  // settlement is under food or water shortage
    SettlementConquered     = 3207,  // raiding civ annexed the settlement; survives under new CivId
    TerritoryExpanded       = 3208,
    TerritoryLost           = 3209,
    ImprovementBuilt        = 3210,
    CivTraitAcquired        = 3211,   // civ crossed a threshold and earned a cultural trait
    CivSplintered           = 3212,   // settlement(s) seceded and formed a new civilization (S2 splinter mechanic)

    // M2+ population events (3400-range)
    SettlementGrew          = 3401,
    SettlementShrank        = 3402,
    SettlementAbandoned     = 3403,
    DiseaseOutbreak         = 3404,  // settlement struck by disease; population drains while infected
    DiseaseRecovered        = 3405,  // settlement cleared of infection
    WildlifeRaid            = 3406,  // beast pack attacks settlement; direct population loss
    SuccessionCrisis        = 3407,  // founding ruler died; distant settlements enter instability

    // M2+ Tier 2 character events (3300-range)
    AppointedToRole         = 3301,
    DismissedFromRole       = 3302,
    MerchantTradeCompleted  = 3303,
    ScholarDiscovery        = 3304,
    PhysicianHealed         = 3305,
    CharacterCrystallized   = 3306,
    ArtisanCrafted          = 3307,  // artisan completed a notable piece; exceptional=true in payload marks a masterwork

    // M14 economy events (3500-range) — a fresh range rather than packing more values into the
    // 3300s (highest used there: ArtisanCrafted = 3307), per the M14 deep-review finding
    // (docs/phases/archive/m14_economy_independent_wealth.md). TradePaid (14.1) is the first: a real
    // Wealth transfer from a destination settlement's precious-commodity reserves to a merchant
    // and their home settlement, distinct from the pre-existing MerchantTradeCompleted (which is
    // a silent/notable status-gain marker, not a resource transfer).
    TradePaid               = 3500,
    // M14 14.2 — persistent trade routes / caravan transit (docs/phases/archive/m14_economy_independent_wealth.md).
    // TradeRouteFormed also fires (with Reopened=true in its payload) when a Severed route
    // automatically reopens — see decision in Tier2BehaviorPhase.ReopenRoute rather than a
    // separate event type for that case.
    TradeRouteFormed        = 3501,  // a settlement pair graduated to (or reopened as) a persistent TradeRoute
    TradeRouteSevered       = 3502,  // TradeRoute closed: war between endpoints' civs, a lost endpoint, or sustained caravan losses
    CaravanRaided           = 3503,  // in-transit caravan lost — Cause in payload distinguishes war/disaster/piracy
    // M14 14.3 — goal fulfillment via trade: a CovetArtifact goal-holder bought the coveted
    // artifact from its living Character/Settlement owner (an alternative to the claim-if-Lost
    // path already covered by ArtifactTransferred with Reason="claim").
    ArtifactPurchased       = 3504,
    // M14 14.4 — Guild organizations, treasuries, and civ-level economic ruin
    // (docs/phases/archive/m14_economy_independent_wealth.md decision 9/10, phase-sequence "14.4" entry).
    // A first-time-populated Guild organization forming (or a merchant joining an existing one
    // fires no separate event — see Tier2BehaviorPhase.FormOrJoinGuild's doc comment).
    GuildFormed             = 3505,
    // Decision 9's two treasury commands: any member depositing personal Wealth into their
    // Organization's Treasury (no authority check), and the Leader-only converse.
    TreasuryContribution    = 3506,
    TreasuryWithdrawal      = 3507,
    // Decision 10: a Civilization-kind Organization's Treasury crosses from >=0 into negative.
    // Edge-triggered (fires once per crossing, not every tick it stays negative) — see
    // Organization.TreasuryInsolvencyFlagged and CivTracker.CheckTreasuryInsolvency.
    TreasuryInsolvent       = 3508,
    // War reparations (deep-review finding folded into 14.4): a one-time Wealth transfer from the
    // losing civ's Treasury to the winner's on war resolution (CivTracker.EndWarBetween) — allowed
    // to drive the loser's Treasury negative, which is exactly the TreasuryInsolvent trigger above.
    WarReparationsPaid      = 3509,
    // A Guild's Leader seat changes hands via SuccessionResolver.SelectSuccessor (unmodified —
    // see the M12 audit note this milestone is bound by). Distinct from SuccessionOccurred (civ
    // ruler succession) because SummaryBuilder parses that event's payload
    // assuming civ-specific fields (CivId, RulerOrdinal) that don't apply to a Guild.
    GuildLeadershipTransferred = 3510,

    // M3+ artifacts / religion (6000+/4000+ ranges reserved)
    ArtifactCreated         = 6001,
    ArtifactDestroyed       = 6002,
    ArtifactTransferred     = 6003,  // ownership changed: inheritance, conquest, or claim
    // M17 17.2 — a character standing on a ruin claimed a Lost artifact from it (distinct from
    // the generic ArtifactTransferred so ruin-discovery reads differently from inheritance/conquest).
    ArtifactDiscovered      = 6004,
    ReligionFounded         = 4003,
    ReligionExtinct         = 4004,
    // M15 — a Religion's Leader seat changes hands via SuccessionResolver.SelectSuccessor
    // (unmodified), mirroring GuildLeadershipTransferred.
    ReligiousLeadershipTransferred = 4005,
    // M15 15.1 — a character joins a religion different from (or in addition to their prior lack
    // of) religious affiliation, via the exposure/personal-receptivity conversion roll.
    CharacterConvertedReligion     = 4006,
    // M15 15.2 — a Religion Organization splits: its lowest-Loyalty members (doctrinal-tension
    // proxy) break off under a new leader into a newly-founded sect, mirroring CivSplintered
    // (3212) at the Organization-membership level rather than geography.
    ReligionSchism                 = 4007,
    // M15 15.3 — a heretic (member of a religion other than their civ's enforced state religion)
    // is targeted by persecution: either forced to convert or penalized. Soft consequences only —
    // never violence, never civil war, per roadmap.
    PersecutionOccurred            = 4008,
    // M15 15.4 — pilgrimage: a devout member travels to their religion's HomeSettlementCoord,
    // mirroring SeaVoyageEmbarked/Completed (5101/5102).
    PilgrimageEmbarked             = 4009,
    PilgrimageCompleted            = 4010,
    GodModeDisasterTriggered    = 9001,
    GodModeEntitySpawned        = 9002,
    GodModeCharacterCreated     = 9003,
    GodModeArtifactPlaced       = 9004,
    GodModeCivilizationForced   = 9005,
    GodModeCharacterNudged      = 9006,

    // M4 Phase 1 — Diplomatic emissary events (5000-range)
    EmissaryDispatched          = 5001,  // civ sent an emissary to a known civ
    EmissaryLost                = 5002,  // emissary did not survive the journey
    ReligiousEmissaryArrived    = 5003,  // successful religious mission; awe seeds planted
    CivIntelGathered            = 5004,  // spy emissary returned with intelligence

    // M11 — sea voyage events (5100-range)
    SeaVoyageEmbarked           = 5101,  // character departed a Port on a sea voyage
    SeaVoyageCompleted          = 5102,  // character reached the far shore
    // V2: SeaVoyageLost = 5103 — weather/sea-monster failure hook, not built yet

    // M17 17.0 — land expedition events (5200-range), mirroring SeaVoyage's shape
    LandExpeditionEmbarked      = 5200,  // ruler-delegated character set out for distant land
    LandExpeditionCompleted     = 5201,  // character reached the far frontier and can found a city
    LandExpeditionLost          = 5202,  // character was lost en route (killed; CharacterDied also fires)
    // M17 17.1 — first contact (5200-range continued)
    AncestryFirstContact        = 5203,  // a civ's territory/expedition met a settlement of an ancestry it had never met
    SpeciesFirstEncountered     = 5204,  // a civ's character sighted a beast species for the first time
}
```

<!-- content-hash: b77d1063ae8617ed -->
