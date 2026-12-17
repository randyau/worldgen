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
