using System.Text.Json;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using ImpType = WorldEngine.Sim.World.ImprovementType;

namespace WorldEngine.Sim.Simulation.Phases;

/// <summary>
/// Each tick:
///   1. Computes each settlement's "reach" — the set of tiles it can exploit.
///   2. Builds an extensible resource ledger (Dictionary keyed by resource type string)
///      from reach tiles: food (fertility × moisture), timber (forest biomes),
///      and any mineral deposits. New resource types added to config flow through
///      automatically without code changes.
///   3. Seeds Acquire / Flee goals on resident characters when ledger shows deficits.
///   4. Emits SettlementStraining events (rate-limited) for significant shortages.
/// </summary>
public sealed class ResourcePressurePhase
{
    private readonly ResourcePressureConfig _cfg;
    private readonly SettlementConfig       _settleCfg;
    private readonly ImprovementsConfig     _impCfg;

    // Pre-baked lookup tables to avoid switch/piecewise computation on every reach tile.
    // Built once at construction from config; indexed by (byte)effTemp and (int)BiomeType.
    private readonly float[] _gsTable;    // GrowingSeasonFactor: 256 entries indexed by effective temperature byte
    private readonly float[] _foodTable;  // BiomeFoodMultiplier: 16 entries indexed by (int)BiomeType

    public ResourcePressurePhase(SimConfig cfg)
    {
        _cfg       = cfg.ResourcePressure;
        _settleCfg = cfg.Settlement;
        _impCfg    = cfg.Improvements;
        _gsTable    = BuildGrowingSeasonTable(_cfg);
        _foodTable  = BuildFoodTable(_cfg);
    }

    private static float[] BuildGrowingSeasonTable(ResourcePressureConfig cfg)
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++) t[i] = GrowingSeasonFactor((byte)i, cfg);
        return t;
    }

    private static float[] BuildFoodTable(ResourcePressureConfig cfg)
    {
        var t = new float[16];
        for (int i = 0; i < 16; i++) t[i] = BiomeFoodMultiplier((BiomeType)i, cfg);
        return t;
    }

    // Timber contribution per forest reach tile (normalized supply unit)
    private const float TimberPerForestTile = 0.5f;

    /// <summary>
    /// Run the resource pressure phase for all settlements.
    /// If <paramref name="audit"/> is non-null, per-tile food factors are captured for the settlements
    /// matched by the sink (audit path only — zero overhead on the hot path when null).
    /// </summary>
    public List<PendingEvent> Execute(WorldState world, long tick, FoodAuditSink? audit = null)
    {
        var pending = new List<PendingEvent>();

        foreach (var (coord, stub) in world.Settlements.ToList())
        {
            // Use owned territory tiles. If the city has no territory entry yet, fall back to
            // an empty set (shouldn't happen post-founding but guards against edge cases).
            IReadOnlyCollection<TileCoord> territoryTiles = Array.Empty<TileCoord>();
            if (world.Civilizations.TryGetValue(stub.CivId, out var owningCiv)
                && owningCiv.CityTerritories.TryGetValue(coord, out var owned))
            {
                territoryTiles = owned;
            }
            var (ledger, carryingCapacity, smoothedCapacity) = BuildLedger(coord, stub, territoryTiles, world,
                audit?.Captures(coord) == true ? audit : null);

            var (specialization, specializationStrength) = UpdateSpecialization(stub, ledger);

            // ─── Update resource stores ──────────────────────────────────────
            // Build new stores dict from existing stores, applying spoilage and accumulating
            // from this tick's tile yields. Vital resources (food, water) also draw during deficit.
            var newStores = stub.CopyStores();

            float maxVitalStore = Math.Max(_cfg.StoreMinSeasons,
                                           stub.Population / 1000f * _cfg.StoreMaxSeasonsPerKPop);

            // Process vital resources: food and water (supply/demand ratios → season-units in stores)
            float effectiveFoodRatio  = ApplyVitalStore("food",  GoalObject.Food,
                ledger, newStores, maxVitalStore, _cfg.FoodSpoilageRate,  _cfg);
            float effectiveWaterRatio = ApplyVitalStore("water", GoalObject.Water,
                ledger, newStores, maxVitalStore, _cfg.WaterSpoilageRate, _cfg);

            // Process non-vital resources: minerals, timber, gold, trade goods.
            // M9 9.1: `supply` here is now a per-capita demand ratio (BuildLedger), not raw tile
            // yield — banking scales with how well production clears population-scaled demand,
            // not just absolute tile output. bonus_* keys are stores, not ledger entries — skip.
            foreach (var (res, supply) in ledger)
            {
                if (res is "food" or "water") continue; // already handled above
                if (res.StartsWith("bonus_", StringComparison.OrdinalIgnoreCase)) continue;

                float spoilage = res is "gold" or "gems" or "silver" ? _cfg.WealthSpoilageRate
                               : _cfg.StockpileSpoilageRate;
                // M9 9.2: specialized resource gets a production multiplier on top of accumulation.
                float specMult = res == specialization
                    ? 1f + Math.Min(_cfg.SpecializationBonusCap, specializationStrength * _cfg.SpecializationBonusScale)
                    : 1f;
                float current  = newStores.GetValueOrDefault(res, 0f);
                current *= (1f - spoilage);
                current += supply * _cfg.WealthAccumulateRate * specMult;
                newStores[res] = Math.Max(0f, current);
            }

            world.Settlements[coord] = stub with
            {
                FoodPressureRatio      = effectiveFoodRatio,
                WaterPressureRatio     = effectiveWaterRatio,
                ResourceLedger         = ledger,
                ResourceStores         = newStores,
                CarryingCapacity       = (int)smoothedCapacity,
                SmoothedCapacity       = smoothedCapacity,
                Specialization         = specialization,
                SpecializationStrength = specializationStrength
            };

            // Shortage response (based on effective ratios after store draw)
            if (effectiveFoodRatio < _cfg.ShortageThreshold)
            {
                SeedResourceGoals(coord, GoalObject.Food, "food", effectiveFoodRatio, world, tick);

                if (tick - stub.LastStrainEventTick > _cfg.StrainEventCooldown)
                {
                    var strain = MakeStrainEvent(coord, stub, "food", effectiveFoodRatio)
                        .CausedByOrNatural(world.TopCause(stub.CivId, CauseCategory.Disaster, CauseCategory.WarLoss),
                            CauseKind.Consequence)
                        .Anchored(world);
                    world.PushCause(stub.CivId, CauseCategory.Famine, strain.Id!.Value);
                    pending.Add(strain);
                    world.Settlements[coord] = world.Settlements[coord] with
                    {
                        LastStrainEventTick = (int)tick
                    };
                }
            }

            if (effectiveWaterRatio < _cfg.ShortageThreshold)
                SeedResourceGoals(coord, GoalObject.Water, "water", effectiveWaterRatio, world, tick);
        }

        return pending;
    }

    // ─── Ledger construction ──────────────────────────────────────────────────

    private (Dictionary<string, float> Ledger, int CarryingCapacity, float SmoothedCapacity) BuildLedger(
        TileCoord center, SettlementStub stub, IReadOnlyCollection<TileCoord> territoryTiles, WorldState world,
        FoodAuditSink? audit = null)
    {
        var supply = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        int tileCount = 0;

        int w = world.TileGrid.TileWidth;

        // bonus_food_yield (M9 9.1, Scholar Agriculture discovery): flat multiplier on every
        // tile's food contribution, capped so accumulated discoveries can't runaway-multiply food.
        float foodYieldMult = 1f + Math.Min(_cfg.FoodYieldBonusCap,
            stub.GetStore("bonus_food_yield") * _cfg.FoodYieldBonusScale);

        // Iterate owned territory tiles (replacing old radius-circle iteration).
        // Tiles are claimed at founding and maintained by TerritoryPhase, so only land tiles appear here.
        foreach (var coord in territoryTiles)
        {
            var tile = world.TileGrid.GetTile(coord);
            tileCount++;

            // Food: fertility × moisture × growing-season temperature factor.
            // Moisture floor: proportional (25% of BaseMoisture for wells/irrigation) combined with
            // an absolute floor so tiles with very low BaseMoisture still produce some food from
            // groundwater access rather than zeroing out during drought.
            float effectiveMoisture = Math.Max(
                tile.CurrentMoisture / 255f,
                Math.Max(tile.BaseMoisture / 255f * _cfg.FoodMoistureFloor,
                         _cfg.FoodMoistureAbsoluteFloor));
            int   idx      = coord.X + coord.Y * w;
            byte  effTemp  = TileTemperature.Effective(tile, idx, world);
            var   biome    = (BiomeType)tile.BiomeType;
            int   biomeIdx = (int)biome;
            // Tile carrying capacity: how many people this tile can support at current conditions.
            // Uses the same factors as the old food formula but scaled to population units via
            // PeoplePerTilePeak. Drought/disaster reduces Fertility → directly reduces capacity.
            float tileCapacity = _cfg.PeoplePerTilePeak
                * (tile.Fertility / 255f) * effectiveMoisture * _gsTable[effTemp] * _foodTable[biomeIdx];

            // Apply improvement multipliers
            float foodMult   = 1f;
            float timberMult = 1f;
            float mineralMult = 1f;
            if (world.ImprovementMap.TryGetValue(coord, out var imp))
            {
                switch (imp.Type)
                {
                    case ImpType.Farm:        foodMult   = _impCfg.FarmFoodMultiplier;     break;
                    case ImpType.Pasture:     foodMult   = _impCfg.PastureMultiplier;       break;
                    case ImpType.Fishery:     foodMult   = _impCfg.FisheryMultiplier;       break;
                    case ImpType.LoggingCamp: timberMult = _impCfg.LoggingYieldMultiplier;  break;
                    case ImpType.Mine:        mineralMult = _impCfg.MineYieldMultiplier;    break;
                }
            }

            float foodContrib = tileCapacity * foodMult * foodYieldMult;
            Accumulate(supply, "food", foodContrib);

            // Audit capture: record per-tile factors if an audit sink is attached.
            // This branch is only taken when --audit-food is active; zero overhead on normal path.
            if (audit is not null)
            {
                audit.AddTile(center, new FoodAuditSink.TileFactors(
                    Coord:                coord,
                    Biome:                biome,
                    FertilityRaw:         tile.Fertility / 255f,
                    MoistureRaw:          tile.CurrentMoisture / 255f,
                    MoistureEffective:    effectiveMoisture,
                    GrowingSeasonFactor:  _gsTable[effTemp],
                    BiomeFoodMultiplier:  _foodTable[biomeIdx],
                    ImprovementMultiplier: foodMult,
                    TileCapacity:         tileCapacity,
                    FoodContribution:     foodContrib));
            }

            // Water: moisture alone (wells, streams, rainfall access)
            Accumulate(supply, "water", tile.CurrentMoisture / 255f);

            // Timber: forested biomes
            if (biome is BiomeType.TemperateForest or BiomeType.BorealForest
                      or BiomeType.TropicalRainforest or BiomeType.Swamp)
                Accumulate(supply, "timber", TimberPerForestTile * timberMult);

            // Mineral deposits — extensible: any new deposit type flows through automatically
            if (world.ResourceRegistry.TryGetValue(coord, out var deposits))
            {
                foreach (var dep in deposits)
                {
                    // Key = lowercase deposit type: "iron", "copper", "gold", etc.
                    string key = dep.DepositType.ToLowerInvariant();
                    float contrib = dep.Quality / 255f * (1f - dep.Depth / 255f * 0.5f);
                    Accumulate(supply, key, contrib * mineralMult);
                }
            }
        }

        // Carrying capacity: food-ledger derived — how many people this territory can feed at
        // FoodRatio = 1.0. Raw capacity = sum of per-tile PeoplePerTilePeak × food factors across
        // all territory tiles. Floored at CarryCapMinimum so a newly-founded settlement with
        // tiny territory is never instantly at zero.
        // This is the single ceiling used by logistic suppression in PopulationDynamicsPhase;
        // the old per-biome carry_cap_* table has been removed (see D1 in tuning review).
        float rawCapacity = supply.GetValueOrDefault("food", 0f);
        float flooredCapacity = Math.Max(_settleCfg.CarryCapMinimum, rawCapacity);

        // EMA smoothing: damps territory-population feedback oscillation.
        // smoothed = alpha × raw + (1 − alpha) × prev_smoothed
        // At alpha = 0.05: half-life ≈ 13 ticks (~0.8 years); response to permanent changes
        // (conquest, drought clearing) is gradual rather than instantaneous.
        float alpha = _settleCfg.CapacitySmoothingAlpha;
        float prevSmoothed = stub.SmoothedCapacity <= 0f ? flooredCapacity : stub.SmoothedCapacity;
        float smoothed = alpha * flooredCapacity + (1f - alpha) * prevSmoothed;
        // Floor the smoothed value so we never suppress below minimum even transiently.
        smoothed = Math.Max(_settleCfg.CarryCapMinimum, smoothed);

        int capacity = (int)smoothed;
        if (tileCount == 0) return (supply, capacity, smoothed);

        // Normalize food/water to ratios relative to current population.
        // ratio > 1 → territory supports more than current pop (room to grow)
        // ratio < 1 → overpopulated for current territory (decline pressure)
        float population = Math.Max(1f, stub.Population);
        if (supply.TryGetValue("food",  out float fs)) supply["food"]  = fs / population;
        if (supply.TryGetValue("water", out float ws)) supply["water"] = ws / population;

        // Non-vital resources (minerals, timber, gold, ...): same per-capita normalization as
        // food/water, using one generic demand rate rather than a per-resource table. Ledger
        // value becomes a demand-clearing ratio (>1 = surplus, <1 = deficit) instead of raw
        // tile yield — consumed by Execute's stockpile-accumulation loop and by merchant routing.
        foreach (var key in supply.Keys.ToList())
        {
            if (key is "food" or "water") continue;
            if (key.StartsWith("bonus_", StringComparison.OrdinalIgnoreCase)) continue; // not a physical good
            supply[key] = supply[key] / (population * _cfg.NonVitalDemandPerCapita);
        }

        // Audit rollup: record settlement totals after normalization.
        if (audit is not null)
        {
            audit.AddRollup(center, new FoodAuditSink.SettlementRollup(
                Coord:            center,
                Name:             stub.Name,
                Population:       stub.Population,
                RawFoodSupply:    rawCapacity,   // before normalization = people the territory can support
                SmoothedCapacity: smoothed,
                FoodRatio:        supply.GetValueOrDefault("food", 1f),
                StoreDepth:       stub.GetStore("food"),
                TileCount:        tileCount));
        }

        return (supply, capacity, smoothed);
    }

    /// <summary>
    /// M9 9.2: tracks which non-vital resource a settlement is specializing in. Finds this tick's
    /// highest-ratio eligible candidate; if it matches the current specialization, strength grows
    /// toward 1 via EMA, otherwise it decays toward 0 and — once negligible — the specialization
    /// switches to the new candidate. Prevents tick-to-tick flip-flopping on near-tied resources.
    /// </summary>
    private (string? Specialization, float Strength) UpdateSpecialization(
        SettlementStub stub, Dictionary<string, float> ledger)
    {
        string? bestKey   = null;
        float   bestRatio = _cfg.SpecializationMinRatio;
        foreach (var (key, ratio) in ledger)
        {
            if (key is "food" or "water") continue;
            if (key.StartsWith("bonus_", StringComparison.OrdinalIgnoreCase)) continue;
            if (ratio > bestRatio) { bestRatio = ratio; bestKey = key; }
        }

        float alpha = _cfg.SpecializationSmoothingAlpha;
        if (bestKey is not null && bestKey == stub.Specialization)
        {
            float strength = stub.SpecializationStrength + alpha * (1f - stub.SpecializationStrength);
            return (stub.Specialization, strength);
        }

        float decayed = stub.SpecializationStrength * (1f - alpha);
        if (decayed < 0.01f)
            return (bestKey, bestKey is null ? 0f : alpha);

        return (stub.Specialization, decayed);
    }

    private static void Accumulate(Dictionary<string, float> dict, string key, float value)
    {
        dict[key] = dict.TryGetValue(key, out float existing) ? existing + value : value;
    }

    /// <summary>
    /// Piecewise linear growing-season factor based on effective temperature.
    /// 0 at and below frost threshold → ramp to 1.0 at optimal low → flat 1.0 through optimal high
    /// → ramp down to HeatStressFactor at 255.
    /// </summary>
    private static float GrowingSeasonFactor(byte effTemp, ResourcePressureConfig cfg)
    {
        // Below frost: return a small cold-hardy floor (herding, fishing, cold-adapted crops)
        // rather than hard zero, so tundra/polar settlements can eke out a marginal existence.
        if (effTemp <= cfg.FrostTemperatureThreshold) return cfg.ColdHardyFoodFloor;
        if (effTemp <= cfg.OptimalTemperatureLow)
            return (float)(effTemp - cfg.FrostTemperatureThreshold)
                 / (cfg.OptimalTemperatureLow - cfg.FrostTemperatureThreshold);
        if (effTemp <= cfg.OptimalTemperatureHigh) return 1f;
        // Linear ramp from 1.0 at OptimalHigh to HeatStressFactor at 255
        float t = (float)(effTemp - cfg.OptimalTemperatureHigh) / (255 - cfg.OptimalTemperatureHigh);
        return 1f - t * (1f - cfg.HeatStressFactor);
    }

    /// <summary>
    /// Per-biome food production multiplier. Reflects farming suitability: flat grassland
    /// and tropical forest are ideal; tundra and desert are hostile to agriculture.
    /// Scaled by cfg.BiomeFoodBonusScale so the whole system can be dampened in config.
    /// </summary>
    private static float BiomeFoodMultiplier(BiomeType biome, ResourcePressureConfig cfg)
    {
        float raw = biome switch
        {
            // Excellent farmland — flat, fertile, well-watered
            BiomeType.Grassland          => 2.0f,
            BiomeType.Plains             => 1.6f,
            // Tropical: year-round growing season, high rainfall
            BiomeType.TropicalRainforest => 2.5f,
            BiomeType.Savanna            => 1.2f,
            // Temperate forests: cleared land is excellent; foraging supplements
            BiomeType.TemperateForest    => 1.8f,
            // Cold biomes: short growing season; meaningful but constrained
            BiomeType.BorealForest       => 0.9f,
            BiomeType.Tundra             => 0.5f,
            // Water-adjacent: fishing compensates for poor tillage
            BiomeType.Swamp              => 1.1f,
            BiomeType.Beach              => 0.8f,
            // Rugged terrain: limited flat land; terracing is expensive
            BiomeType.Mountain           => 0.7f,
            BiomeType.HighMountain       => 0.3f,
            // Hostile: minimal viable agriculture
            BiomeType.Desert             => 0.3f,
            BiomeType.Volcanic           => 0.8f, // fertile ash soil when not actively erupting
            _                            => 1.0f,
        };
        // Lerp between 1.0 (no bonus) and raw at the configured scale
        return 1f + (raw - 1f) * cfg.BiomeFoodBonusScale;
    }

    /// <summary>
    /// Applies spoilage, accumulates surplus, and draws deficit from stores for a vital resource.
    /// Returns the effective ratio after store support (may differ from raw tile ratio).
    /// </summary>
    private static float ApplyVitalStore(
        string resource, GoalObject _,
        Dictionary<string, float> ledger,
        Dictionary<string, float> stores,
        float maxStore, float spoilageRate,
        ResourcePressureConfig cfg)
    {
        float rawRatio = ledger.TryGetValue(resource, out var r) ? r : 1f;
        float current  = stores.GetValueOrDefault(resource, 0f);

        current *= (1f - spoilageRate);

        float effective;
        if (rawRatio >= 1f)
        {
            current  = Math.Min(current + (rawRatio - 1f) * cfg.StoreAccumulateRate, maxStore);
            effective = rawRatio;
        }
        else
        {
            float drawn = Math.Min(current, 1f - rawRatio);
            current  -= drawn;
            effective = rawRatio + drawn;
        }

        stores[resource] = Math.Max(0f, current);
        return effective;
    }

    // ─── Goal seeding ─────────────────────────────────────────────────────────

    private void SeedResourceGoals(
        TileCoord coord, GoalObject obj, string resourceTag, float ratio,
        WorldState world, long tick)
    {
        foreach (var entity in world.GetEntitiesAt(coord))
        {
            if (entity is not Tier1Character c || !c.IsAlive) continue;

            bool hasAcquire = c.Goals.Any(g => g.Type == GoalType.Acquire
                                            && g.ResourceTag == resourceTag);
            if (!hasAcquire)
                c.Goals.Add(new GoalData
                {
                    Type        = GoalType.Acquire,
                    Object      = obj,
                    ResourceTag = resourceTag,
                    Priority    = _cfg.AcquireGoalIntensity * (1f - ratio),
                    Intensity   = _cfg.AcquireGoalIntensity,
                    FormedTick  = (int)tick,
                    StaleSince  = (int)tick
                });

            if (ratio < _cfg.CrisisThreshold && c.Personality.Stability < 0.5f
                && !c.Goals.Any(g => g.Type == GoalType.Flee))
                c.Goals.Add(new GoalData
                {
                    Type       = GoalType.Flee,
                    Object     = GoalObject.Region,
                    Priority   = _cfg.FleeGoalIntensity,
                    Intensity  = _cfg.FleeGoalIntensity,
                    FormedTick = (int)tick,
                    StaleSince = (int)tick
                });
        }
    }

    // ─── Event emission ───────────────────────────────────────────────────────

    private static PendingEvent MakeStrainEvent(
        TileCoord coord, SettlementStub stub, string resource, float ratio)
    {
        var payload = JsonSerializer.Serialize(new SettlementStrainPayload(
            resource, ratio, ratio < 0.3f ? "crisis" : "shortage"));
        return new PendingEvent(EventType.SettlementStraining, coord, null, payload,
            CivId: stub.CivId.Value, SettlementName: stub.Name);
    }
}
