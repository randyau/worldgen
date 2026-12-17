using System.Text.Json.Serialization;
using WorldEngine.Sim.Entities.Characters;

namespace WorldEngine.Sim.Persistence;

// ─── JSON source-gen context ──────────────────────────────────────────────────
[JsonSerializable(typeof(WorldStateDto))]
[JsonSerializable(typeof(MetaDto))]
[JsonSerializable(typeof(CivContactDto))]
[JsonSerializable(typeof(PendingEmissaryDto))]
internal partial class WorldStateSerializerContext : JsonSerializerContext { }

// ─── Meta ─────────────────────────────────────────────────────────────────────
/// <summary>Lightweight save metadata written to meta.json. Checked on load for version compat.</summary>
public sealed record MetaDto(
    string FormatVersion,
    int    Seed,
    int    WidthKm,
    int    HeightKm,
    int    TileWidthKm,
    int    SavedYear,
    long   SavedTick);

// ─── Root state ───────────────────────────────────────────────────────────────
/// <summary>Full serializable mirror of WorldState. Saved to state.bin as UTF-8 JSON.</summary>
public sealed record WorldStateDto(
    // World config (needed to regenerate TileGrid on load)
    int  Seed,
    int  WidthKm,
    int  HeightKm,
    int  TileWidthKm,

    // Time
    int  CurrentYear,
    int  CurrentSeason,     // (int)Season
    long CurrentTick,

    // Environmental drift
    float GlobalTemperatureAnomaly,
    float SecularTemperatureAnomaly,
    float CurrentSeaLevel,
    float GlobalPrecipitationMultiplier,
    float StormCorridorNormalizedLat,
    float StormCorridorHalfWidth,
    float MonsoonIntensityMultiplier,
    float VolcanicActivityMultiplier,
    int HarshWinterTicksRemaining,

    // Civ id counter
    int NextCivId,

    // ── Collections ──────────────────────────────────────────────────────────
    // Dictionary keys that are TileCoord use "x,y" format
    // Dictionary keys that are CivId use the int value as string
    Dictionary<string, List<ResourceDepositDto>>    ResourceRegistry,
    Dictionary<string, List<ActiveDisasterDto>>     ActiveTileDisasters,
    List<ActiveDroughtDto>                          ActiveDroughts,
    List<CivilizationDto>                           Civilizations,
    Dictionary<string, SettlementStubDto>           Settlements,
    Dictionary<string, RuinRecordDto>               Ruins,
    Dictionary<string, string>                      TerritoryMap,
    Dictionary<string, TileImprovementDto>          ImprovementMap,
    List<EntityDto>                                 Entities,
    List<RelationshipEdgeDto>                       Relationships,
    Dictionary<string, int>                         NameOrdinals,
    List<long>                                      ActiveFounders,
    List<BeastEmergenceEntryDto>                    BeastEmergenceSchedule,
    // M12 Organization layer (see docs/phases/archive/m12_organization_model.md)
    List<OrganizationDto>                           Organizations,
    int                                              NextOrganizationId,
    // DECISION: renamed from WatchedCharacterId now that Watch is polymorphic (Character/Beast/...).
    // This is a local dev save format with no shipped compatibility contract, so the field is
    // renamed/retyped directly rather than adding a migration shim for old saves.
    long?                                           WatchedEntityId,
    int?                                            WatchedEntityKind,
    List<PendingEmissaryDto>                        PendingEmissaries,
    // M14 14.0 — Wealth substrate (see docs/phases/archive/m14_economy_independent_wealth.md).
    // Appended at the end with defaults: this is a local dev save format with no shipped
    // compatibility contract (same convention as WatchedEntityId above).
    float                                            GlobalPriceIndex = 0.5f,
    List<WealthDropDto>?                             WealthDrops = null,
    // M14 14.2 — persistent trade routes / caravan transit (see docs/phases/archive/m14_economy_independent_wealth.md).
    // Appended at the end with defaults, same local-dev-save convention as WatchedEntityId above.
    List<TradeRouteDto>?                             TradeRoutes = null,
    Dictionary<string, int>?                         TradeRouteFormationProgress = null,
    // M17 — artifacts (M5) were never persisted before this; appended at the end with a default,
    // same local-dev-save convention as WatchedEntityId above.
    List<ArtifactDto>?                               Artifacts = null,
    // Added in format 3.7. All default so older saves still load.
    // Tiles: raw TileData, row-major. The sim changes tiles, so the seed alone cannot rebuild them.
    byte[]?                                          Tiles = null,
    int                                              LastAnnualTickYear = 0,
    long?                                            NextArtifactId = null,
    // Added in format 3.8: the sim owns event ids.
    long?                                            NextEventId = null,
    Dictionary<string, long>?                        OriginEvents = null,
    long                                             HarshWinterEventId = 0
);

// ─── Environment ──────────────────────────────────────────────────────────────
public sealed record ResourceDepositDto(string DepositType, byte Quality, byte Depth);

public sealed record ActiveDisasterDto(
    int   DisasterType,   // (int)DisasterType
    float Intensity,
    int   TicksRemaining,
    long  OriginEventId);

public sealed record ActiveDroughtDto(
    int   LatitudeBandIndex,
    int   AffectedBiome,   // (int)BiomeType
    float Intensity,
    int   SeasonsRemaining,
    long  OriginEventId);

// ─── Civilization ─────────────────────────────────────────────────────────────
public sealed record CivilizationDto(
    int    Id,
    string Name,
    long   FounderId,
    long   RulerId,
    int?   OrgId,            // M12: links to Organizations[i].Id, see docs/phases/archive/m12_organization_model.md
    string CapitalTile,     // "x,y"
    int    FoundedYear,
    bool   IsCollapsed,
    int    CollapseYear,
    int    LastSettlementFoundedYear,
    int    SettlementCount,
    int    ColonyCount,
    int    TotalPopulation,
    int    SuccessionCrisisEndYear,
    int    RulerCount,
    int    TotalWarsInitiated,
    int    TotalSuccessions,
    int    TotalSettlementsFounded,
    int    NearCollapseCount,
    int    TotalScholarDiscoveries,
    List<long>                       Members,
    Dictionary<string, float>        BorderTension,
    Dictionary<string, int>          WarsAgainst,
    Dictionary<string, int>          PeaceTreaties,
    Dictionary<string, int>          WarHistory,
    List<string>                     CulturalTraits,
    Dictionary<string, List<string>> CityTerritories,
    CulturalProfileDto?              CulturalProfile,
    // M4 Phase 1 — civ awareness
    Dictionary<string, CivContactDto> KnownCivs,
    Dictionary<string, int>           ActiveEmissaryCountByTarget,
    // M4 Phase 2 — war campaigns
    Dictionary<string, int>           WarBattleWins,
    // M17 17.1 — first contact
    List<string>? KnownAncestries = null,
    List<string>? KnownSpecies = null,
    // Added in format 3.8: event ids of the declarations behind each active war.
    Dictionary<string, long>? WarDeclaredEvents = null,
    List<CauseEntryDto>? Causes = null);

public sealed record CauseEntryDto(long Event, int Category, float Weight, int Year);

// ─── Organization (M12) ────────────────────────────────────────────────────────
// CivId defaults to 0 (CivId.None) so pre-M15.9 saves, which did not persist it, still load.
public sealed record MembershipDto(long CharacterId, int Role, float Loyalty, int CivId = 0);

public sealed record OrganizationDto(
    int    Id,
    int    Kind,        // (int)OrganizationKind
    string Name,
    long   LeaderId,
    int    FoundedYear,
    List<MembershipDto>     Members,
    List<int>                Allies,
    // M14 14.0 (decision 10) — real stored treasury balance + founding-time settlement anchor.
    float                     Treasury = 0f,
    string?                   HomeSettlementCoord = null,
    // M14 14.4 — TreasuryInsolvent edge-trigger latch (see Organization.TreasuryInsolvencyFlagged).
    bool                      TreasuryInsolvencyFlagged = false,
    // M15 15.0 — religion extinction latch and the archetype a Religion was founded from.
    // Both default so pre-M15 saves load unchanged (an old save's religions are, correctly,
    // neither extinct nor archetype-bearing).
    bool                      IsExtinct = false,
    string                    ReligionArchetypeId = "",
    // Added in format 3.8: the event that emptied the leader seat.
    long                      VacatedByEventId = 0,
    long                      FoundingEventId = 0);

public sealed record CulturalProfileDto(
    string   AncestryId,
    string   ArchitecturalStyle,
    string   SettlementDescriptor,
    string[] ArtisticTraditions,
    string[] ActiveTraits,
    string   DominantBiome);

// ─── Settlement & Ruins ───────────────────────────────────────────────────────
public sealed record SettlementStubDto(
    long   FounderId,
    int    CivId,
    string Tile,
    int    FoundedYear,
    int    Population,
    int    Health,
    string Name,
    float  PopulationF,
    int    LastCrystalThresh,
    float  FoodPressureRatio,
    float  WaterPressureRatio,
    int    LastStrainEventTick,
    Dictionary<string, float>? ResourceLedger,
    float  FertilityMultiplier,
    int    ConqueredYear,
    int    ConqueredFromCivId,
    Dictionary<string, float>? ResourceStores,
    int    CarryingCapacity,
    bool   IsColony,
    bool   IsInfected,
    int    InfectedSinceYear,
    float  SmoothedCapacity = 0f,   // EMA of food-derived capacity; 0 triggers re-init from raw on first tick
    float  Unrest = 0f,             // S2: settlement unrest scalar (0=content, 1=rebellious)
    string? Specialization = null,  // M9 9.2: non-vital resource key this settlement specializes in
    float  SpecializationStrength = 0f,  // M9 9.2: EMA confidence [0,1] in Specialization
    long   InfectionEventId = 0);        // M17.5: the outbreak event behind the current infection

public sealed record RuinRecordDto(
    string Tile,
    string SettlementName,
    int    OriginalCivId,
    int    DestroyedYear,
    string Cause,
    int    TimesSettled);

// ─── Tile improvement ─────────────────────────────────────────────────────────
public sealed record TileImprovementDto(
    int    ImprovementType,
    string CityTile,
    int    BuiltYear,
    long   BuilderId);

// ─── Entities ─────────────────────────────────────────────────────────────────
/// <summary>Discriminated union for all entity kinds.</summary>
public sealed record EntityDto(
    string           Kind,   // "tier1" | "tier2" | "beast"
    Tier1EntityDto?  Tier1,
    Tier2EntityDto?  Tier2,
    BeastEntityDto?  Beast);

public sealed record Tier1EntityDto(
    long   Id,
    int    LocationX,
    int    LocationY,
    bool   IsAlive,
    int    Health,
    int    MaxHealth,
    int    AgeSeason,
    int    MaxAgeSeason,
    // Fixed-layout float arrays (layout documented in WorldStateMapper)
    float[] Personality,
    float[] Aptitude,
    float[] Skills,
    float[] Needs,
    IdentityDataDto   Identity,
    List<GoalDataDto> Goals,
    List<CharacterMembershipDto> Memberships,
    bool   IsInfected,
    int    InfectedSinceYear,
    float  Wellbeing,
    int    TicksInCurrentTile,
    int    LastCreateCompletedTick,
    int    LastArtworkYear,
    int    LastReligionFoundedYear,
    // Local-scale position foundation (M11 11.6) — null until a future milestone populates it.
    string? LocalChunkKey = null,
    int    LastDefectionTick = Cooldown.UnsetTick,
    string? LocalPositionKey = null,
    // M14 14.0 — personal Wealth accumulator; see docs/phases/archive/m14_economy_independent_wealth.md.
    float  Wealth = 0f,
    // M15 15.4 — see docs/phases/archive/m15_religion_deepened.md.
    int    LastPilgrimageYear = Cooldown.UnsetYear,
    // M17.5 — the outbreak event this character caught their disease from.
    long   InfectionEventId = 0,
    long   HarmEventId = 0);

public sealed record Tier2EntityDto(
    long   Id,
    int    LocationX,
    int    LocationY,
    bool   IsAlive,
    int    Health,
    int    MaxHealth,
    int    AgeSeason,
    int    MaxAgeSeason,
    string Name,
    float[] Personality6,
    float[] Needs4,
    LivelihoodDataDto Livelihood,
    int    LastNotableWorkTick,
    bool   HasMasterwork,
    // M13.8.2 Notability was never given DTO/mapper coverage and silently reset to 0 on every
    // load (deep-review finding, fixed alongside M14 14.0's Wealth persistence work — same bug,
    // same file). M14 14.0 also adds Wealth here.
    float  Notability = 0f,
    float  Wealth = 0f);

public sealed record BeastEntityDto(
    long   Id,
    int    LocationX,
    int    LocationY,
    int    HomeTileX,
    int    HomeTileY,
    bool   IsAlive,
    int    Health,
    int    MaxHealth,
    int    AgeSeason,
    int    MaxAgeSeason,
    string SpeciesId,
    string Name,
    bool   IsLegendary,
    int    Strength,
    int    Speed,
    float  Aggression,
    int    TerritoryRadius,
    string[] Abilities,
    float  FoodNeed,
    float  SafetyNeed,
    float  FoodDepletion,
    float  FoodFromHunt,
    float  FoodFromGraze,
    float  ReproductionChance,
    int    ReproductionMinAge,
    float  ReproductionFoodThreshold,
    bool   Hibernates,
    bool   PrefersCompany);

// ─── Character sub-types ──────────────────────────────────────────────────────
public sealed record IdentityDataDto(
    string Name,
    string Epithet,
    string AncestryId,
    long?  MotherId,
    long?  FatherId,
    int    BirthYear,
    int    BirthSeason,
    int    NameOrdinal,
    int    RulerOrdinal,
    string Surname = "");

/// <summary>M12 12.2: a character's Organization membership. Mirrors Organizations.Membership but self-contained for the DTO layer.</summary>
public sealed record CharacterMembershipDto(int OrganizationId, int Role, float Loyalty, int CivId);

public sealed record GoalDataDto(
    int     Type,
    int     Object,
    long?   TargetEntityId,
    string? TargetTile,
    float   Priority,
    float   Progress,
    bool    IsComplete,
    int     StaleSince,
    float   Intensity,
    int     FormedTick,
    string? ResourceTag,
    long    CovetedArtifactId = 0,
    float?  BasePriority = null,
    long    FormedEventId = 0);

public sealed record LivelihoodDataDto(
    int    Role,
    long?  EmployerId,
    string SettlementTile,
    float  IncomeLevel);

// ─── Relationships ────────────────────────────────────────────────────────────
public sealed record RelationshipEdgeDto(
    long  From,
    long  To,
    float Trust,
    float Fear,
    float Debt,
    int   Flags);

// ─── Beast emergence ──────────────────────────────────────────────────────────
public sealed record BeastEmergenceEntryDto(int EmergenceYear, string SpeciesId);

// ─── M4 Phase 1 — Emissary system ────────────────────────────────────────────

public sealed record CivContactDto(
    int    KnownCivId,
    int    YearFirstContact,
    int    YearLastContact,
    int    BestSource,       // (int)CivContactSource
    string CapitalTile,      // "x,y"
    float  Confidence);

public sealed record PendingEmissaryDto(
    int   FromCiv,
    int   ToCiv,
    int   Purpose,           // (int)EmissaryPurpose
    int   DepartedYear,
    int   ArrivalYear,
    float SurvivalChance);

// ─── M14 14.0 — Wealth substrate ─────────────────────────────────────────────
public sealed record WealthDropDto(
    string Location,    // "x,y"
    float  Amount,
    int    CreatedTick);

// ─── Trade routes / caravans (M14 14.2) ────────────────────────────────────────
public sealed record CaravanDto(
    long   MerchantId,
    string HomeTile,    // "x,y"
    string DestTile,    // "x,y"
    string Resource,
    float  Quantity,
    long   DepartTick,
    long   ArrivalTick);

public sealed record TradeRouteDto(
    string TileA,       // "x,y" — canonical pair order, see Economy.TradeRouteKey
    string TileB,       // "x,y"
    int    Status,      // (int)Economy.TradeRouteStatus
    int    FormedYear,
    int    ConsecutiveCaravanLosses,
    long   SeveredSinceTick,
    CaravanDto? InTransit,
    long   LastEventId = 0);

// ─── Artifacts (M5), persisted starting M17 ─────────────────────────────────────
public sealed record ArtifactDto(
    long   Id,
    string Name,
    int    Category,          // (int)Artifacts.ArtifactCategory
    int    CreatedYear,
    long   CreatorId,
    string CreatorName,
    string Origin,
    float  Quality,
    int    OwnerKind,         // (int)Artifacts.ArtifactOwnerKind
    long   OwnerCharacterId,
    string OwnerSettlementTile, // "x,y" — meaningful for Settlement/Lost kinds only
    bool   IsDestroyed,
    int    DestroyedYear,
    // M17 17.2 — captured provenance for a ruin-lost artifact (see Artifact.RuinOrigin* fields)
    string? RuinOriginSettlementName = null,
    long?   RuinOriginCivId = null,
    int?    RuinOriginYear = null);
