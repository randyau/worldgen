using System.Linq;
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
        updated.RuinOriginSettlementName.Should().Be("Ruinville");
        updated.RuinOriginCivId.Should().Be(stub.CivId.Value);
        pending.Should().Contain(e => e.Type == EventType.ArtifactTransferred);
    }

    [Fact]
    public void CheckRuinDiscovery_TileResettledAndReruined_NarratesOriginalOwningCiv()
    {
        // Regression: an artifact lost when Civ A's settlement was ruined must still be
        // attributed to Civ A even if the tile is resettled by Civ B and ruined again before
        // the artifact is discovered — world.Ruins[tile] gets wholesale-overwritten by the second
        // RegisterRuin, so discovery must not blindly trust the *current* RuinRecord.
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        world.SimConfig.Expedition.RuinArtifactDiscoveryChancePerTick = 1f;
        var tile = FindFirstLandTile(world);

        var civA = new CivId(1);
        var stubA = new SettlementStub(
            FounderId: new WorldEngine.Sim.Core.EntityId(1), CivId: civA, Tile: tile,
            FoundedYear: 0, Population: 100, Health: 0, Name: "Oldtown");
        world.Civilizations[civA] = new Civilization(civA, "CivA", stubA.FounderId, tile, 0);
        var artifact = ArtifactRegistry.Create(world, "Heirloom Blade", ArtifactCategory.Weapon,
            1, 0, "Anon", "battle", 0.9f, ArtifactOwner.OfSettlement(tile));
        CivTracker.RegisterRuin(tile, stubA, "destroyed", world, new List<PendingEvent>());

        // Tile resettled by Civ B and ruined again — overwrites world.Ruins[tile] wholesale.
        var civB = new CivId(2);
        var stubB = new SettlementStub(
            FounderId: new WorldEngine.Sim.Core.EntityId(2), CivId: civB, Tile: tile,
            FoundedYear: 50, Population: 50, Health: 0, Name: "Newtown");
        world.Civilizations[civB] = new Civilization(civB, "CivB", stubB.FounderId, tile, 50);
        world.CurrentYear = 100;
        CivTracker.RegisterRuin(tile, stubB, "destroyed", world, new List<PendingEvent>());

        var biome = (WorldEngine.Sim.Core.BiomeType)world.TileGrid.GetTile(tile).BiomeType;
        var character = CharacterFactory.Spawn(tile, biome, world.WorldSeed, 1L, world.SimConfig, world.CurrentYear);
        world.Entities.Add(character);

        var phase = new CharacterBehaviorPhase(world.SimConfig);
        world.CurrentTick = 0;
        var events = phase.Execute(world, 0);

        events.Should().ContainSingle(e => e.Type == EventType.ArtifactDiscovered);
        var payload = events.First(e => e.Type == EventType.ArtifactDiscovered).PayloadJson;
        payload.Should().Contain("Oldtown", "the artifact belonged to the first (now-overwritten) ruin, not the second");
        payload.Should().NotContain("Newtown");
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
    public void LostAt_DoesNotMatchGenericLostSentinelAtOriginTile()
    {
        // Regression: ArtifactOwner.Lost (the sentinel used for e.g. character-death/inheritance
        // failure, with no ruin) must never collide with a genuine ruin at (0,0) just because
        // both used to default to TileCoord(0,0).
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        var genericLost = ArtifactRegistry.Create(world, "Orphaned Ring", ArtifactCategory.Jewelry,
            1, 0, "Anon", "inheritance", 0.5f, ArtifactOwner.Lost);

        var originTile = new TileCoord(0, 0);
        ArtifactRegistry.LostAt(world, originTile).Should().NotContain(a => a.Id == genericLost.Id,
            "the generic Lost sentinel has no location and must not be discoverable at tile (0,0)");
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
