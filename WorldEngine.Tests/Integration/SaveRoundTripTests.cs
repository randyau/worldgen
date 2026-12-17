using System.Text.Json;
using FluentAssertions;
using WorldEngine.Sim.Commands;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.World;
using WorldEngine.Sim.WorldGen;
using WorldEngine.Tests.Helpers;
using Xunit;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// Guards against state that save/load drops or garbles. It compares saved form and tile grid, so a
/// field with no DTO coverage at all is not detected: add a targeted assertion for new state.
/// </summary>
// DECISION: no "reload then keep running matches an uninterrupted run" test. Registry, relationship
// and dictionary enumeration order depends on insert/remove history, which a reload does not
// reproduce, so the two runs drift even though no state is missing.
public class SaveRoundTripTests
{
    private const int TicksBeforeSave = 1601;   // past a few centuries, off any season boundary

    private static (SimLoop Loop, PhaseRunner Runner) Drive(WorldState world)
    {
        var sim = world.SimConfig;
        var store = new EventStore();
        var cache = new EventCache(sim.Events.RecentEventCacheSize);
        var runner = new PhaseRunner(sim, store, cache, new EventGate(sim));
        return (new SimLoop(world, new CommandQueue(), new StateCache(), runner,
            new SnapshotBuilder(), sim, cache), runner);
    }

    private static WorldState BuildHistory()
    {
        IdGenerator.ResetForTests();
        var world = new WorldGenPipeline().RunFullAsync(
            new WorldConfig { Seed = 77, WidthKm = 500, HeightKm = 400, TileWidthKm = 10 },
            TestSimConfig.Default()).GetAwaiter().GetResult();
        var (loop, runner) = Drive(world);
        foreach (var e in BeastSpawner.SpawnAll(world, BeastCatalogLoader.LoadOrCreateDefault()))
            runner.InjectPendingEvent(e);
        foreach (var e in CharacterSpawner.SpawnAll(world, world.SimConfig)) runner.InjectPendingEvent(e);
        foreach (var e in Tier2Spawner.SpawnAll(world, world.SimConfig)) runner.InjectPendingEvent(e);
        loop.RunSynchronous(TicksBeforeSave);
        runner.FlushPendingEvents(world);
        return world;
    }

    private static string Serialize(WorldState world) => JsonSerializer.Serialize(
        WorldStateMapper.ToDto(world), WorldStateSerializerContext.Default.WorldStateDto);

    private static WorldState Reload(WorldState world) => WorldStateMapper.FromDto(
        JsonSerializer.Deserialize(Serialize(world), WorldStateSerializerContext.Default.WorldStateDto)!,
        world.SimConfig);

    private static List<string> Tiles(WorldState world)
    {
        var grid = world.TileGrid;
        var result = new List<string>(grid.TileWidth * grid.TileHeight);
        for (int y = 0; y < grid.TileHeight; y++)
            for (int x = 0; x < grid.TileWidth; x++)
            {
                var t = grid.GetTile(new TileCoord(x, y));
                result.Add($"{x},{y}: {t.BiomeType} {t.Fertility} {t.CurrentMoisture} {t.DynFlags} {t.StaticFlags}");
            }
        return result;
    }

    [Fact]
    public void ReloadedWorld_KeepsCovetTargetsAndArtifactCounter()
    {
        var world = BuildHistory();
        var character = world.Entities.Characters.First(c => c.IsAlive);
        character.Goals.Add(new GoalData { Type = GoalType.CovetArtifact, CovetedArtifactId = new ArtifactId(41) });
        world.NextArtifactId = 42;

        var loaded = Reload(world);

        loaded.Entities.Characters.First(c => c.Id == character.Id).Goals
            .Should().Contain(g => g.CovetedArtifactId == new ArtifactId(41));
        loaded.NextArtifactId.Should().Be(42);
        loaded.LastAnnualTickYear.Should().Be(world.LastAnnualTickYear).And.BePositive();
    }

    [Fact]
    public void ReloadedWorld_KeepsEventIdCounter()
    {
        var world = BuildHistory();
        world.NextEventId = 777;

        Reload(world).NextEventId.Should().Be(777);
    }

    [Fact]
    public void ReloadedWorld_KeepsCauseLedgerOriginsAndWinter()
    {
        var world = BuildHistory();
        var civ = world.Civilizations.Values.First();
        world.PushCause(civ.Id, WorldEngine.Sim.Civilizations.CauseCategory.Famine, new EventId(55));
        world.SetOrigin(OriginKind.Rivalry, new EntityId(3), new EntityId(9), new EventId(66));
        world.HarshWinterEventId = new EventId(77);

        var loaded = Reload(world);

        loaded.Civilizations[civ.Id].Causes.Entries.Should().ContainSingle(e => e.Event.Value == 55);
        loaded.GetOrigin(OriginKind.Rivalry, new EntityId(9), new EntityId(3)).Value.Should().Be(66);
        loaded.HarshWinterEventId.Value.Should().Be(77);
    }

    [Fact]
    public void ReloadedWorld_SavesIdentically_AndKeepsTileChanges()
    {
        var world = BuildHistory();

        var loaded = Reload(world);

        Serialize(loaded).Should().Be(Serialize(world));
        Tiles(loaded).Zip(Tiles(world)).Where(z => z.First != z.Second).Should().BeEmpty();
    }

}
