using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.Events;

// MAP: One row per EventType (verb class, population impact) — a new event type starts here.
/// <summary>What the significance rules know about an event type.</summary>
/// <param name="Verb">Sets the minimum tier: destruction is at least Regional.</param>
/// <param name="Impact">
/// Population impact. Disasters and sea-level change derive theirs from the payload instead —
/// see <see cref="SignificanceClassifier"/>.
/// </param>
public readonly record struct EventInfo(VerbClass Verb, PopulationImpact Impact);

/// <summary>The table of every <see cref="EventType"/>.</summary>
public static class EventCatalog
{
    private static readonly Dictionary<EventType, EventInfo> Table = new()
    {
        [EventType.VolcanicEruption]                   = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.EarthquakeOccurred]                 = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.WildfireOccurred]                   = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.FloodOccurred]                      = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.DroughtBegan]                       = new(VerbClass.Destruction,     PopulationImpact.Moderate),
        [EventType.DroughtEnded]                       = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.SeaLevelChanged]                    = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.BiomeChanged]                       = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.ClimateShifted]                     = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.ResourceRecovered]                  = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.ImprovementDestroyed]               = new(VerbClass.Destruction,     PopulationImpact.Minor),
        [EventType.SettlementDamagedByDisaster]        = new(VerbClass.Transformation,  PopulationImpact.Moderate),
        [EventType.BlightBegan]                        = new(VerbClass.Destruction,     PopulationImpact.Moderate),
        [EventType.HarshWinterBegan]                   = new(VerbClass.Destruction,     PopulationImpact.Major),
        // M2+ stubs — reasonable defaults
        [EventType.CharacterBorn]                      = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.CharacterDied]                      = new(VerbClass.Transformation,  PopulationImpact.Moderate), // Destruction floor=Regional floods DB; impact drives tier for notable deaths
        [EventType.CharacterGrieved]                   = new(VerbClass.Transformation,  PopulationImpact.Minor),
        [EventType.CharacterFlourishing]               = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.CharacterSpiraling]                 = new(VerbClass.Transformation,  PopulationImpact.Minor),
        [EventType.CharacterMarried]                   = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.CharacterExiled]                    = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.AllianceFormed]                     = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.AllianceBroken]                     = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.WarDeclared]                        = new(VerbClass.Conflict,        PopulationImpact.Major),
        [EventType.WarEnded]                           = new(VerbClass.Maintenance,     PopulationImpact.Major),
        [EventType.BattleOccurred]                     = new(VerbClass.Conflict,        PopulationImpact.Moderate),
        [EventType.RivalryFormed]                      = new(VerbClass.Conflict,        PopulationImpact.None),
        [EventType.Negotiated]                         = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.ArtworkCreated]                     = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.GoalFormed]                         = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.GoalResolved]                       = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.DebtIncurred]                       = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.DebtForgiven]                       = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.RivalryPlacated]                    = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.CharacterDefected]                  = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.RivalsReconciled]                   = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.RivalryEscalatedToFeud]             = new(VerbClass.Conflict,        PopulationImpact.None),
        [EventType.CharacterEstranged]                 = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.OathBroken]                         = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.CivilizationFounded]                = new(VerbClass.Creation,        PopulationImpact.Major),
        [EventType.CivilizationCollapsed]              = new(VerbClass.Destruction,     PopulationImpact.Catastrophic),
        [EventType.SettlementFounded]                  = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.SettlementDestroyed]                = new(VerbClass.Destruction,     PopulationImpact.Moderate),
        [EventType.SettlementConquered]                = new(VerbClass.Transfer,        PopulationImpact.Major),
        [EventType.SuccessionOccurred]                 = new(VerbClass.Transfer,        PopulationImpact.Minor),
        [EventType.SettlementStraining]                = new(VerbClass.Transformation,  PopulationImpact.Moderate),
        [EventType.SettlementGrew]                     = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.SettlementShrank]                   = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.SettlementAbandoned]                = new(VerbClass.Destruction,     PopulationImpact.Major),
        [EventType.DiseaseOutbreak]                    = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.DiseaseRecovered]                   = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.WildlifeRaid]                       = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.SuccessionCrisis]                   = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.AppointedToRole]                    = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.DismissedFromRole]                  = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.MerchantTradeCompleted]             = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.TradePaid]                          = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.ScholarDiscovery]                   = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.PhysicianHealed]                    = new(VerbClass.Maintenance,     PopulationImpact.None),
        [EventType.CharacterCrystallized]              = new(VerbClass.Transformation,  PopulationImpact.Minor),
        [EventType.ArtisanCrafted]                     = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.ArtifactCreated]                    = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.ArtifactDestroyed]                  = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.ArtifactTransferred]                = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.ArtifactDiscovered]                 = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.ReligionFounded]                    = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.ReligionExtinct]                    = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.ReligiousLeadershipTransferred]     = new(VerbClass.Transformation,  PopulationImpact.Minor),
        [EventType.CharacterConvertedReligion]         = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.ReligionSchism]                     = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.PersecutionOccurred]                = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.PilgrimageEmbarked]                 = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.PilgrimageCompleted]                = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.GodModeDisasterTriggered]           = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.GodModeEntitySpawned]               = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.GodModeCharacterCreated]            = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.GodModeArtifactPlaced]              = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.GodModeCivilizationForced]          = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.GodModeCharacterNudged]             = new(VerbClass.Transformation,  PopulationImpact.None),
        // Beast events
        [EventType.BeastSpawned]                       = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.BeastAwakened]                      = new(VerbClass.Creation,        PopulationImpact.Major),
        [EventType.BeastDied]                          = new(VerbClass.Transformation,  PopulationImpact.None), // Destruction floor=Regional; most beast deaths are old-age, not narrative
        [EventType.BeastSlain]                         = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.BeastReproduced]                    = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.BeastEncountered]                   = new(VerbClass.Interaction,     PopulationImpact.None),
        [EventType.BeastAttackedChar]                  = new(VerbClass.Interaction,     PopulationImpact.None),
        [EventType.TerritoryExpanded]                  = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.TerritoryLost]                      = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.ImprovementBuilt]                   = new(VerbClass.Creation,        PopulationImpact.None),
        [EventType.CivTraitAcquired]                   = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.CivSplintered]                      = new(VerbClass.Transformation,  PopulationImpact.Major),
        // M4 Phase 1 emissary events
        [EventType.EmissaryDispatched]                 = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.EmissaryLost]                       = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.ReligiousEmissaryArrived]           = new(VerbClass.Interaction,     PopulationImpact.Minor),
        [EventType.CivIntelGathered]                   = new(VerbClass.Interaction,     PopulationImpact.None),

        [EventType.SeaVoyageEmbarked]                  = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.SeaVoyageCompleted]                 = new(VerbClass.Transformation,  PopulationImpact.None),

        [EventType.LandExpeditionEmbarked]             = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.LandExpeditionCompleted]            = new(VerbClass.Transformation,  PopulationImpact.None),
        [EventType.LandExpeditionLost]                 = new(VerbClass.Destruction,     PopulationImpact.None),
        [EventType.AncestryFirstContact]               = new(VerbClass.Interaction,     PopulationImpact.None),
        [EventType.SpeciesFirstEncountered]            = new(VerbClass.Interaction,     PopulationImpact.None),

        // M14 14.2 — persistent trade routes / caravan transit
        [EventType.TradeRouteFormed]                   = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.TradeRouteSevered]                  = new(VerbClass.Destruction,     PopulationImpact.Moderate),
        [EventType.CaravanRaided]                      = new(VerbClass.Destruction,     PopulationImpact.Minor),
        [EventType.ArtifactPurchased]                  = new(VerbClass.Transfer,        PopulationImpact.None),

        // M14 14.4 — Guild organizations, treasuries, civ-level economic ruin, war reparations
        [EventType.GuildFormed]                        = new(VerbClass.Creation,        PopulationImpact.Minor),
        [EventType.TreasuryContribution]               = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.TreasuryWithdrawal]                 = new(VerbClass.Transfer,        PopulationImpact.None),
        [EventType.TreasuryInsolvent]                  = new(VerbClass.Destruction,     PopulationImpact.Moderate),
        [EventType.WarReparationsPaid]                 = new(VerbClass.Transfer,        PopulationImpact.Minor),
        [EventType.GuildLeadershipTransferred]         = new(VerbClass.Transformation,  PopulationImpact.Minor),
    };

    /// <summary>The row for <paramref name="type"/>; throws if the type has none.</summary>
    public static EventInfo Get(EventType type) =>
        Table.TryGetValue(type, out var info)
            ? info
            : throw new ArgumentOutOfRangeException(nameof(type), type, "No EventCatalog row");
}
