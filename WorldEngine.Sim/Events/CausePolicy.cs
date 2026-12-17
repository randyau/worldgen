using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.Events;

// MAP: Which event types may be recorded without a cause — everything else must cite one.
/// <summary>
/// Whether an event type is allowed to have no recorded cause. The default is that every event
/// cites what caused it; only types listed here as roots are exempt, each with the reason. A new
/// event type is therefore "must have a cause" until someone decides otherwise on purpose.
/// </summary>
public static class CausePolicy
{
    private static readonly Dictionary<EventType, string> Roots = new()
    {
        [EventType.VolcanicEruption]   = "natural: nothing in the sim triggers it",
        [EventType.EarthquakeOccurred] = "natural: nothing in the sim triggers it",
        [EventType.WildfireOccurred]   = "natural: nothing in the sim triggers it",
        [EventType.FloodOccurred]      = "natural: nothing in the sim triggers it",
        [EventType.DroughtBegan]       = "natural: nothing in the sim triggers it",
        [EventType.SeaLevelChanged]    = "natural: slow climate drift",
        [EventType.BiomeChanged]       = "natural: slow climate drift",
        [EventType.ClimateShifted]     = "natural: slow climate drift",
        [EventType.ResourceRecovered]  = "natural: regrowth with time",
        [EventType.BlightBegan]        = "natural: nothing in the sim triggers it",
        [EventType.HarshWinterBegan]   = "natural: nothing in the sim triggers it",
        [EventType.BeastSpawned]       = "world population: beasts appear from the spawner",
        [EventType.BeastReproduced]    = "natural: breeding",
        // Routine activity: the entity doing its job. No single event is behind any one occurrence.
        [EventType.ArtisanCrafted]          = "routine: an artisan at work",
        [EventType.ArtworkCreated]          = "routine: a creative character finishing a work",
        [EventType.ScholarDiscovery]        = "routine: a scholar at work",
        [EventType.PhysicianHealed]         = "routine: a physician at work",
        [EventType.MerchantTradeCompleted]  = "routine: a merchant at work",
        [EventType.CivTraitAcquired]        = "accumulated history crossing a threshold; no single event",
        [EventType.CivIntelGathered]        = "routine: a civ watching its neighbours",
        [EventType.CharacterBorn]           = "births: population turnover, not an event reaction",
        [EventType.AncestryFirstContact]    = "discovery by proximity as peoples spread",
        [EventType.WildlifeRaid]            = "routine: wild animals foraging near settlements",
        [EventType.BeastAttackedChar]       = "routine: a beast meeting a traveller",
        [EventType.BeastDied]               = "routine: beast mortality",
        [EventType.BeastAwakened]           = "routine: beast ecology",
        [EventType.BeastEncountered]        = "routine: beast ecology",
        [EventType.BeastSlain]              = "routine: beast ecology",
        [EventType.SpeciesFirstEncountered] = "discovery by proximity as peoples spread",
        [EventType.Negotiated]              = "routine: a character negotiating",
        [EventType.SettlementGrew]          = "population drift; no single event",
        [EventType.SettlementShrank]        = "population drift; no single event",
        [EventType.TreasuryContribution]    = "routine: a member paying into the treasury",
        [EventType.TreasuryWithdrawal]      = "routine: a leader drawing on the treasury",
        [EventType.TradePaid]               = "routine: trade settling",
        [EventType.GodModeDisasterTriggered]  = "authored by the player",
        [EventType.GodModeEntitySpawned]      = "authored by the player",
        [EventType.GodModeCharacterCreated]   = "authored by the player",
        [EventType.GodModeArtifactPlaced]     = "authored by the player",
        [EventType.GodModeCivilizationForced] = "authored by the player",
        [EventType.GodModeCharacterNudged]    = "authored by the player",
    };

    /// <summary>True when events of this type may be recorded with no cause.</summary>
    public static bool IsRoot(EventType type) => Roots.ContainsKey(type);

    /// <summary>Why this type is allowed to have no cause, or null when it must cite one.</summary>
    public static string? RootReason(EventType type) => Roots.GetValueOrDefault(type);
}
