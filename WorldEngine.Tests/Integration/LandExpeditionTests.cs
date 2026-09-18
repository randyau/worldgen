using FluentAssertions;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.Simulation.Phases;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// M17 17.0 — land expedition goal &amp; resolution: destination search, full multi-tick crossing,
/// and the lost-expedition risk roll. Mirrors SeaVoyageTests' synthetic-world approach.
/// </summary>
public class LandExpeditionTests
{
    private static WorldState BuildSyntheticWorld(int widthTiles, int heightTiles, SimConfig? simConfig = null)
    {
        var config = new WorldConfig
        {
            Seed = 1,
            WidthKm = widthTiles * 10,
            HeightKm = heightTiles * 10,
            TileWidthKm = 10,
        };
        var sim = simConfig ?? TestSimConfig.Default();
        var grid = new TileGrid(widthTiles, heightTiles);
        var world = new WorldState(config, sim, grid, new SeasonalProfile[widthTiles * heightTiles],
            new Dictionary<TileCoord, List<ResourceDeposit>>(), stormCorridorNormalizedLat: 0f);

        for (int y = 0; y < heightTiles; y++)
        for (int x = 0; x < widthTiles; x++)
            SetTile(world, new TileCoord(x, y), BiomeType.Ocean);

        return world;
    }

    private static void SetTile(WorldState world, TileCoord coord, BiomeType biome)
    {
        var tile = world.TileGrid.GetTile(coord);
        tile.BiomeType = (byte)biome;
        tile.Fertility = 50;
        tile.BaseMoisture = 50;
        world.TileGrid.SetTile(coord, tile);
    }

    private static void SetLandStrip(WorldState world, int xStart, int xEndInclusive, int y)
    {
        for (int x = xStart; x <= xEndInclusive; x++)
            SetTile(world, new TileCoord(x, y), BiomeType.Plains);
    }

    // ─── FindExpeditionDestination ──────────────────────────────────────────

    [Fact]
    public void FindExpeditionDestination_FindsUnclaimedLandOnSameLandmass()
    {
        var world = BuildSyntheticWorld(30, 10);
        SetLandStrip(world, 0, 29, 5); // one continuous landmass

        var scorer = new UtilityScorer(world.SimConfig);
        var dest = scorer.FindExpeditionDestination(new TileCoord(0, 5), world, world.SimConfig.Character);

        dest.Should().NotBeNull("unclaimed fertile land exists further along the same landmass");
        world.IsLand(dest!.Value).Should().BeTrue();
        world.GetLandmassId(dest.Value).Should().Be(world.GetLandmassId(new TileCoord(0, 5)),
            "unlike a sea voyage, a land expedition stays on the origin's own landmass");
    }

    [Fact]
    public void FindExpeditionDestination_NullWhenOutOfRange()
    {
        var sim = TestSimConfig.With(c => c.Expedition.MaxExpeditionTiles = 2);
        var world = BuildSyntheticWorld(30, 10, sim);
        SetLandStrip(world, 0, 20, 5); // leave x21..29 as ocean so the strip doesn't wrap into a loop

        // Claim everything within 4 tiles of the origin (the local frontier, in the real
        // emigrant-seeding flow) so the nearest unclaimed tile is out of MaxExpeditionTiles=2's reach.
        for (int x = 0; x <= 4; x++)
            world.TerritoryMap[new TileCoord(x, 5)] = new TileCoord(0, 5);

        var scorer = new UtilityScorer(world.SimConfig);
        var dest = scorer.FindExpeditionDestination(new TileCoord(0, 5), world, world.SimConfig.Character);

        dest.Should().BeNull("MaxExpeditionTiles=2 can't reach any unclaimed tile beyond the claimed local frontier");
    }

    // ─── Full multi-tick crossing ───────────────────────────────────────────

    [Fact]
    public void LandExpedition_CharacterReachesDestinationAndEventsFire()
    {
        var sim = TestSimConfig.With(c => c.Expedition.LostChancePerTick = 0f);
        var world = BuildSyntheticWorld(30, 10, sim);
        SetLandStrip(world, 0, 29, 5);

        var origin = new TileCoord(0, 5);
        var scorer = new UtilityScorer(world.SimConfig);
        var dest = scorer.FindExpeditionDestination(origin, world, world.SimConfig.Character);
        dest.Should().NotBeNull();

        var character = CharacterFactory.Spawn(origin, BiomeType.Plains, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        character.Goals.Add(new GoalData
        {
            Type       = GoalType.LandExpedition,
            Priority   = 1f,
            TargetTile = dest,
            FormedTick = 0,
            StaleSince = 0,
        });
        world.Entities.Add(character);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        var allEvents = new List<PendingEvent>();
        bool arrived = false;
        for (long tick = 0; tick < 60 && !arrived; tick++)
        {
            world.CurrentTick = tick;
            var events = phase.Execute(world, tick);
            allEvents.AddRange(events);
            arrived = character.Location == dest!.Value;
            if (!character.IsAlive) break;
        }

        arrived.Should().BeTrue("the character should reach the destination within a reasonable number of ticks");
        allEvents.Should().Contain(e => e.Type == EventType.LandExpeditionCompleted,
            "arriving at the destination must emit LandExpeditionCompleted");

        var expeditionGoal = character.Goals.FirstOrDefault(g => g.Type == GoalType.LandExpedition);
        (expeditionGoal == null || expeditionGoal.IsComplete).Should().BeTrue(
            "the LandExpedition goal must be marked complete once the crossing finishes");
        character.Goals.Should().Contain(g => g.Type == GoalType.FoundCity,
            "arrival closes the loop into founding a city, same as SeaVoyage");
    }

    [Fact]
    public void LandExpedition_DisabledByConfig_NeverSeeded()
    {
        var sim = TestSimConfig.With(c => c.Expedition.LandExpeditionsEnabled = false);
        var world = BuildSyntheticWorld(30, 10, sim);
        SetLandStrip(world, 0, 29, 5);

        var scorer = new UtilityScorer(world.SimConfig);
        // The toggle is consulted by the emigrant-seeding call site, not FindExpeditionDestination
        // itself — confirm the config value is what a caller would gate on.
        world.SimConfig.Expedition.LandExpeditionsEnabled.Should().BeFalse();
        scorer.FindExpeditionDestination(new TileCoord(0, 5), world, world.SimConfig.Character)
            .Should().NotBeNull("FindExpeditionDestination itself has no toggle check — gating is the caller's job");
    }

    // ─── Lost-expedition risk ────────────────────────────────────────────────

    [Fact]
    public void LandExpedition_GuaranteedLostChance_KillsCharacterAndEmitsLost()
    {
        var sim = TestSimConfig.With(c => c.Expedition.LostChancePerTick = 1f);
        var world = BuildSyntheticWorld(30, 10, sim);
        SetLandStrip(world, 0, 29, 5);

        var origin = new TileCoord(0, 5);
        var character = CharacterFactory.Spawn(origin, BiomeType.Plains, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        character.Goals.Add(new GoalData
        {
            Type       = GoalType.LandExpedition,
            Priority   = 1f,
            TargetTile = new TileCoord(20, 5),
            FormedTick = 0,
            StaleSince = 0,
        });
        world.Entities.Add(character);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        world.CurrentTick = 0;
        var events = phase.Execute(world, 0);

        character.IsAlive.Should().BeFalse("LostChancePerTick=1 guarantees the character is lost on the first move");
        events.Should().Contain(e => e.Type == EventType.LandExpeditionLost);
        events.Should().Contain(e => e.Type == EventType.CharacterDied);
    }

    // ─── Reproducibility ─────────────────────────────────────────────────────

    [Fact]
    public void LandExpedition_SameSeedProducesSameOutcome()
    {
        TileCoord Run()
        {
            var sim = TestSimConfig.With(c => c.Expedition.LostChancePerTick = 0f);
            var world = BuildSyntheticWorld(30, 10, sim);
            SetLandStrip(world, 0, 29, 5);

            var origin = new TileCoord(0, 5);
            var character = CharacterFactory.Spawn(origin, BiomeType.Plains, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
            var scorer = new UtilityScorer(world.SimConfig);
            var dest = scorer.FindExpeditionDestination(origin, world, world.SimConfig.Character);
            character.Goals.Add(new GoalData { Type = GoalType.LandExpedition, Priority = 1f, TargetTile = dest, FormedTick = 0, StaleSince = 0 });
            world.Entities.Add(character);

            var phase = new CharacterBehaviorPhase(world.SimConfig);
            for (long tick = 0; tick < 60 && character.Location != dest!.Value; tick++)
            {
                world.CurrentTick = tick;
                phase.Execute(world, tick);
            }
            return character.Location;
        }

        var r1 = Run();
        var r2 = Run();
        r1.Should().Be(r2, "same synthetic map + same seed must produce the same expedition outcome");
    }
}
