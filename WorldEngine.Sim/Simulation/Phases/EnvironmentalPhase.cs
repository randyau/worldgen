using System.Linq;
using System.Text.Json;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using WorldEngine.Sim.WorldGen;

namespace WorldEngine.Sim.Simulation.Phases;

/// <summary>
/// Phase 1 — Environmental: seasonal climate, annual drift, disaster system, resource dynamics,
/// sea level changes. Direct mutator — never called from UI thread.
/// </summary>
public sealed class EnvironmentalPhase
{
    private readonly SimConfig _cfg;

    public EnvironmentalPhase(SimConfig cfg) => _cfg = cfg;

    /// <summary>
    /// Entry point called by PhaseRunner each tick.
    /// isAnnualTick: true when the season just flipped to Spring (once per year).
    /// </summary>
    public List<PendingEvent> RunTick(WorldState world, List<PendingEvent> pending, bool isAnnualTick = false)
    {
        RunSeasonalClimate(world);
        VolcanicMultiplierDecay(world);
        RunDisasterTick(world, pending);
        TickDownHarshWinter(world);

        if (isAnnualTick)
        {
            RunAnnualDrift(world, pending);
            RunAnnualSeaLevel(world, pending);
            RunAnnualResourceDynamics(world);
            RunDroughtsAnnual(world, pending);
            RunBlightAnnual(world, pending);
            RunHarshWinterAnnual(world, pending);
        }

        return pending;
    }

    // =========================================================================
    // 1.5.1 — Seasonal Climate
    // =========================================================================

    private void RunSeasonalClimate(WorldState world)
    {
        int w = world.TileGrid.TileWidth, h = world.TileGrid.TileHeight;
        var cfg = _cfg.Climate;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);

                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater)
                    continue;

                int idx = x + y * w;
                var profile = world.SeasonalProfiles[idx];

                int moistureDelta = GetSeasonalMoistDelta(profile, world.CurrentSeason);
                float moisture = (tile.BaseMoisture + moistureDelta) * world.GlobalPrecipitationMultiplier;

                // Storm corridor bonus: autumn only
                if (tile.StaticFlags.HasFlag(TileStaticFlags.IsStormCorridor)
                    && world.CurrentSeason == Season.Autumn)
                    moisture *= cfg.StormCorridorMoistureBonus;

                // Monsoon bonus: Summer only for tropical/monsoon tiles
                if (world.CurrentSeason == Season.Summer && IsMonsoonTile(tile, x, y, world, cfg))
                    moisture *= world.MonsoonIntensityMultiplier;

                // Seasonal swings must not zero out tiles that have any base moisture.
                // Large negative deltas on low-BaseMoisture tiles would collapse food/water
                // formulas — enforce a relative minimum regardless of season or precipitation mult.
                float minMoisture = tile.BaseMoisture * cfg.MinSeasonalMoistureRatio;
                if (moisture < minMoisture) moisture = minMoisture;

                tile.CurrentMoisture = (byte)Math.Clamp((int)moisture, 0, 255);
                world.TileGrid.SetTile(coord, tile);
            }
        }
    }

    private static bool IsMonsoonTile(TileData tile, int x, int y, WorldState world, ClimateConfig cfg)
    {
        // Tropical rainforest is always monsoon
        if ((BiomeType)tile.BiomeType == BiomeType.TropicalRainforest) return true;

        // High moisture + tropical band
        float normalizedLat = y / (float)world.TileGrid.TileHeight;
        bool inTropicalBand = MathF.Abs(normalizedLat - 0.5f) < cfg.TropicalBandHalfWidth;
        return tile.BaseMoisture > cfg.MonsoonMoistureThreshold && inTropicalBand;
    }

    private static int GetSeasonalMoistDelta(SeasonalProfile p, Season s) => s switch
    {
        Season.Spring => p.MoistureDeltaSpring,
        Season.Summer => p.MoistureDeltaSummer,
        Season.Autumn => p.MoistureDeltaAutumn,
        Season.Winter => p.MoistureDeltaWinter,
        _             => 0
    };

    // =========================================================================
    // 1.5.2 — Climate Drift (annual)
    // =========================================================================

    private void RunAnnualDrift(WorldState world, List<PendingEvent> pending)
    {
        var cfg = _cfg.Climate;
        float previousAnomaly = world.GlobalTemperatureAnomaly;

        // Secular trend: accumulates and clamps as before (only when drift rate > 0)
        if (cfg.AnnualTempDriftRate != 0f)
        {
            world.SecularTemperatureAnomaly = Math.Clamp(
                world.SecularTemperatureAnomaly + cfg.AnnualTempDriftRate,
                -cfg.MaxCoolingAnomaly,
                cfg.MaxWarmingAnomaly);
        }

        // Cyclical term: keeps the climate moving long after the secular trend has saturated at
        // its clamp, so a 3k–10k year run doesn't just freeze at the ceiling after a century or two.
        float cyclical = 0f;
        if (cfg.ClimateCycleAmplitude != 0f && cfg.ClimateCyclePeriodYears > 0)
            cyclical = cfg.ClimateCycleAmplitude * MathF.Sin(2f * MathF.PI * world.CurrentYear / cfg.ClimateCyclePeriodYears);

        world.GlobalTemperatureAnomaly = world.SecularTemperatureAnomaly + cyclical;

        if (world.GlobalTemperatureAnomaly != previousAnomaly)
        {
            // Storm corridor shift
            world.StormCorridorNormalizedLat = Math.Clamp(
                world.StormCorridorNormalizedLat + world.GlobalTemperatureAnomaly * cfg.StormCorridorShiftPerDegree,
                0.05f, 0.95f);

            // Monsoon multiplier varies with anomaly
            world.MonsoonIntensityMultiplier = Math.Clamp(
                cfg.MonsoonIntensityMultiplier + world.GlobalTemperatureAnomaly * cfg.MonsoonAnomalySensitivity,
                cfg.MonsoonMultiplierMin, cfg.MonsoonMultiplierMax);
        }

        // Biome reclassification always runs when anomaly is non-zero
        if (world.GlobalTemperatureAnomaly != 0f)
            RunBiomeReclassification(world, pending);
    }

    private void RunBiomeReclassification(WorldState world, List<PendingEvent> pending)
    {
        int w = world.TileGrid.TileWidth, h = world.TileGrid.TileHeight;
        var cfg = _cfg;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);

                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;

                int idx = x + y * w;
                var profile = world.SeasonalProfiles[idx];

                // Compute effective temperature including anomaly
                float normalizedLat = y / (float)h;
                float latScale = 1.0f + MathF.Abs(normalizedLat - 0.5f) * cfg.Climate.LatTemperatureAnomalyScale;
                int effectiveTemp = (int)Math.Clamp(
                    tile.BaseTemperature + GetSeasonalTempDelta(profile, world.CurrentSeason)
                    + world.GlobalTemperatureAnomaly * latScale,
                    0, 255);

                var newBiome = BiomeClassifier.Classify(
                    (byte)effectiveTemp,
                    tile.CurrentMoisture,
                    tile.Elevation,
                    tile.StaticFlags,
                    cfg);

                if ((byte)newBiome != tile.BiomeType)
                {
                    byte oldBiome = tile.BiomeType;
                    tile.BiomeType = (byte)newBiome;
                    world.TileGrid.SetTile(coord, tile);

                    pending.Add(new PendingEvent(
                        EventType.BiomeChanged,
                        coord,
                        CauseEventId: null,
                        JsonSerializer.Serialize(new BiomeChangedPayload(
                            ((BiomeType)oldBiome).ToString(), newBiome.ToString(),
                            world.GlobalTemperatureAnomaly))));
                }
            }
        }
    }

    private static int GetSeasonalTempDelta(SeasonalProfile p, Season s) => s switch
    {
        Season.Spring => p.TempDeltaSpring,
        Season.Summer => p.TempDeltaSummer,
        Season.Autumn => p.TempDeltaAutumn,
        Season.Winter => p.TempDeltaWinter,
        _             => 0
    };

    // =========================================================================
    // 1.5.5 — Sea Level + VolcanicActivityMultiplier Decay (annual)
    // =========================================================================

    private void RunAnnualSeaLevel(WorldState world, List<PendingEvent> pending)
    {
        var cfg = _cfg.Climate;
        if (cfg.AnnualSeaLevelDriftRate == 0f) return;

        float tempFactor = 1.0f + Math.Abs(world.GlobalTemperatureAnomaly) * 0.1f;
        float delta = cfg.AnnualSeaLevelDriftRate * tempFactor;
        float previousLevel = world.CurrentSeaLevel;
        world.CurrentSeaLevel += delta;

        // Reclassify coastal tiles
        ReclassifyCoastalTiles(world);

        if (Math.Abs(world.CurrentSeaLevel - previousLevel) >= cfg.SeaLevelEventThreshold)
        {
            pending.Add(new PendingEvent(
                EventType.SeaLevelChanged,
                Location: null,
                CauseEventId: null,
                JsonSerializer.Serialize(new SeaLevelChangedPayload(
                    previousLevel, world.CurrentSeaLevel, delta))));
        }
    }

    private static void ReclassifyCoastalTiles(WorldState world)
    {
        int w = world.TileGrid.TileWidth, h = world.TileGrid.TileHeight;
        float seaLevelFraction = world.CurrentSeaLevel;
        // Determine new ocean threshold byte value by matching fraction to elevation distribution
        // Quick approximation: seaLevel fraction of 255 gives the threshold elevation
        byte seaLevelByte = (byte)(seaLevelFraction * 255f);

        // Two-pass: first mark ocean, then find new coasts
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);

                bool shouldBeOcean = tile.Elevation <= seaLevelByte;
                bool isOcean = (BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater;

                if (shouldBeOcean && !isOcean)
                {
                    tile.BiomeType = (byte)BiomeType.Ocean;
                    tile.StaticFlags &= ~TileStaticFlags.IsCoastal;
                    world.TileGrid.SetTile(coord, tile);
                }
                else if (!shouldBeOcean && isOcean)
                {
                    // Rising land — assign a real biome now, otherwise it stays permanently
                    // stuck as Ocean/CoastalWater and can never be settled or farmed.
                    int idx = x + y * w;
                    byte effectiveTemp = TileTemperature.Effective(tile, idx, world);
                    tile.StaticFlags &= ~TileStaticFlags.IsCoastal;
                    tile.BiomeType = (byte)BiomeClassifier.Classify(
                        effectiveTemp,
                        tile.CurrentMoisture,
                        tile.Elevation,
                        tile.StaticFlags,
                        world.SimConfig);
                    world.TileGrid.SetTile(coord, tile);
                }
            }
        }

        // Second pass: set IsCoastal on land tiles adjacent to ocean
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);
                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;

                bool hasOceanNeighbor = false;
                int[] nx = { (x + 1) % w, (x - 1 + w) % w, x, x };
                int[] ny = { y, y, Math.Max(0, y - 1), Math.Min(h - 1, y + 1) };
                for (int n = 0; n < 4; n++)
                {
                    var nb = world.TileGrid.GetTile(new TileCoord(nx[n], ny[n]));
                    if ((BiomeType)nb.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater)
                    { hasOceanNeighbor = true; break; }
                }

                bool wasCoastal = tile.StaticFlags.HasFlag(TileStaticFlags.IsCoastal);
                if (hasOceanNeighbor != wasCoastal)
                {
                    if (hasOceanNeighbor) tile.StaticFlags |= TileStaticFlags.IsCoastal;
                    else tile.StaticFlags &= ~TileStaticFlags.IsCoastal;
                    world.TileGrid.SetTile(coord, tile);
                }
            }
        }
    }

    private void VolcanicMultiplierDecay(WorldState world)
    {
        float rate = _cfg.Climate.VolcanicDecayRate;
        world.VolcanicActivityMultiplier = MathF.Max(1.0f,
            world.VolcanicActivityMultiplier + (1.0f - world.VolcanicActivityMultiplier) * rate);
    }

    // =========================================================================
    // 1.5.4 — Resource Dynamics (annual)
    // =========================================================================

    // =========================================================================
    // 1.5.3 — Natural Disaster System
    // =========================================================================

    private void RunDisasterTick(WorldState world, List<PendingEvent> pending)
    {
        RunVolcanicEruptions(world, pending);
        RunEarthquakes(world, pending);
        RunWildfires(world, pending);
        RunFloods(world, pending);
        TickDownActiveDisasters(world);
    }

    private void RunVolcanicEruptions(WorldState world, List<PendingEvent> pending)
    {
        var dcfg = _cfg.Disasters;
        foreach (var (cx, cy, chunk) in world.TileGrid.AllChunksWithCoords())
        {
            if (!chunk.SummaryFlags.HasFlag(ChunkSummaryFlags.HasVolcanicTile)) continue;
            foreach (var (coord, tile) in chunk.AllTiles(cx, cy))
            {
                if (!tile.StaticFlags.HasFlag(TileStaticFlags.IsVolcanic)) continue;
                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;
                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, coord.X, coord.Y, DisasterSalts.VolcanicEruption);
                float prob = dcfg.VolcanicEruptionProbabilityPerTick * world.VolcanicActivityMultiplier;
                if (roll >= prob) continue;
                var eruption = new PendingEvent(EventType.VolcanicEruption, coord, null,
                    JsonSerializer.Serialize(new DisasterPayload(dcfg.VolcanicAshIntensity))).Anchored(world);
                pending.Add(eruption);
                AddDisaster(world, coord, new ActiveDisaster(DisasterType.VolcanicAsh, dcfg.VolcanicAshIntensity, dcfg.VolcanicAshDurationTicks, eruption.Id!.Value),
                    pending, dcfg.VolcanicEruptionSettlementDamage);
                world.VolcanicActivityMultiplier = MathF.Min(
                    world.VolcanicActivityMultiplier + dcfg.VolcanicActivityBoost,
                    dcfg.VolcanicActivityMultiplierCap);
            }
        }
    }

    private void RunEarthquakes(WorldState world, List<PendingEvent> pending)
    {
        var dcfg = _cfg.Disasters;
        foreach (var (cx, cy, chunk) in world.TileGrid.AllChunksWithCoords())
        {
            if (!chunk.SummaryFlags.HasFlag(ChunkSummaryFlags.HasFaultLineTile)) continue;
            foreach (var (coord, tile) in chunk.AllTiles(cx, cy))
            {
                if (!tile.StaticFlags.HasFlag(TileStaticFlags.IsFaultLine)) continue;
                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;
                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, coord.X, coord.Y, DisasterSalts.Earthquake);
                if (roll >= dcfg.EarthquakeProbabilityPerTick) continue;
                var quake = new PendingEvent(EventType.EarthquakeOccurred, coord, null,
                    JsonSerializer.Serialize(new DisasterPayload(dcfg.EarthquakeIntensity))).Anchored(world);
                pending.Add(quake);
                AddDisaster(world, coord, new ActiveDisaster(DisasterType.SeismicDamage, dcfg.EarthquakeIntensity, dcfg.EarthquakeDecayTicks, quake.Id!.Value),
                    pending, dcfg.EarthquakeSettlementDamage);
            }
        }
    }

    private void RunWildfires(WorldState world, List<PendingEvent> pending)
    {
        if (world.CurrentSeason is not (Season.Summer or Season.Autumn)) return;
        var dcfg = _cfg.Disasters;

        // Ignition pass
        foreach (var (cx, cy, chunk) in world.TileGrid.AllChunksWithCoords())
        {
            if (!chunk.SummaryFlags.HasFlag(ChunkSummaryFlags.HasForestTile)) continue;
            foreach (var (coord, tile) in chunk.AllTiles(cx, cy))
            {
                if (!IsForestBiome((BiomeType)tile.BiomeType)) continue;
                if (HasActiveDisasterType(world, coord, DisasterType.Wildfire)) continue;

                float prob = dcfg.WildfireIgnitionProbabilityPerTick;
                if (tile.CurrentMoisture < dcfg.WildfireDryMoistureThreshold)
                    prob *= dcfg.WildfireIgnitionDryMultiplier;
                int tileIdx = coord.X + coord.Y * world.TileGrid.TileWidth;
                if (TileTemperature.Effective(tile, tileIdx, world) > dcfg.WildfireHotTemperatureThreshold)
                    prob *= dcfg.WildfireIgnitionHotMultiplier;

                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, coord.X, coord.Y, DisasterSalts.Wildfire);
                if (roll >= prob) continue;
                var fire = new PendingEvent(EventType.WildfireOccurred, coord, null,
                    JsonSerializer.Serialize(new DisasterPayload(dcfg.WildfireIntensity))).Anchored(world);
                pending.Add(fire);
                AddDisaster(world, coord, new ActiveDisaster(DisasterType.Wildfire, dcfg.WildfireIntensity, dcfg.WildfireMaxTicks, fire.Id!.Value),
                    pending, dcfg.WildfireSettlementDamage);
            }
        }

        // Spread pass — iterate all tiles that already have an active wildfire
        int w = world.TileGrid.TileWidth, h = world.TileGrid.TileHeight;
        var activeFires = world.ActiveTileDisasters
            .Where(kv => kv.Value.Any(d => d.Type == DisasterType.Wildfire))
            .Select(kv => kv.Key)
            .ToList();

        var spreadNeighbors = new TileCoord[4];
        foreach (var coord in activeFires)
        {
            spreadNeighbors[0] = new TileCoord(((coord.X + 1) % w + w) % w, coord.Y);
            spreadNeighbors[1] = new TileCoord(((coord.X - 1) % w + w) % w, coord.Y);
            spreadNeighbors[2] = new TileCoord(coord.X, Math.Clamp(coord.Y - 1, 0, h - 1));
            spreadNeighbors[3] = new TileCoord(coord.X, Math.Clamp(coord.Y + 1, 0, h - 1));
            foreach (var nb in spreadNeighbors)
            {
                var nbTile = world.TileGrid.GetTile(nb);
                if (!IsForestBiome((BiomeType)nbTile.BiomeType)) continue;
                if (HasActiveDisasterType(world, nb, DisasterType.Wildfire)) continue;

                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, nb.X, nb.Y, DisasterSalts.WildfireSpread);
                if (roll >= dcfg.WildfireSpreadProbabilityPerTick) continue;
                // No new PendingEvent for spread — shares root fire's causal chain
                var sourceFire = world.ActiveTileDisasters[coord].First(d => d.Type == DisasterType.Wildfire);
                AddDisaster(world, nb, new ActiveDisaster(DisasterType.Wildfire, dcfg.WildfireIntensity, dcfg.WildfireMaxTicks, sourceFire.OriginEventId),
                    pending, dcfg.WildfireSettlementDamage);
            }
        }
    }

    private void RunFloods(WorldState world, List<PendingEvent> pending)
    {
        if (world.CurrentSeason is not (Season.Spring or Season.Summer)) return;
        var dcfg = _cfg.Disasters;

        foreach (var (cx, cy, chunk) in world.TileGrid.AllChunksWithCoords())
        {
            if (!chunk.SummaryFlags.HasFlag(ChunkSummaryFlags.HasRiverTile)) continue;
            foreach (var (coord, tile) in chunk.AllTiles(cx, cy))
            {
                if (!tile.StaticFlags.HasFlag(TileStaticFlags.HasRiver)) continue;
                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;

                float prob = dcfg.FloodIgnitionProbabilityPerTick;
                if (tile.CurrentMoisture >= dcfg.FloodWetMoistureThreshold)
                    prob *= dcfg.FloodWetMultiplier;

                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, coord.X, coord.Y, DisasterSalts.Flood);
                if (roll >= prob) continue;

                var flood = new PendingEvent(EventType.FloodOccurred, coord, null,
                    JsonSerializer.Serialize(new DisasterPayload(dcfg.FloodOriginIntensity))).Anchored(world);
                pending.Add(flood);
                AddDisaster(world, coord, new ActiveDisaster(DisasterType.Flood, dcfg.FloodOriginIntensity, dcfg.FloodOriginTicks, flood.Id!.Value),
                    pending, dcfg.FloodSettlementDamage);

                foreach (var nb in world.GetTilesInRadius(coord, dcfg.FloodSpreadRadius))
                {
                    if (nb == coord) continue;
                    var nbTile = world.TileGrid.GetTile(nb);
                    if ((BiomeType)nbTile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;
                    AddDisaster(world, nb, new ActiveDisaster(DisasterType.Flood, dcfg.FloodSpreadIntensity, dcfg.FloodSpreadTicks, flood.Id!.Value),
                        pending, dcfg.FloodSettlementDamage);
                }
            }
        }
    }

    private static void TickDownActiveDisasters(WorldState world)
    {
        var toRemove = new List<TileCoord>();

        foreach (var (coord, list) in world.ActiveTileDisasters)
        {
            bool wildfireExpired = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var d = list[i];
                if (d.TicksRemaining < 0) continue; // indefinite (e.g. volcanic ash deposit)
                if (d.TicksRemaining <= 1)
                {
                    if (d.Type == DisasterType.Wildfire) wildfireExpired = true;
                    list.RemoveAt(i);
                }
                else
                {
                    list[i] = d with { TicksRemaining = d.TicksRemaining - 1 };
                }
            }

            if (list.Count == 0)
            {
                toRemove.Add(coord);
                var tile = world.TileGrid.GetTile(coord);
                tile.DynFlags &= ~TileDynFlags.HasActiveDisaster;
                if (wildfireExpired && IsForestBiome((BiomeType)tile.BiomeType))
                    tile.DynFlags |= TileDynFlags.RecentlyBurned;
                world.TileGrid.SetTile(coord, tile);
            }
        }

        foreach (var coord in toRemove)
            world.ActiveTileDisasters.Remove(coord);
    }

    private void RunDroughtsAnnual(WorldState world, List<PendingEvent> pending)
    {
        var dcfg = _cfg.Disasters;

        // Tick down existing droughts
        for (int i = world.ActiveDroughts.Count - 1; i >= 0; i--)
        {
            var d = world.ActiveDroughts[i];
            if (d.SeasonsRemaining <= 1)
            {
                world.ActiveDroughts.RemoveAt(i);
                pending.Add(new PendingEvent(EventType.DroughtEnded, null, null, "{}")
                    .CausedBy(d.OriginEventId, CauseKind.Consequence));
            }
            else
            {
                world.ActiveDroughts[i] = d with { SeasonsRemaining = d.SeasonsRemaining - 1 };
            }
        }

        // Attempt new drought per (latBand, biome) pair — one roll per unique combination
        int h = world.TileGrid.TileHeight, w = world.TileGrid.TileWidth;
        var seen = new HashSet<(int, BiomeType)>();

        for (int y = 0; y < h; y++)
        {
            int latBand = y / Math.Max(1, h / 4);
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);
                var biome = (BiomeType)tile.BiomeType;
                if (biome is BiomeType.Ocean or BiomeType.CoastalWater) continue;

                if (!seen.Add((latBand, biome))) continue;
                if (world.ActiveDroughts.Any(d => d.LatitudeBandIndex == latBand && d.AffectedBiome == biome)) continue;

                float prob = dcfg.DroughtProbabilityPerYear;
                if (world.GlobalPrecipitationMultiplier < dcfg.DroughtPrecipitationThreshold)
                    prob *= dcfg.DroughtDroughtMultiplier;

                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, latBand, (int)biome, DisasterSalts.DroughtCheck);
                if (roll >= prob) continue;

                int seasons = Math.Clamp(
                    dcfg.DroughtMinSeasons + (int)(roll / Math.Max(prob, 0.001f) * (dcfg.DroughtMaxSeasons - dcfg.DroughtMinSeasons)),
                    dcfg.DroughtMinSeasons, dcfg.DroughtMaxSeasons);
                var drought = new PendingEvent(EventType.DroughtBegan, null, null, "{}").Anchored(world);
                pending.Add(drought);
                world.ActiveDroughts.Add(new ActiveDrought(latBand, biome, 0.7f, seasons, drought.Id!.Value));
            }
        }
    }

    // =========================================================================
    // M16 16.1 — Blight (crop disease). Settlement-scoped: unlike the tile-scoped disasters
    // above, blight is rolled per settlement and keyed by the settlement's own tile, reusing
    // ActiveTileDisasters/ApplyDisasterConsequences rather than a new state track.
    // =========================================================================

    private void RunBlightAnnual(WorldState world, List<PendingEvent> pending)
    {
        var dcfg = _cfg.Disasters;

        foreach (var (tile, stub) in world.Settlements)
        {
            if (HasActiveDisasterType(world, tile, DisasterType.Blight)) continue;

            float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, tile.X, tile.Y, DisasterSalts.Blight);
            if (roll >= dcfg.BlightProbabilityPerYear) continue;

            // No settlement-Health damage — blight's toll is food/fertility, not structural.
            var blight = new PendingEvent(EventType.BlightBegan, tile, null,
                JsonSerializer.Serialize(new DisasterPayload(dcfg.BlightIntensity)),
                CivId: stub.CivId.Value, SettlementName: stub.Name).Anchored(world);
            pending.Add(blight);
            AddDisaster(world, tile,
                new ActiveDisaster(DisasterType.Blight, dcfg.BlightIntensity, dcfg.BlightDurationTicks, blight.Id!.Value),
                pending, settlementDamageBase: 0);

            if (stub.ResourceStores is { Count: > 0 } stores && stores.TryGetValue("food", out float foodStore) && foodStore > 0)
            {
                var updated = new Dictionary<string, float>(stores, StringComparer.OrdinalIgnoreCase)
                {
                    ["food"] = foodStore * (1f - dcfg.BlightFoodStoreDestructionFraction)
                };
                world.Settlements[tile] = world.Settlements[tile] with { ResourceStores = updated };
            }
        }
    }

    // =========================================================================
    // M16 16.1b — Harsh winter. Global, not tile-or-settlement-scoped: a single world-wide
    // counter (WorldState.HarshWinterTicksRemaining) consumed by PopulationDynamicsPhase
    // (extra settlement decay) and CharacterBehaviorPhase (extra character Health drain).
    // =========================================================================

    private void RunHarshWinterAnnual(WorldState world, List<PendingEvent> pending)
    {
        if (world.HarshWinterTicksRemaining > 0) return;

        var dcfg = _cfg.Disasters;
        float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, 0, 0, DisasterSalts.HarshWinterCheck);
        if (roll >= dcfg.HarshWinterProbabilityPerYear) return;

        world.HarshWinterTicksRemaining = dcfg.HarshWinterDurationTicks;
        var winter = new PendingEvent(EventType.HarshWinterBegan, null, null, "{}").Anchored(world);
        world.HarshWinterEventId = winter.Id!.Value;
        pending.Add(winter);
    }

    private static void TickDownHarshWinter(WorldState world)
    {
        if (world.HarshWinterTicksRemaining > 0)
            world.HarshWinterTicksRemaining--;
    }

    private void AddDisaster(WorldState world, TileCoord coord, ActiveDisaster disaster,
        List<PendingEvent> pending, int settlementDamageBase)
    {
        if (!world.ActiveTileDisasters.TryGetValue(coord, out var list))
            world.ActiveTileDisasters[coord] = list = new List<ActiveDisaster>();
        list.Add(disaster);

        var tile = world.TileGrid.GetTile(coord);
        tile.DynFlags |= TileDynFlags.HasActiveDisaster;
        world.TileGrid.SetTile(coord, tile);

        ApplyDisasterConsequences(world, coord, disaster.Type, disaster.OriginEventId, settlementDamageBase, pending);
    }

    // M16 16.0 — settlement/improvement consequences applied once at disaster onset (ignition/
    // spread-onset), reusing the same Health-damage/RegisterRuin substrate as war-raid damage
    // so disasters get the same multi-year recovery arc for free.
    private void ApplyDisasterConsequences(
        WorldState world, TileCoord coord, DisasterType type, EventId origin, int settlementDamageBase, List<PendingEvent> pending)
    {
        var dcfg = _cfg.Disasters;

        if (world.ImprovementMap.TryGetValue(coord, out var improvement))
        {
            float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentTick, coord.X, coord.Y, DisasterSalts.ImprovementDestruction);
            if (roll < dcfg.ImprovementDestructionChance)
            {
                world.ImprovementMap.Remove(coord);
                pending.Add(new PendingEvent(EventType.ImprovementDestroyed, coord, null,
                    JsonSerializer.Serialize(new ImprovementDestroyedPayload(improvement.Type.ToString(), type.ToString())),
                    new[] { improvement.BuilderId.Value })
                    .CausedBy(origin, CauseKind.Consequence));
            }
        }

        if (settlementDamageBase <= 0) return;
        if (!world.Settlements.TryGetValue(coord, out var settlement)) return;

        int newHealth = settlement.Health - settlementDamageBase;
        if (newHealth <= 0)
        {
            world.Settlements.Remove(coord);
            world.PushCause(settlement.CivId, CauseCategory.Disaster, origin);
            int timesSettled = CivTracker.RegisterRuin(coord, settlement, "disaster", world, pending, origin);
            pending.Add(new PendingEvent(EventType.SettlementDestroyed, coord, null,
                JsonSerializer.Serialize(new SettlementDestroyedByDisasterPayload(type.ToString(), timesSettled)),
                CivId: settlement.CivId.Value, SettlementName: settlement.Name)
                .CausedBy(origin, CauseKind.Consequence));
        }
        else
        {
            world.Settlements[coord] = settlement with { Health = newHealth };
            world.PushCause(settlement.CivId, CauseCategory.Disaster, origin);
            pending.Add(new PendingEvent(EventType.SettlementDamagedByDisaster, coord, null,
                JsonSerializer.Serialize(new SettlementDamagedByDisasterPayload(type.ToString(), settlementDamageBase, newHealth)),
                CivId: settlement.CivId.Value, SettlementName: settlement.Name)
                .CausedBy(origin, CauseKind.Consequence));
        }
    }

    private static bool HasActiveDisasterType(WorldState world, TileCoord coord, DisasterType type) =>
        world.ActiveTileDisasters.TryGetValue(coord, out var list) && list.Any(d => d.Type == type);

    private static bool IsForestBiome(BiomeType b) =>
        b is BiomeType.TemperateForest or BiomeType.TropicalRainforest or BiomeType.BorealForest;

    // =========================================================================
    // 1.5.4 — Resource Dynamics (annual)
    // =========================================================================

    private void RunAnnualResourceDynamics(WorldState world)
    {
        var cfg = _cfg.WorldGen.Resources;
        var dcfg = _cfg.Disasters;
        int w = world.TileGrid.TileWidth, h = world.TileGrid.TileHeight;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var coord = new TileCoord(x, y);
                var tile = world.TileGrid.GetTile(coord);

                if ((BiomeType)tile.BiomeType is BiomeType.Ocean or BiomeType.CoastalWater) continue;

                int latBand = y / Math.Max(1, h / 4);
                var biome = (BiomeType)tile.BiomeType;
                bool inDrought = world.ActiveDroughts
                    .Any(d => d.LatitudeBandIndex == latBand && d.AffectedBiome == biome);

                int fertility = tile.Fertility;

                if (inDrought)
                {
                    // Drought reduces fertility but can't push below the floor.
                    // Without a floor, long droughts permanently zero marginal tiles;
                    // recovery at 3/year then takes decades on a tile near 0.
                    fertility = Math.Max(cfg.DroughtFertilityFloor,
                                         fertility - cfg.DroughtFertilityPenaltyPerSeason);
                }
                else if (HasActiveDisasterType(world, coord, DisasterType.VolcanicAsh))
                {
                    // M16 16.0 — ash-driven famine: same shape as drought (penalty + floor),
                    // recovers naturally via the branch below once VolcanicAshDurationTicks expires.
                    fertility = Math.Max(dcfg.VolcanicAshFertilityFloor,
                                         fertility - dcfg.VolcanicAshFertilityPenalty);
                }
                else if (HasActiveDisasterType(world, coord, DisasterType.Blight))
                {
                    // M16 16.1 — blight suppresses fertility on the settlement's own tile
                    // in addition to the direct food-store hit taken at onset.
                    fertility = Math.Max(dcfg.BlightFertilityFloor,
                                         fertility - dcfg.BlightFertilityPenalty);
                }
                else
                {
                    // Natural recovery — tiles below some baseline recover 1 per year
                    if (fertility < 200)
                        fertility = Math.Min(255, fertility + cfg.FertilityRecoveryPerYear);
                }

                // Post-fire boost: tile where wildfire just expired this tick
                if (tile.DynFlags.HasFlag(TileDynFlags.RecentlyBurned))
                {
                    fertility = Math.Min(255, fertility + cfg.PostFireFertilityBoost);
                    tile.DynFlags &= ~TileDynFlags.RecentlyBurned;
                }

                if ((byte)fertility != tile.Fertility)
                {
                    tile.Fertility = (byte)fertility;
                    world.TileGrid.SetTile(coord, tile);
                }
            }
        }
    }
}
