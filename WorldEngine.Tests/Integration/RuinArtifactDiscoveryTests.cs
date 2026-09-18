using FluentAssertions;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Artifacts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Simulation.Phases;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;

namespace WorldEngine.Tests.Integration;

/// <summary>M17 17.2 — ruin artifacts become Lost-at-tile, then discoverable by a later character.</summary>
public class RuinArtifactDiscoveryTests
{
    private static TileCoord FindFirstLandTile(WorldState world)
    {
        for (int y = 0; y < world.TileGrid.TileHeight; y++)
        for (int x = 0; x < world.TileGrid.TileWidth; x++)
        {
            var c = new TileCoord(x, y);
            if (world.IsLand(c)) return c;
        }
        throw new InvalidOperationException("no land tile found");
    }

    [Fact]
    public void RegisterRuin_TransitionsSettlementArtifactToLostAtTile()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        var tile = FindFirstLandTile(world);
        var artifact = ArtifactRegistry.Create(world, "Crown", ArtifactCategory.Regalia,
            1, 0, "Anon", "battle", 0.9f, ArtifactOwner.OfSettlement(tile));

        var stub = new SettlementStub(
            FounderId: new WorldEngine.Sim.Core.EntityId(1), CivId: new CivId(1), Tile: tile,
            FoundedYear: 0, Population: 100, Health: 0, Name: "Ruinville");
        world.Settlements[tile] = stub;
        world.Civilizations[stub.CivId] = new Civilization(stub.CivId, "Civ1", stub.FounderId, tile, 0);

        var pending = new List<PendingEvent>();
        CivTracker.RegisterRuin(tile, stub, "destroyed", world, pending);

        var updated = world.Artifacts[artifact.Id];
        updated.Owner.Kind.Should().Be(ArtifactOwnerKind.Lost);
        updated.Owner.SettlementTile.Should().Be(tile,
            "unlike the shared ArtifactOwner.Lost sentinel, a ruin-lost artifact must remember its tile");
        pending.Should().Contain(e => e.Type == EventType.ArtifactTransferred);
    }

    [Fact]
    public void CheckRuinDiscovery_GuaranteedChance_CharacterClaimsLostArtifact()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        world.SimConfig.Expedition.RuinArtifactDiscoveryChancePerTick = 1f;
        var tile = FindFirstLandTile(world);

        world.Ruins[tile] = new RuinRecord(tile, "OldTown", new CivId(1), 100, "destroyed", 1);
        var lostArtifact = ArtifactRegistry.Create(world, "Relic", ArtifactCategory.Relic,
            1, 0, "Anon", "battle", 0.7f, new ArtifactOwner(ArtifactOwnerKind.Lost, 0, tile));

        var biome = (WorldEngine.Sim.Core.BiomeType)world.TileGrid.GetTile(tile).BiomeType;
        var character = CharacterFactory.Spawn(tile, biome, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        world.Entities.Add(character);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        world.CurrentTick = 0;
        var events = phase.Execute(world, 0);

        world.Artifacts[lostArtifact.Id].Owner.Kind.Should().Be(ArtifactOwnerKind.Character);
        world.Artifacts[lostArtifact.Id].Owner.CharacterId.Should().Be(character.Id.Value);
        events.Should().ContainSingle(e => e.Type == EventType.ArtifactDiscovered);
    }

    [Fact]
    public void CheckRuinDiscovery_NoRuin_NeverFires()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        world.SimConfig.Expedition.RuinArtifactDiscoveryChancePerTick = 1f;
        var tile = FindFirstLandTile(world);

        var biome = (WorldEngine.Sim.Core.BiomeType)world.TileGrid.GetTile(tile).BiomeType;
        var character = CharacterFactory.Spawn(tile, biome, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        world.Entities.Add(character);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        world.CurrentTick = 0;
        var events = phase.Execute(world, 0);

        events.Should().NotContain(e => e.Type == EventType.ArtifactDiscovered);
    }
}
