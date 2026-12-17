using System.Runtime.InteropServices;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities;
using WorldEngine.Sim.Entities.Artifacts;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Economy;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.Tiles.LocalScale;
using WorldEngine.Sim.World;
using WorldEngine.Sim.WorldGen;
using WorldEngine.Sim.WorldGen.Layers;

namespace WorldEngine.Sim.Persistence;

/// <summary>
/// Maps between WorldState and WorldStateDto.
/// SeasonalProfiles are regenerated from seed and dimensions; the tile grid is saved as-is.
/// </summary>
internal static class WorldStateMapper
{
    // ── Key helpers ──────────────────────────────────────────────────────────
    private static string TileKey(TileCoord c) => $"{c.X},{c.Y}";
    private static TileCoord ParseTile(string s)
    {
        var i = s.IndexOf(',');
        return new TileCoord(int.Parse(s[..i]), int.Parse(s[(i + 1)..]));
    }

    // Local-scale position foundation (M11 11.6)
    private static string ChunkKey(ChunkCoord c) => $"{c.WorldTile.X},{c.WorldTile.Y},{c.ChunkX},{c.ChunkY}";
    private static ChunkCoord ParseChunk(string s)
    {
        var parts = s.Split(',');
        return new ChunkCoord(new TileCoord(int.Parse(parts[0]), int.Parse(parts[1])), int.Parse(parts[2]), int.Parse(parts[3]));
    }
    private static string LocalKey(LocalTileCoord c) => $"{c.X},{c.Y}";
    private static LocalTileCoord ParseLocal(string s)
    {
        var i = s.IndexOf(',');
        return new LocalTileCoord(byte.Parse(s[..i]), byte.Parse(s[(i + 1)..]));
    }

    // ── ToDto ────────────────────────────────────────────────────────────────
    public static WorldStateDto ToDto(WorldState w)
    {
        return new WorldStateDto(
            Seed:                        w.Config.Seed,
            WidthKm:                     w.Config.WidthKm,
            HeightKm:                    w.Config.HeightKm,
            TileWidthKm:                 w.Config.TileWidthKm,
            CurrentYear:                 w.CurrentYear,
            CurrentSeason:               (int)w.CurrentSeason,
            CurrentTick:                 w.CurrentTick,
            GlobalTemperatureAnomaly:    w.GlobalTemperatureAnomaly,
            SecularTemperatureAnomaly:   w.SecularTemperatureAnomaly,
            CurrentSeaLevel:             w.CurrentSeaLevel,
            GlobalPrecipitationMultiplier: w.GlobalPrecipitationMultiplier,
            StormCorridorNormalizedLat:  w.StormCorridorNormalizedLat,
            StormCorridorHalfWidth:      w.StormCorridorHalfWidth,
            MonsoonIntensityMultiplier:  w.MonsoonIntensityMultiplier,
            VolcanicActivityMultiplier:  w.VolcanicActivityMultiplier,
            HarshWinterTicksRemaining:   w.HarshWinterTicksRemaining,
            NextCivId:                   w.NextCivId,
            ResourceRegistry:            MapResourceRegistry(w),
            ActiveTileDisasters:         MapActiveTileDisasters(w),
            ActiveDroughts:              MapActiveDroughts(w),
            Civilizations:               MapCivilizations(w),
            Settlements:                 MapSettlements(w),
            Ruins:                       MapRuins(w),
            TerritoryMap:                MapTerritoryMap(w),
            ImprovementMap:              MapImprovementMap(w),
            Entities:                    MapEntities(w),
            Relationships:               MapRelationships(w),
            NameOrdinals:                new Dictionary<string, int>(w.NameOrdinals, StringComparer.OrdinalIgnoreCase),
            ActiveFounders:              w.ActiveFounders.Select(e => e.Value).ToList(),
            BeastEmergenceSchedule:      w.BeastEmergenceSchedule
                                          .Select(e => new BeastEmergenceEntryDto(e.EmergenceYear, e.SpeciesId))
                                          .ToList(),
            WatchedEntityId:             w.WatchedEntityId?.Value,
            WatchedEntityKind:           w.WatchedEntityId.HasValue ? (int)w.WatchedEntityKind : null,
            PendingEmissaries:           w.PendingEmissaries
                                          .Select(e => new PendingEmissaryDto(
                                              e.FromCiv.Value, e.ToCiv.Value,
                                              (int)e.Purpose, e.DepartedYear, e.ArrivalYear, e.SurvivalChance))
                                          .ToList(),
            Organizations:               MapOrganizations(w),
            NextOrganizationId:          w.NextOrganizationId,
            GlobalPriceIndex:            w.GlobalPriceIndex,
            WealthDrops:                 w.WealthDrops
                                          .Select(d => new WealthDropDto(TileKey(d.Location), d.Amount, d.CreatedTick))
                                          .ToList(),
            TradeRoutes:                 MapTradeRoutes(w),
            TradeRouteFormationProgress: w.TradeRouteFormationProgress
                                          .ToDictionary(kv => RouteKey(kv.Key), kv => kv.Value),
            Artifacts:                   MapArtifacts(w),
            Tiles:                       MapTiles(w.TileGrid),
            LastAnnualTickYear:          w.LastAnnualTickYear,
            NextArtifactId:              w.NextArtifactId,
            NextEventId:                 w.NextEventId,
            OriginEvents:                new Dictionary<string, long>(w.OriginEvents),
            HarshWinterEventId:          w.HarshWinterEventId.Value);
    }

    private static byte[] MapTiles(TileGrid grid)
    {
        var tiles = new TileData[grid.TileWidth * grid.TileHeight];
        for (int y = 0; y < grid.TileHeight; y++)
            for (int x = 0; x < grid.TileWidth; x++)
                tiles[y * grid.TileWidth + x] = grid.GetTile(new TileCoord(x, y));
        return MemoryMarshal.AsBytes(tiles.AsSpan()).ToArray();
    }

    private static void RestoreTiles(byte[] bytes, TileGrid grid)
    {
        var tiles = MemoryMarshal.Cast<byte, TileData>(bytes);
        if (tiles.Length != grid.TileWidth * grid.TileHeight)
            throw new InvalidOperationException("Saved tile data does not match the world's dimensions.");
        for (int y = 0; y < grid.TileHeight; y++)
            for (int x = 0; x < grid.TileWidth; x++)
                grid.SetTile(new TileCoord(x, y), tiles[y * grid.TileWidth + x]);
    }

    private static List<ArtifactDto> MapArtifacts(WorldState w) =>
        w.Artifacts.Values.Select(a => new ArtifactDto(
            Id:                  a.Id.Value,
            Name:                a.Name,
            Category:            (int)a.Category,
            CreatedYear:         a.CreatedYear,
            CreatorId:           a.CreatorId,
            CreatorName:         a.CreatorName,
            Origin:              a.Origin,
            Quality:             a.Quality,
            OwnerKind:           (int)a.Owner.Kind,
            OwnerCharacterId:    a.Owner.CharacterId,
            OwnerSettlementTile: TileKey(a.Owner.SettlementTile),
            IsDestroyed:         a.IsDestroyed,
            DestroyedYear:       a.DestroyedYear,
            RuinOriginSettlementName: a.RuinOriginSettlementName,
            RuinOriginCivId:          a.RuinOriginCivId,
            RuinOriginYear:           a.RuinOriginYear))
        .ToList();

    private static string RouteKey(TradeRouteKey k) => $"{TileKey(k.TileA)}|{TileKey(k.TileB)}";

    private static TradeRouteKey ParseRouteKey(string s)
    {
        int sep = s.IndexOf('|');
        return new TradeRouteKey(ParseTile(s[..sep]), ParseTile(s[(sep + 1)..]));
    }

    private static List<TradeRouteDto> MapTradeRoutes(WorldState w) =>
        w.TradeRoutes.Values.Select(r => new TradeRouteDto(
            TileA:                    TileKey(r.TileA),
            TileB:                    TileKey(r.TileB),
            Status:                   (int)r.Status,
            FormedYear:               r.FormedYear,
            ConsecutiveCaravanLosses: r.ConsecutiveCaravanLosses,
            SeveredSinceTick:         r.SeveredSinceTick,
            InTransit:                r.InTransit is { } cv
                ? new CaravanDto(cv.MerchantId.Value, TileKey(cv.HomeTile), TileKey(cv.DestTile),
                                  cv.Resource, cv.Quantity, cv.DepartTick, cv.ArrivalTick)
                : null,
            LastEventId:              r.LastEventId.Value))
        .ToList();

    private static List<OrganizationDto> MapOrganizations(WorldState w) =>
        w.Organizations.Values.Select(o => new OrganizationDto(
            Id:                      o.Id.Value,
            Kind:                    (int)o.Kind,
            Name:                    o.Name,
            LeaderId:                o.LeaderId.Value,
            FoundedYear:             o.FoundedYear,
            Members:                 o.Members
                                      .Select(kv => new MembershipDto(kv.Key.Value, (int)kv.Value.Role, kv.Value.Loyalty, kv.Value.CivId.Value))
                                      .ToList(),
            Allies:                  o.Allies.Select(a => a.Value).ToList(),
            Treasury:                o.Treasury,
            HomeSettlementCoord:     o.HomeSettlementCoord.HasValue ? TileKey(o.HomeSettlementCoord.Value) : null,
            TreasuryInsolvencyFlagged: o.TreasuryInsolvencyFlagged,
            IsExtinct:                 o.IsExtinct,
            VacatedByEventId:          o.VacatedByEventId.Value,
            FoundingEventId:           o.FoundingEventId.Value,
            ReligionArchetypeId:       o.ReligionArchetypeId))
        .ToList();

    private static Dictionary<string, List<ResourceDepositDto>> MapResourceRegistry(WorldState w)
    {
        var result = new Dictionary<string, List<ResourceDepositDto>>(w.ResourceRegistry.Count);
        foreach (var (tile, deposits) in w.ResourceRegistry)
            result[TileKey(tile)] = deposits.Select(d => new ResourceDepositDto(d.DepositType, d.Quality, d.Depth)).ToList();
        return result;
    }

    private static Dictionary<string, List<ActiveDisasterDto>> MapActiveTileDisasters(WorldState w)
    {
        var result = new Dictionary<string, List<ActiveDisasterDto>>(w.ActiveTileDisasters.Count);
        foreach (var (tile, disasters) in w.ActiveTileDisasters)
            result[TileKey(tile)] = disasters.Select(d => new ActiveDisasterDto(
                (int)d.Type, d.Intensity, d.TicksRemaining, d.OriginEventId.Value)).ToList();
        return result;
    }

    private static List<ActiveDroughtDto> MapActiveDroughts(WorldState w) =>
        w.ActiveDroughts.Select(d => new ActiveDroughtDto(
            d.LatitudeBandIndex, (int)d.AffectedBiome, d.Intensity, d.SeasonsRemaining, d.OriginEventId.Value)).ToList();

    private static List<CivilizationDto> MapCivilizations(WorldState w) =>
        w.Civilizations.Values.Select(MapCiv).ToList();

    private static CivilizationDto MapCiv(Civilization c)
    {
        var cityTerr = new Dictionary<string, List<string>>(c.CityTerritories.Count);
        foreach (var (city, tiles) in c.CityTerritories)
            cityTerr[TileKey(city)] = tiles.Select(TileKey).ToList();

        var knownCivs = new Dictionary<string, CivContactDto>(c.KnownCivs.Count);
        foreach (var (targetId, contact) in c.KnownCivs)
            knownCivs[targetId.Value.ToString()] = new CivContactDto(
                contact.KnownCivId.Value, contact.YearFirstContact, contact.YearLastContact,
                (int)contact.BestSource, TileKey(contact.CapitalTile), contact.Confidence);

        return new CivilizationDto(
            Id:                      c.Id.Value,
            Name:                    c.Name,
            FounderId:               c.FounderId.Value,
            RulerId:                 c.RulerId.Value,
            OrgId:                   c.OrgId?.Value,
            CapitalTile:             TileKey(c.CapitalTile),
            FoundedYear:             c.FoundedYear,
            IsCollapsed:             c.IsCollapsed,
            CollapseYear:            c.CollapseYear,
            LastSettlementFoundedYear: c.LastSettlementFoundedYear,
            SettlementCount:         c.SettlementCount,
            ColonyCount:             c.ColonyCount,
            TotalPopulation:         c.TotalPopulation,
            SuccessionCrisisEndYear: c.SuccessionCrisisEndYear,
            RulerCount:              c.RulerCount,
            TotalWarsInitiated:      c.TotalWarsInitiated,
            TotalSuccessions:        c.TotalSuccessions,
            TotalSettlementsFounded: c.TotalSettlementsFounded,
            NearCollapseCount:       c.NearCollapseCount,
            TotalScholarDiscoveries: c.TotalScholarDiscoveries,
            Members:                 c.Members.Select(e => e.Value).ToList(),
            BorderTension:           c.BorderTension.ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            WarsAgainst:             c.WarsAgainst.ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            PeaceTreaties:           c.PeaceTreaties.ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            WarHistory:              c.WarHistory.ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            CulturalTraits:          c.CulturalTraits.Select(t => t.ToString()).ToList(),
            CityTerritories:         cityTerr,
            CulturalProfile:         c.CulturalProfile is null ? null : new CulturalProfileDto(
                c.CulturalProfile.AncestryId,
                c.CulturalProfile.ArchitecturalStyle,
                c.CulturalProfile.SettlementDescriptor,
                c.CulturalProfile.ArtisticTraditions,
                c.CulturalProfile.ActiveTraits,
                c.CulturalProfile.DominantBiome),
            KnownCivs:               knownCivs,
            ActiveEmissaryCountByTarget: c.ActiveEmissaryCountByTarget
                .ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            WarBattleWins: c.WarBattleWins
                .ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value),
            KnownAncestries: c.KnownAncestries.ToList(),
            WarDeclaredEvents: c.WarDeclaredEvents.ToDictionary(kv => kv.Key.Value.ToString(), kv => kv.Value.Value),
            Causes: c.Causes.Entries.Select(e => new CauseEntryDto(e.Event.Value, (int)e.Category, e.Weight, e.Year)).ToList(),
            KnownSpecies:    c.KnownSpecies.ToList());
    }

    private static Dictionary<string, SettlementStubDto> MapSettlements(WorldState w)
    {
        var result = new Dictionary<string, SettlementStubDto>(w.Settlements.Count);
        foreach (var (tile, s) in w.Settlements)
            result[TileKey(tile)] = new SettlementStubDto(
                s.FounderId.Value, s.CivId.Value, TileKey(s.Tile), s.FoundedYear,
                s.Population, s.Health, s.Name, s.PopulationF, s.LastCrystalThresh,
                s.FoodPressureRatio, s.WaterPressureRatio, s.LastStrainEventTick,
                s.ResourceLedger is null ? null : new Dictionary<string, float>(s.ResourceLedger),
                s.FertilityMultiplier, s.ConqueredYear, s.ConqueredFromCivId,
                s.ResourceStores is null ? null : new Dictionary<string, float>(s.ResourceStores),
                s.CarryingCapacity, s.IsColony, s.IsInfected, s.InfectedSinceYear,
                s.SmoothedCapacity, s.Unrest, s.Specialization, s.SpecializationStrength,
                s.InfectionEventId.Value);
        return result;
    }

    private static Dictionary<string, RuinRecordDto> MapRuins(WorldState w)
    {
        var result = new Dictionary<string, RuinRecordDto>(w.Ruins.Count);
        foreach (var (tile, r) in w.Ruins)
            result[TileKey(tile)] = new RuinRecordDto(
                TileKey(r.Tile), r.SettlementName, r.OriginalCivId.Value, r.DestroyedYear, r.Cause, r.TimesSettled);
        return result;
    }

    private static Dictionary<string, string> MapTerritoryMap(WorldState w)
    {
        var result = new Dictionary<string, string>(w.TerritoryMap.Count);
        foreach (var (tile, city) in w.TerritoryMap)
            result[TileKey(tile)] = TileKey(city);
        return result;
    }

    private static Dictionary<string, TileImprovementDto> MapImprovementMap(WorldState w)
    {
        var result = new Dictionary<string, TileImprovementDto>(w.ImprovementMap.Count);
        foreach (var (tile, imp) in w.ImprovementMap)
            result[TileKey(tile)] = new TileImprovementDto(
                (int)imp.Type, TileKey(imp.CityTile), imp.BuiltYear, imp.BuilderId.Value);
        return result;
    }

    private static List<EntityDto> MapEntities(WorldState w)
    {
        var result = new List<EntityDto>(w.Entities.Count);
        foreach (var c in w.Entities.Characters)
            result.Add(new EntityDto("tier1", MapTier1(c), null, null));
        foreach (var c in w.Entities.Tier2Chars)
            result.Add(new EntityDto("tier2", null, MapTier2(c), null));
        foreach (var b in w.Entities.Beasts)
            result.Add(new EntityDto("beast", null, null, MapBeast(b)));
        return result;
    }

    private static Tier1EntityDto MapTier1(Tier1Character c)
    {
        var p = c.Personality;
        var a = c.Aptitude;
        var sk = c.Skills;
        var n = c.Needs;
        return new Tier1EntityDto(
            Id: c.Id.Value, LocationX: c.Location.X, LocationY: c.Location.Y,
            IsAlive: c.IsAlive, Health: c.Health, MaxHealth: c.MaxHealth,
            AgeSeason: c.AgeSeason, MaxAgeSeason: c.MaxAgeSeason,
            Personality: [p.Ambition, p.Greed, p.Aggression, p.Compassion, p.Curiosity, p.Creativity, p.Rationality, p.Wonder, p.Loyalty, p.Sociability, p.Honesty, p.Stability],
            Aptitude:    [a.Diligence, a.Focus, a.Perfectionism, a.Composure, a.Acuity, a.Ingenuity],
            Skills:      [sk.Combat, sk.Leadership, sk.Administration, sk.Diplomacy, sk.Crafting, sk.Knowledge, sk.Stealth, sk.Piety],
            Needs:       [n.Safety, n.Food, n.Shelter, n.Belonging, n.Status, n.Purpose, n.Spiritual],
            Identity:    MapIdentity(c.Identity),
            Goals:       c.Goals.Select(MapGoal).ToList(),
            Memberships: c.Memberships.Select(m => new CharacterMembershipDto(
                m.OrganizationId.Value, (int)m.Role, m.Loyalty, m.CivId.Value)).ToList(),
            IsInfected:  c.IsInfected, InfectedSinceYear: c.InfectedSinceYear,
            Wellbeing:   c.Wellbeing, TicksInCurrentTile: c.TicksInCurrentTile,
            LastCreateCompletedTick: c.LastCreateCompletedTick,
            LastArtworkYear: c.LastArtworkYear,
            LastReligionFoundedYear: c.LastReligionFoundedYear,
            LocalChunkKey: c.LocalChunk.HasValue ? ChunkKey(c.LocalChunk.Value) : null,
            LocalPositionKey: c.LocalPosition.HasValue ? LocalKey(c.LocalPosition.Value) : null,
            LastDefectionTick: c.LastDefectionTick,
            Wealth: c.Wealth,
            LastPilgrimageYear: c.LastPilgrimageYear,
            InfectionEventId: c.InfectionEventId.Value,
            HarmEventId: c.HarmEventId.Value);
    }

    private static Tier2EntityDto MapTier2(Tier2Character c)
    {
        var p = c.Personality;
        var n = c.Needs;
        var l = c.Livelihood;
        return new Tier2EntityDto(
            Id: c.Id.Value, LocationX: c.Location.X, LocationY: c.Location.Y,
            IsAlive: c.IsAlive, Health: c.Health, MaxHealth: c.MaxHealth,
            AgeSeason: c.AgeSeason, MaxAgeSeason: c.MaxAgeSeason,
            Name: c.Name,
            Personality6: [p.Ambition, p.Loyalty, p.Diligence, p.Sociability, p.Cunning, p.Rationality],
            Needs4:       [n.Food, n.Safety, n.Belonging, n.Status],
            Livelihood:   new LivelihoodDataDto((int)l.Role, l.EmployerId?.Value, TileKey(l.SettlementTile), l.IncomeLevel),
            LastNotableWorkTick: c.LastNotableWorkTick, HasMasterwork: c.HasMasterwork,
            Notability: c.Notability, Wealth: c.Wealth);
    }

    private static BeastEntityDto MapBeast(LegendaryBeast b) =>
        new(Id: b.Id.Value, LocationX: b.Location.X, LocationY: b.Location.Y,
            HomeTileX: b.HomeTile.X, HomeTileY: b.HomeTile.Y,
            IsAlive: b.IsAlive, Health: b.Health, MaxHealth: b.MaxHealth,
            AgeSeason: b.AgeSeason, MaxAgeSeason: b.MaxAgeSeason,
            SpeciesId: b.SpeciesId, Name: b.Name, IsLegendary: b.IsLegendary,
            Strength: b.Strength, Speed: b.Speed, Aggression: b.Aggression,
            TerritoryRadius: b.TerritoryRadius, Abilities: b.Abilities,
            FoodNeed: b.FoodNeed, SafetyNeed: b.SafetyNeed,
            FoodDepletion: b.FoodDepletion, FoodFromHunt: b.FoodFromHunt,
            FoodFromGraze: b.FoodFromGraze, ReproductionChance: b.ReproductionChance,
            ReproductionMinAge: b.ReproductionMinAge,
            ReproductionFoodThreshold: b.ReproductionFoodThreshold,
            Hibernates: b.Hibernates, PrefersCompany: b.PrefersCompany);

    private static IdentityDataDto MapIdentity(IdentityData id) =>
        new(id.Name, id.Epithet, id.AncestryId,
            id.MotherId?.Value, id.FatherId?.Value,
            id.BirthYear, id.BirthSeason, id.NameOrdinal, id.RulerOrdinal, id.Surname);

    private static GoalDataDto MapGoal(GoalData g) =>
        new((int)g.Type, (int)g.Object,
            g.TargetEntityId?.Value,
            g.TargetTile.HasValue ? TileKey(g.TargetTile.Value) : null,
            g.Priority, g.Progress, g.IsComplete, g.StaleSince,
            g.Intensity, g.FormedTick, g.ResourceTag, g.CovetedArtifactId.Value, g.BasePriority,
            g.FormedEventId.Value);

    private static List<RelationshipEdgeDto> MapRelationships(WorldState w) =>
        w.Relationships.AllEdges.Select(e => new RelationshipEdgeDto(
            e.From.Value, e.To.Value, e.Trust, e.Fear, e.Debt, (int)e.Flags)).ToList();

    // ── FromDto ──────────────────────────────────────────────────────────────
    public static WorldState FromDto(WorldStateDto dto, SimConfig cfg)
    {
        // 1. Reconstruct WorldConfig
        var worldCfg = new WorldConfig
        {
            Seed       = dto.Seed,
            WidthKm    = dto.WidthKm,
            HeightKm   = dto.HeightKm,
            TileWidthKm = dto.TileWidthKm
        };

        // 2. Regenerate TileGrid + SeasonalProfiles from seed; saved tiles are applied over it below
        var ctx = new WorldGenContext(worldCfg, cfg);
        ctx.Tectonic  = new TectonicLayer().Generate(ctx);
        ctx.Elevation = new ElevationLayer().Generate(ctx);
        ctx.Ocean     = new OceanLayer().Generate(ctx);
        ctx.River     = new RiverLayer().Generate(ctx);
        ctx.Magic     = new MagicLayer().Generate(ctx);
        ctx.Climate   = new ClimateLayer().Generate(ctx);
        ctx.Biome     = new BiomeLayer().Generate(ctx);
        ctx.Resource  = new ResourceLayer().Generate(ctx);
        ctx.Poi       = new PoiCandidateLayer().Generate(ctx);

        // 3. Restore resource registry (override the worldgen-generated one)
        var resourceRegistry = RestoreResourceRegistry(dto);

        // 4. Build the partial WorldState from worldgen output, then swap resource registry
        //    We need TileGrid + SeasonalProfiles from ctx; assemble via a temp WorldState
        var assembled = TileGridAssembler.Assemble(ctx);

        // 5. Create WorldState with saved resource registry
        var world = new WorldState(worldCfg, cfg, assembled.TileGrid, assembled.SeasonalProfiles,
            resourceRegistry, dto.StormCorridorNormalizedLat);
        if (dto.Tiles is not null)
            RestoreTiles(dto.Tiles, world.TileGrid);

        // 6. Restore time
        world.CurrentYear   = dto.CurrentYear;
        world.CurrentSeason = (Season)dto.CurrentSeason;
        world.CurrentTick   = dto.CurrentTick;
        world.LastAnnualTickYear = dto.LastAnnualTickYear;

        // 7. Restore environmental drift
        world.GlobalTemperatureAnomaly     = dto.GlobalTemperatureAnomaly;
        world.SecularTemperatureAnomaly    = dto.SecularTemperatureAnomaly;
        world.CurrentSeaLevel              = dto.CurrentSeaLevel;
        world.GlobalPrecipitationMultiplier = dto.GlobalPrecipitationMultiplier;
        world.StormCorridorHalfWidth       = dto.StormCorridorHalfWidth;
        world.MonsoonIntensityMultiplier   = dto.MonsoonIntensityMultiplier;
        world.VolcanicActivityMultiplier   = dto.VolcanicActivityMultiplier;
        world.HarshWinterTicksRemaining    = dto.HarshWinterTicksRemaining;

        // 8. Restore civ counter
        world.NextCivId = dto.NextCivId;

        // 9. Restore disasters
        foreach (var (key, disasters) in dto.ActiveTileDisasters)
        {
            var tile = ParseTile(key);
            world.ActiveTileDisasters[tile] = disasters.Select(d => new ActiveDisaster(
                (DisasterType)d.DisasterType, d.Intensity, d.TicksRemaining,
                new EventId(d.OriginEventId))).ToList();
        }
        foreach (var d in dto.ActiveDroughts)
            world.ActiveDroughts.Add(new ActiveDrought(
                d.LatitudeBandIndex, (BiomeType)d.AffectedBiome, d.Intensity,
                d.SeasonsRemaining, new EventId(d.OriginEventId)));

        // 10. Restore civilizations
        foreach (var cdto in dto.Civilizations)
        {
            var civ = RestoreCivilization(cdto);
            world.Civilizations[civ.Id] = civ;
        }

        // 10b. Restore M12 Organizations (see docs/phases/archive/m12_organization_model.md)
        world.NextOrganizationId = dto.NextOrganizationId;
        foreach (var odto in dto.Organizations)
        {
            var org = new Organizations.Organization(
                new OrganizationId(odto.Id), (Organizations.OrganizationKind)odto.Kind, odto.Name,
                new EntityId(odto.LeaderId), odto.FoundedYear,
                odto.HomeSettlementCoord is not null ? ParseTile(odto.HomeSettlementCoord) : null)
            {
                Treasury = odto.Treasury,
                TreasuryInsolvencyFlagged = odto.TreasuryInsolvencyFlagged,
                IsExtinct = odto.IsExtinct,
                VacatedByEventId = new EventId(odto.VacatedByEventId),
                FoundingEventId  = new EventId(odto.FoundingEventId),
                ReligionArchetypeId = odto.ReligionArchetypeId
            };
            foreach (var m in odto.Members)
                org.Members[new EntityId(m.CharacterId)] = new Organizations.Membership(
                    org.Id, (Organizations.OrganizationRole)m.Role, m.Loyalty, new CivId(m.CivId));
            foreach (var a in odto.Allies) org.Allies.Add(new OrganizationId(a));
            world.Organizations[org.Id] = org;
        }

        // 11. Restore settlements
        foreach (var (key, s) in dto.Settlements)
        {
            var tile = ParseTile(key);
            var stub = new SettlementStub(
                new EntityId(s.FounderId), new CivId(s.CivId), ParseTile(s.Tile),
                s.FoundedYear, s.Population, s.Health, s.Name, s.PopulationF,
                s.LastCrystalThresh, s.FoodPressureRatio, s.WaterPressureRatio,
                s.LastStrainEventTick,
                s.ResourceLedger is null ? null : (IReadOnlyDictionary<string, float>)s.ResourceLedger,
                s.FertilityMultiplier, s.ConqueredYear, s.ConqueredFromCivId,
                s.ResourceStores is null ? null : (IReadOnlyDictionary<string, float>)s.ResourceStores,
                s.CarryingCapacity, s.SmoothedCapacity, s.IsColony, s.IsInfected, s.InfectedSinceYear,
                s.Unrest, s.Specialization, s.SpecializationStrength, new EventId(s.InfectionEventId));
            world.Settlements[tile] = stub;

        }

        // 12. Restore ruins
        foreach (var (key, r) in dto.Ruins)
        {
            var tile = ParseTile(key);
            world.Ruins[tile] = new RuinRecord(
                ParseTile(r.Tile), r.SettlementName, new CivId(r.OriginalCivId),
                r.DestroyedYear, r.Cause, r.TimesSettled);
        }

        // 13. Restore territory map
        foreach (var (key, val) in dto.TerritoryMap)
            world.TerritoryMap[ParseTile(key)] = ParseTile(val);

        // 14. Restore improvement map
        foreach (var (key, imp) in dto.ImprovementMap)
        {
            world.ImprovementMap[ParseTile(key)] = new TileImprovement(
                (ImprovementType)imp.ImprovementType, ParseTile(imp.CityTile),
                imp.BuiltYear, new EntityId(imp.BuilderId));
        }

        // 15. Restore entities
        foreach (var edto in dto.Entities)
        {
            IEntity entity = edto.Kind switch
            {
                "tier1" => RestoreTier1(edto.Tier1!),
                "tier2" => RestoreTier2(edto.Tier2!),
                "beast" => RestoreBeast(edto.Beast!),
                _       => throw new InvalidOperationException($"Unknown entity kind: {edto.Kind}")
            };
            world.Entities.Add(entity);
        }

        // 16. Restore relationships
        foreach (var r in dto.Relationships)
            world.Relationships.Upsert(new RelationshipEdge(
                new EntityId(r.From), new EntityId(r.To),
                r.Trust, r.Fear, r.Debt, (RelationshipFlags)r.Flags));

        // 17. Restore name ordinals
        foreach (var kv in dto.NameOrdinals)
            world.NameOrdinals[kv.Key] = kv.Value;

        // 18. Restore active founders
        foreach (var id in dto.ActiveFounders)
            world.AddActiveFounder(new EntityId(id));

        // 19. Restore beast emergence schedule
        foreach (var e in dto.BeastEmergenceSchedule)
            world.BeastEmergenceSchedule.Add((e.EmergenceYear, e.SpeciesId));

        // 20. Restore watched entity
        if (dto.WatchedEntityId.HasValue)
        {
            world.WatchedEntityId   = new EntityId(dto.WatchedEntityId.Value);
            world.WatchedEntityKind = (EntityKind)(dto.WatchedEntityKind ?? (int)EntityKind.Tier1Character);
        }

        // 21. Restore pending emissaries (M4 Phase 1)
        foreach (var e in dto.PendingEmissaries)
            world.PendingEmissaries.Add(new Civilizations.PendingEmissary(
                new CivId(e.FromCiv), new CivId(e.ToCiv),
                (Civilizations.EmissaryPurpose)e.Purpose,
                e.DepartedYear, e.ArrivalYear, e.SurvivalChance));

        // 22. Restore M14 14.0 wealth substrate
        world.GlobalPriceIndex = dto.GlobalPriceIndex;
        if (dto.WealthDrops is not null)
            foreach (var d in dto.WealthDrops)
                world.WealthDrops.Add(new WealthDrop(ParseTile(d.Location), d.Amount, d.CreatedTick));

        // 23. Restore M14 14.2 persistent trade routes / caravans
        if (dto.TradeRoutes is not null)
            foreach (var rdto in dto.TradeRoutes)
            {
                var key = TradeRouteKey.Of(ParseTile(rdto.TileA), ParseTile(rdto.TileB));
                var route = new TradeRoute(key, rdto.FormedYear)
                {
                    Status                   = (TradeRouteStatus)rdto.Status,
                    ConsecutiveCaravanLosses = rdto.ConsecutiveCaravanLosses,
                    SeveredSinceTick         = rdto.SeveredSinceTick,
                    LastEventId              = new EventId(rdto.LastEventId),
                    InTransit                = rdto.InTransit is { } cv
                        ? new Caravan(new EntityId(cv.MerchantId), ParseTile(cv.HomeTile), ParseTile(cv.DestTile),
                                      cv.Resource, cv.Quantity, cv.DepartTick, cv.ArrivalTick)
                        : null
                };
                world.TradeRoutes[key] = route;
            }
        if (dto.TradeRouteFormationProgress is not null)
            foreach (var (k, v) in dto.TradeRouteFormationProgress)
                world.TradeRouteFormationProgress[ParseRouteKey(k)] = v;

        // 24. Restore artifacts (M5, persisted starting M17)
        if (dto.Artifacts is not null)
            foreach (var a in dto.Artifacts)
            {
                var owner = new ArtifactOwner(
                    (ArtifactOwnerKind)a.OwnerKind, a.OwnerCharacterId, ParseTile(a.OwnerSettlementTile));
                world.Artifacts[new ArtifactId(a.Id)] = new Artifact(
                    Id:           new ArtifactId(a.Id),
                    Name:         a.Name,
                    Category:     (ArtifactCategory)a.Category,
                    CreatedYear:  a.CreatedYear,
                    CreatorId:    a.CreatorId,
                    CreatorName:  a.CreatorName,
                    Origin:       a.Origin,
                    Quality:      a.Quality,
                    Owner:        owner,
                    IsDestroyed:  a.IsDestroyed,
                    DestroyedYear: a.DestroyedYear,
                    RuinOriginSettlementName: a.RuinOriginSettlementName,
                    RuinOriginCivId:          a.RuinOriginCivId,
                    RuinOriginYear:           a.RuinOriginYear);
            }

        world.NextEventId = dto.NextEventId ?? 1;
        world.HarshWinterEventId = new EventId(dto.HarshWinterEventId);
        if (dto.OriginEvents != null)
            foreach (var (k, v) in dto.OriginEvents) world.OriginEvents[k] = v;

        // Older saves have no counter; continue past the highest id they hold.
        world.NextArtifactId = dto.NextArtifactId
            ?? world.Artifacts.Keys.Select(id => id.Value).DefaultIfEmpty(0).Max() + 1;

        return world;
    }

    private static Dictionary<TileCoord, List<ResourceDeposit>> RestoreResourceRegistry(WorldStateDto dto)
    {
        var result = new Dictionary<TileCoord, List<ResourceDeposit>>(dto.ResourceRegistry.Count);
        foreach (var (key, deposits) in dto.ResourceRegistry)
            result[ParseTile(key)] = deposits.Select(d => new ResourceDeposit(d.DepositType, d.Quality, d.Depth)).ToList();
        return result;
    }

    private static Civilization RestoreCivilization(CivilizationDto dto)
    {
        var civ = new Civilization(
            new CivId(dto.Id), dto.Name,
            new EntityId(dto.FounderId), ParseTile(dto.CapitalTile), dto.FoundedYear);

        civ.RulerId                  = new EntityId(dto.RulerId);
        civ.OrgId                    = dto.OrgId.HasValue ? new OrganizationId(dto.OrgId.Value) : null;
        civ.IsCollapsed              = dto.IsCollapsed;
        civ.CollapseYear             = dto.CollapseYear;
        civ.LastSettlementFoundedYear = dto.LastSettlementFoundedYear;
        civ.SettlementCount          = dto.SettlementCount;
        civ.ColonyCount              = dto.ColonyCount;
        civ.TotalPopulation          = dto.TotalPopulation;
        civ.SuccessionCrisisEndYear  = dto.SuccessionCrisisEndYear;
        civ.RulerCount               = dto.RulerCount;
        civ.TotalWarsInitiated       = dto.TotalWarsInitiated;
        civ.TotalSuccessions         = dto.TotalSuccessions;
        civ.TotalSettlementsFounded  = dto.TotalSettlementsFounded;
        civ.NearCollapseCount        = dto.NearCollapseCount;
        civ.TotalScholarDiscoveries  = dto.TotalScholarDiscoveries;

        foreach (var id in dto.Members) civ.Members.Add(new EntityId(id));
        foreach (var kv in dto.BorderTension) civ.BorderTension[new CivId(int.Parse(kv.Key))] = kv.Value;
        foreach (var kv in dto.WarsAgainst)   civ.WarsAgainst[new CivId(int.Parse(kv.Key))]   = kv.Value;
        foreach (var kv in dto.PeaceTreaties) civ.PeaceTreaties[new CivId(int.Parse(kv.Key))] = kv.Value;
        foreach (var kv in dto.WarHistory)    civ.WarHistory[new CivId(int.Parse(kv.Key))]     = kv.Value;
        foreach (var t in dto.CulturalTraits)
            if (Enum.TryParse<CulturalTrait>(t, out var parsed)) civ.CulturalTraits.Add(parsed);

        foreach (var (cityKey, tilePaths) in dto.CityTerritories)
        {
            var cityTile = ParseTile(cityKey);
            var tileSet  = tilePaths.Select(ParseTile).ToHashSet();
            civ.CityTerritories[cityTile] = tileSet;
        }

        if (dto.CulturalProfile is { } cp)
            civ.CulturalProfile = new CulturalProfile(
                cp.AncestryId, cp.ArchitecturalStyle, cp.SettlementDescriptor,
                cp.ArtisticTraditions, cp.ActiveTraits, cp.DominantBiome);

        // M4 Phase 1 — restore civ awareness data
        foreach (var (key, cd) in dto.KnownCivs)
        {
            var knownId = new CivId(int.Parse(key));
            civ.KnownCivs[knownId] = new Civilizations.CivContact(
                knownId, cd.YearFirstContact, cd.YearLastContact,
                (Civilizations.CivContactSource)cd.BestSource,
                ParseTile(cd.CapitalTile), cd.Confidence);
        }
        foreach (var kv in dto.ActiveEmissaryCountByTarget)
            civ.ActiveEmissaryCountByTarget[new CivId(int.Parse(kv.Key))] = kv.Value;
        foreach (var kv in dto.WarBattleWins)
            civ.WarBattleWins[new CivId(int.Parse(kv.Key))] = kv.Value;

        // M17 17.1 — first contact
        if (dto.Causes is not null)
            foreach (var e in dto.Causes)
                civ.Causes.Restore(new CauseEntry(new EventId(e.Event), (CauseCategory)e.Category, e.Weight, e.Year));
        if (dto.WarDeclaredEvents is not null)
            foreach (var kv in dto.WarDeclaredEvents) civ.WarDeclaredEvents[new CivId(int.Parse(kv.Key))] = new EventId(kv.Value);
        if (dto.KnownAncestries is not null)
            foreach (var a in dto.KnownAncestries) civ.KnownAncestries.Add(a);
        if (dto.KnownSpecies is not null)
            foreach (var s in dto.KnownSpecies) civ.KnownSpecies.Add(s);

        return civ;
    }

    private static Tier1Character RestoreTier1(Tier1EntityDto d)
    {
        var p  = d.Personality;
        var a  = d.Aptitude;
        var sk = d.Skills;

        var personality = new PersonalityVector(
            p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8], p[9], p[10], p[11]);
        var aptitude = new AptitudeVector(a[0], a[1], a[2], a[3], a[4], a[5]);
        var skills   = new SkillVector(sk[0], sk[1], sk[2], sk[3], sk[4], sk[5], sk[6], sk[7]);
        var id       = d.Identity;
        var identity = new IdentityData(
            id.Name, id.Epithet, id.AncestryId,
            id.MotherId.HasValue ? new EntityId(id.MotherId.Value) : null,
            id.FatherId.HasValue ? new EntityId(id.FatherId.Value) : null,
            id.BirthYear, id.BirthSeason, id.NameOrdinal, id.RulerOrdinal, id.Surname);

        var character = new Tier1Character(
            new EntityId(d.Id), new TileCoord(d.LocationX, d.LocationY),
            personality, aptitude, skills, identity, d.MaxHealth, d.MaxAgeSeason);

        foreach (var md in d.Memberships)
            character.Memberships.Add(new Organizations.Membership(
                new OrganizationId(md.OrganizationId), (Organizations.OrganizationRole)md.Role,
                md.Loyalty, new CivId(md.CivId)));

        character.IsAlive             = d.IsAlive;
        character.Health              = d.Health;
        character.AgeSeason           = d.AgeSeason;
        character.Needs               = new NeedsVector(d.Needs[0], d.Needs[1], d.Needs[2], d.Needs[3], d.Needs[4], d.Needs[5], d.Needs[6]);
        character.IsInfected          = d.IsInfected;
        character.InfectedSinceYear   = d.InfectedSinceYear;
        character.InfectionEventId    = new EventId(d.InfectionEventId);
        character.HarmEventId         = new EventId(d.HarmEventId);
        character.Wellbeing           = d.Wellbeing;
        character.TicksInCurrentTile  = d.TicksInCurrentTile;
        character.LastCreateCompletedTick   = d.LastCreateCompletedTick;
        character.LastArtworkYear           = d.LastArtworkYear;
        character.LastReligionFoundedYear   = d.LastReligionFoundedYear;
        character.LocalChunk                = d.LocalChunkKey    is not null ? ParseChunk(d.LocalChunkKey)    : null;
        character.LocalPosition             = d.LocalPositionKey is not null ? ParseLocal(d.LocalPositionKey) : null;
        character.LastDefectionTick         = d.LastDefectionTick;
        character.AddWealth(d.Wealth);
        character.LastPilgrimageYear        = d.LastPilgrimageYear;

        foreach (var gd in d.Goals)
            character.Goals.Add(new GoalData
            {
                Type           = (GoalType)gd.Type,
                Object         = (GoalObject)gd.Object,
                TargetEntityId = gd.TargetEntityId.HasValue ? new EntityId(gd.TargetEntityId.Value) : null,
                TargetTile     = gd.TargetTile is not null ? ParseTile(gd.TargetTile) : null,
                Priority       = gd.Priority,
                BasePriority   = gd.BasePriority,
                Progress       = gd.Progress,
                IsComplete     = gd.IsComplete,
                StaleSince     = gd.StaleSince,
                Intensity      = gd.Intensity,
                FormedTick     = gd.FormedTick,
                ResourceTag    = gd.ResourceTag,
                FormedEventId  = new EventId(gd.FormedEventId),
                CovetedArtifactId = new ArtifactId(gd.CovetedArtifactId)
            });

        return character;
    }

    private static Tier2Character RestoreTier2(Tier2EntityDto d)
    {
        var p = d.Personality6;
        var personality = new PersonalityVector6(p[0], p[1], p[2], p[3], p[4], p[5]);
        var l = d.Livelihood;
        var livelihood = new LivelihoodData(
            (Tier2Role)l.Role,
            l.EmployerId.HasValue ? new EntityId(l.EmployerId.Value) : null,
            ParseTile(l.SettlementTile),
            l.IncomeLevel);

        var character = new Tier2Character(
            new EntityId(d.Id), new TileCoord(d.LocationX, d.LocationY),
            d.Name, personality, livelihood, d.MaxHealth, d.MaxAgeSeason);

        character.IsAlive             = d.IsAlive;
        character.Health              = d.Health;
        character.AgeSeason           = d.AgeSeason;
        var n = d.Needs4;
        character.Needs               = new NeedsVector4(n[0], n[1], n[2], n[3]);
        character.LastNotableWorkTick = d.LastNotableWorkTick;
        character.HasMasterwork       = d.HasMasterwork;
        character.GainNotability(d.Notability);
        character.AddWealth(d.Wealth);

        return character;
    }

    private static LegendaryBeast RestoreBeast(BeastEntityDto d)
    {
        // Create with HomeTile as the constructor's location parameter (sets HomeTile correctly)
        var beast = new LegendaryBeast(
            new EntityId(d.Id), d.SpeciesId, d.Name,
            new TileCoord(d.HomeTileX, d.HomeTileY),
            d.IsLegendary, d.MaxHealth, d.Strength, d.Speed, d.Aggression,
            d.TerritoryRadius, d.Abilities, d.MaxAgeSeason,
            d.FoodDepletion, d.FoodFromHunt, d.FoodFromGraze,
            d.ReproductionChance, d.ReproductionMinAge, d.ReproductionFoodThreshold,
            d.Hibernates, d.PrefersCompany);

        // Restore actual current location (may differ from HomeTile if beast moved)
        beast.Location   = new TileCoord(d.LocationX, d.LocationY);
        beast.IsAlive    = d.IsAlive;
        beast.Health     = d.Health;
        beast.AgeSeason  = d.AgeSeason;
        beast.FoodNeed   = d.FoodNeed;
        beast.SafetyNeed = d.SafetyNeed;

        return beast;
    }
}
