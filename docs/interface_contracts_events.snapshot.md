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

    Dictionary<int, int> GetEventCountByDecade(int startYear, int endYear);

    IReadOnlyList<SimEvent> GetTileHistory(TileCoord coord, int maxEvents = 10);
}
```

## EventType
**File:** `WorldEngine.Sim/Core/Enumerations.cs:92`  
**Kind:** `enum`

```csharp
public enum PopulationImpact
{
    None = 0, Minor = 1, Moderate = 2, Major = 3, Catastrophic = 4
}
```

<!-- content-hash: fa4c8bca2c27cf08 -->
