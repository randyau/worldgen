using FluentAssertions;
using WorldEngine.Sim.Commands;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using WorldEngine.Sim.WorldGen;
using WorldEngine.Sim.WorldGen.Layers;
using WorldEngine.Tests.Helpers;
using Xunit;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// God Mode commands must reach their resolver through SimLoop's dispatch. Tests that call
/// AuthoringResolver directly cannot catch a missing dispatch case.
/// </summary>
public class GodModeSimLoopTests
{
    private static (SimLoop Loop, WorldState World, TileCoord Land) Build()
    {
        var sim = TestSimConfig.Default();
        var cfg = new WorldConfig { Seed = 1, WidthKm = 500, HeightKm = 400, TileWidthKm = 10 };
        var ctx = new WorldGenContext(cfg, sim);
        ctx.Tectonic  = new TectonicLayer().Generate(ctx);
        ctx.Elevation = new ElevationLayer().Generate(ctx);
        ctx.Ocean     = new OceanLayer().Generate(ctx);
        ctx.River     = new RiverLayer().Generate(ctx);
        ctx.Magic     = new MagicLayer().Generate(ctx);
        ctx.Climate   = new ClimateLayer().Generate(ctx);
        ctx.Biome     = new BiomeLayer().Generate(ctx);
        ctx.Resource  = new ResourceLayer().Generate(ctx);
        ctx.Poi       = new PoiCandidateLayer().Generate(ctx);
        var world = TileGridAssembler.Assemble(ctx);
        var store = new EventStore();
        var cache = new EventCache(sim.Events.RecentEventCacheSize);
        var runner = new PhaseRunner(sim, store, cache, new EventGate(sim));
        var loop = new SimLoop(world, new CommandQueue(), new StateCache(), runner,
            new SnapshotBuilder(), sim, cache);

        for (int y = 0; y < world.TileGrid.TileHeight; y++)
            for (int x = 0; x < world.TileGrid.TileWidth; x++)
                if (world.IsLand(new TileCoord(x, y)))
                    return (loop, world, new TileCoord(x, y));
        throw new InvalidOperationException("No land tile in test world.");
    }

    [Fact]
    public void EveryCommandInTheCommandsNamespace_HasASimLoopHandler()
    {
        var (loop, world, land) = Build();
        var nobody = new EntityId(999_999);
        ICommand[] commands =
        [
            new SetSimSpeed(SimSpeed.Normal), new PauseToggle(), new StepOneTick(), new SetInspectedTile(land),
            new SetActiveOverlay(default), new WatchEntity(nobody), new SaveWorld(Path.Combine(Path.GetTempPath(), "we-cmd-test")),
            new EnterSpotlight(nobody), new SetSpotlightMoveIntent(land), new SetSpotlightGoalIntent(default),
            new SetSpotlightSocialIntent(nobody), new ExitSpotlight(),
            new AuthorPlaceArtifact(land, default, null), new AuthorTriggerDisaster(land, default),
            new AuthorSpawnCharacter(land, null), new AuthorNudgeCharacter(nobody, default),
            new ModifyLocalTile(default, default, default, "{}"),
        ];
        var declared = typeof(ICommand).Assembly.GetTypes()
            .Where(t => t.Namespace == "WorldEngine.Sim.Commands" && typeof(ICommand).IsAssignableFrom(t) && !t.IsAbstract);

        commands.Select(c => c.GetType()).Should().BeEquivalentTo(declared, "new commands belong in this list");
        foreach (var command in commands)
            loop.Invoking(l => l.ApplyCommand(command)).Should().NotThrow(command.GetType().Name);
        loop.Stop();
    }

    [Fact]
    public void SpawnCommand_ThroughSimLoop_AddsCharacter()
    {
        var (loop, world, land) = Build();

        loop.ApplyCommand(new AuthorSpawnCharacter(land, null));

        world.Entities.All.Values.OfType<Tier1Character>().Should().ContainSingle();
    }

    [Fact]
    public void SpawnTwiceOnSameTileWhilePaused_KeepsBothCharacters()
    {
        var (loop, world, land) = Build();

        loop.ApplyCommand(new AuthorSpawnCharacter(land, null));
        loop.ApplyCommand(new AuthorSpawnCharacter(land, null));

        world.Entities.All.Values.OfType<Tier1Character>().Should().HaveCount(2);
    }

    [Fact]
    public void LowerMorale_OnUnhappyCharacter_DoesNotRaiseIt()
    {
        var (loop, world, land) = Build();
        loop.ApplyCommand(new AuthorSpawnCharacter(land, null));
        var character = world.Entities.All.Values.OfType<Tier1Character>().Single();
        character.Wellbeing = -0.5f;

        loop.ApplyCommand(new AuthorNudgeCharacter(character.Id, CharacterNudge.LowerMorale));

        character.Wellbeing.Should().BeApproximately(-0.9f, 0.001f);
    }
}
