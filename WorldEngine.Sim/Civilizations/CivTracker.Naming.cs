using System.Text.Json;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;

namespace WorldEngine.Sim.Civilizations;

public static partial class CivTracker
{
    private const int SaltSettlementPrefix  = 5001;
    private const int SaltSettlementSuffix  = 5002;
    private const int SaltFertilityVariance = 5003;

    private static void FireCivFounded(
        Civilization civ, Tier1Character founder, WorldState world, List<PendingEvent> pending,
        string origin = "NomadsSettled", long? parentCivId = null, string? parentCivName = null)
    {
        var payload = JsonSerializer.Serialize(new CivFoundedPayload(
            civ.Id.Value, civ.Name, founder.Id.Value, founder.Identity.Name,
            origin, parentCivId, parentCivName));
        pending.Add(new PendingEvent(EventType.CivilizationFounded, civ.CapitalTile, null, payload,
            new[] { founder.Id.Value },
            ActorId: founder.Id.Value, ActorName: founder.Identity.Name, CivId: civ.Id.Value)
            .CausedByOrNatural(origin == "Splinter" && parentCivId is { } parent
                    ? world.TopCause(new CivId((int)parent)) : default, CauseKind.Consequence)); // natural for a people settling
    }

    private static PendingEvent BuildSettlementFounded(
        SettlementStub stub, Tier1Character founder, WorldState world)
    {
        var foundGoal = founder.Goals.FirstOrDefault(g => g.Type == GoalType.FoundCity);
        var payload = JsonSerializer.Serialize(new SettlementFoundedPayload(
            founder.Id.Value, founder.Identity.Name,
            stub.CivId.Value, world.Civilizations.TryGetValue(stub.CivId, out var c) ? c.Name : "",
            stub.Population));
        return new PendingEvent(EventType.SettlementFounded, stub.Tile, null, payload,
            new[] { founder.Id.Value },
            ActorId: founder.Id.Value, ActorName: founder.Identity.Name,
            CivId: stub.CivId.Value, SettlementName: stub.Name)
            .CausedByOrNatural(foundGoal?.FormedEventId ?? default, CauseKind.Ambition).Anchored(world);
    }

    private static string GenerateSettlementName(
        TileCoord tile, WorldState world, SettlementNamesConfig cfg)
    {
        if (cfg.Prefixes.Length == 0 || cfg.Suffixes.Length == 0)
            return $"Settlement ({tile.X},{tile.Y})";

        float pf = WorldRng.FloatAt(world.WorldSeed, 0, tile.X, tile.Y, SaltSettlementPrefix);
        float sf = WorldRng.FloatAt(world.WorldSeed, 0, tile.X, tile.Y, SaltSettlementSuffix);
        var biome = (BiomeType)world.TileGrid.GetTile(tile).BiomeType;

        int pi = BiasedIndex(pf, biome, cfg.Prefixes.Length);
        int si = (int)(sf * cfg.Suffixes.Length);
        return cfg.Prefixes[pi] + cfg.Suffixes[si];
    }

    // Deterministic founding-time fertility variance: maps [0,1] → [1-variance, 1+variance]
    private static float GenerateFertilityMultiplier(TileCoord tile, WorldState world)
    {
        float r = WorldRng.FloatAt(world.WorldSeed, 0, tile.X, tile.Y, SaltFertilityVariance);
        float variance = world.SimConfig.Settlement.FertilityVariance;
        return 1f - variance + r * (variance * 2f);
    }

    // Slightly bias prefix selection so rocky biomes lean toward hard-sounding names — cosmetic only.
    private static int BiasedIndex(float raw, BiomeType biome, int count)
    {
        float shift = biome switch
        {
            BiomeType.Mountain or BiomeType.Hills or BiomeType.Volcanic => 0.3f,
            BiomeType.Grassland or BiomeType.Savanna or BiomeType.TemperateForest => -0.15f,
            BiomeType.Tundra or BiomeType.BorealForest => 0.15f,
            _ => 0f
        };
        return (int)(((raw + shift + 1f) % 1f) * count);
    }

    // ─── Cultural naming helpers (M3.5) ──────────────────────────────────────

    /// <summary>
    /// Replaces a "Domain" suffix in a name with the ancestry's SettlementDescriptor if
    /// the ancestry is known. Returns <paramref name="baseName"/> unchanged when the
    /// ancestry is unknown, the descriptor is empty, or the name does not end with "Domain".
    /// </summary>
    public static string ApplyCulturalSettlementName(
        string baseName, string? ancestryId, AncestryRegistry? registry)
    {
        if (ancestryId is null || registry is null) return baseName;
        var ancestry = registry.Get(ancestryId);
        if (ancestry is null || string.IsNullOrEmpty(ancestry.SettlementDescriptor)) return baseName;
        return baseName.EndsWith("Domain", StringComparison.OrdinalIgnoreCase)
            ? baseName[..^6] + ancestry.SettlementDescriptor
            : baseName;
    }

    /// <summary>
    /// Returns the culturally appropriate civilization name suffix for the given ancestry.
    /// Falls back to "Domain" if the ancestry is unknown or has no configured suffix.
    /// </summary>
    public static string GetCivNameSuffix(string? ancestryId, AncestryRegistry? registry)
    {
        if (ancestryId is null || registry is null) return "Domain";
        var ancestry = registry.Get(ancestryId);
        return !string.IsNullOrEmpty(ancestry?.CivNameSuffix) ? ancestry!.CivNameSuffix : "Domain";
    }

    /// <summary>
    /// Builds a <see cref="CulturalProfile"/> for a civilization from its founding ancestry
    /// and current cultural traits. Called at founding and whenever new traits are acquired.
    /// </summary>
    public static CulturalProfile BuildCulturalProfile(
        string? ancestryId, BiomeType dominantBiome,
        AncestryRegistry registry, IEnumerable<string> activeTraits)
    {
        var ancestry = ancestryId is not null ? registry.Get(ancestryId) : null;
        return new CulturalProfile(
            AncestryId:          ancestryId ?? "human",
            ArchitecturalStyle:  ancestry?.ArchitecturalStyle  ?? "",
            SettlementDescriptor: ancestry?.SettlementDescriptor ?? "",
            ArtisticTraditions:  ancestry?.ArtisticTraditions  ?? [],
            ActiveTraits:        activeTraits.ToArray(),
            DominantBiome:       dominantBiome.ToString());
    }
}
