using FluentAssertions;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Simulation.Phases;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;

namespace WorldEngine.Tests.Integration;

/// <summary>M17 17.1 — first contact with an unknown ancestry or beast species.</summary>
public class FirstContactTests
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
        {
            var tile = world.TileGrid.GetTile(new TileCoord(x, y));
            tile.BiomeType = (byte)BiomeType.Plains;
            tile.Fertility = 50;
            world.TileGrid.SetTile(new TileCoord(x, y), tile);
        }
        return world;
    }

    private static Civilization MakeCiv(int id, TileCoord capital, WorldState world, string ancestryId)
    {
        var civId = new CivId(id);
        var civ = new Civilization(civId, $"Civ{id}", new EntityId(id * 100L), capital, world.CurrentYear);
        civ.CulturalProfile = new CulturalProfile(ancestryId, "style", "descriptor", Array.Empty<string>(), Array.Empty<string>(), "Plains");
        world.Civilizations[civId] = civ;
        world.NextCivId = Math.Max(world.NextCivId, id + 1);
        world.Settlements[capital] = new SettlementStub(
            FounderId: new EntityId(id * 100L), CivId: civId, Tile: capital, FoundedYear: 0,
            Population: 100, Health: 100, Name: $"Settlement{capital}");
        return civ;
    }

    [Fact]
    public void AncestryFirstContact_FiresOnceWhenCivsComeIntoProximity()
    {
        var world = BuildSyntheticWorld(60, 20);
        world.SimConfig.Emissary.KnowledgeSpreadRadius = 30;

        var civA = MakeCiv(1, new TileCoord(5, 10), world, "human");
        var civB = MakeCiv(2, new TileCoord(20, 10), world, "elf");

        var pending = new List<PendingEvent>();
        KnowledgePropagationPhase.Execute(world, pending);

        civA.KnownAncestries.Should().Contain("elf");
        civB.KnownAncestries.Should().Contain("human");
        pending.Count(e => e.Type == EventType.AncestryFirstContact).Should().Be(2,
            "both civs meet the other's ancestry for the first time in this pass");

        pending.Clear();
        KnowledgePropagationPhase.Execute(world, pending);
        pending.Should().NotContain(e => e.Type == EventType.AncestryFirstContact,
            "already-known ancestries must not fire again");
    }

    [Fact]
    public void AncestryFirstContact_NeverFiresWhenOutOfRange()
    {
        var world = BuildSyntheticWorld(200, 20);
        world.SimConfig.Emissary.KnowledgeSpreadRadius = 10;

        var civA = MakeCiv(1, new TileCoord(5, 10), world, "human");
        var civB = MakeCiv(2, new TileCoord(150, 10), world, "elf");

        var pending = new List<PendingEvent>();
        KnowledgePropagationPhase.Execute(world, pending);

        civA.KnownAncestries.Should().BeEmpty();
        civB.KnownAncestries.Should().BeEmpty();
    }

    [Fact]
    public void SpeciesFirstEncountered_FiresOnceOnFirstSighting()
    {
        var world = BuildSyntheticWorld(10, 10);
        var civId = new CivId(1);
        var civ = new Civilization(civId, "Civ1", new EntityId(100), new TileCoord(0, 0), world.CurrentYear);
        world.Civilizations[civId] = civ;

        var origin = new TileCoord(3, 3);
        var character = CharacterFactory.Spawn(origin, BiomeType.Plains, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        character.WithCiv(civId);
        world.Entities.Add(character);

        var beast = new LegendaryBeast(
            new EntityId(500), "wolf", "TestWolf", origin, isLegendary: false,
            maxHealth: 50, strength: 5, speed: 5, aggression: 0.0f, territoryRadius: 3,
            abilities: Array.Empty<string>(), maxAgeSeason: 400,
            foodDepletion: 0.01f, foodFromHunt: 0.5f, foodFromGraze: 0.2f,
            reproductionChance: 0f, reproductionMinAge: 100, reproductionFoodThreshold: 0.5f,
            hibernates: false, prefersCompany: false);
        world.Entities.Add(beast);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        world.CurrentTick = 0;
        var events = phase.Execute(world, 0);

        civ.KnownSpecies.Should().Contain("wolf");
        events.Should().ContainSingle(e => e.Type == EventType.SpeciesFirstEncountered);
    }
}
