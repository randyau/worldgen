using FluentAssertions;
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
using Xunit.Abstractions;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// M17.5: every recorded event cites its cause unless its type is a declared root
/// (<see cref="CausePolicy"/>, each with a written reason). A new event type or emit site that
/// forgets its cause fails here; the fix is to cite one, or to declare the type a root on purpose.
/// </summary>
public sealed class CauseCoverageTests(ITestOutputHelper output)
{
    private static readonly int[] Seeds = [42, 777];
    private const int Years = 100;

    [Fact]
    public void EveryRecordedEvent_HasACause_ExceptDeclaredRoots()
    {
        var totals = new Dictionary<string, (long Total, long Caused)>();
        foreach (int seed in Seeds)
            foreach (var row in RunSim(seed))
            {
                var (t, c) = totals.GetValueOrDefault(row.TypeName);
                totals[row.TypeName] = (t + row.Total, c + row.Caused);
            }

        foreach (var (name, (total, caused)) in totals.OrderByDescending(kv => kv.Value.Total - kv.Value.Caused))
            if (total > caused) output.WriteLine($"UNCAUSED {name} {total - caused}/{total}");

        var failures = new List<string>();
        foreach (var (name, (total, caused)) in totals)
        {
            if (!Enum.TryParse<EventType>(name, out var type)) continue;
            long uncaused = total - caused;

            if (CausePolicy.IsRoot(type))
            {
                if (caused > 0)
                    failures.Add($"{type} is a root but {caused} of its events cite a cause; drop it from CausePolicy");
            }
            else if (uncaused > 0)
            {
                failures.Add($"{type}: {uncaused} of {total} events have no cause");
            }
        }

        foreach (var f in failures) output.WriteLine("FAILURE " + f);
        failures.Should().BeEmpty("every event must name its cause, or its type must be a declared root");
    }

    private static IReadOnlyList<CauseCoverageRow> RunSim(int seed)
    {
        IdGenerator.ResetForTests();
        var cfg    = new WorldConfig { Seed = seed, WidthKm = 1000, HeightKm = 800, TileWidthKm = 10 };
        var simCfg = TestSimConfig.Default();
        var world  = new WorldGenPipeline().RunFullAsync(cfg, simCfg).GetAwaiter().GetResult();

        using var eventStore = new EventStore(":memory:");
        var beastCatalog = BeastCatalogLoader.LoadOrCreateDefault();
        var phaseRunner  = new PhaseRunner(simCfg, eventStore, new EventCache(simCfg.Events.RecentEventCacheSize),
            new EventGate(simCfg), beastCatalog: beastCatalog);

        foreach (var pe in BeastSpawner.SpawnAll(world, beastCatalog)) phaseRunner.InjectPendingEvent(pe);
        foreach (var pe in CharacterSpawner.SpawnAll(world, simCfg))   phaseRunner.InjectPendingEvent(pe);
        foreach (var pe in Tier2Spawner.SpawnAll(world, simCfg))       phaseRunner.InjectPendingEvent(pe);

        var simLoop = new SimLoop(world, new CommandQueue(), new StateCache(), phaseRunner,
            new SnapshotBuilder(), simCfg, new EventCache(simCfg.Events.RecentEventCacheSize));
        simLoop.RunSynchronous(Years * simCfg.SimLoop.TicksPerYear);
        phaseRunner.FlushPendingEvents(world);

        return eventStore.CauseCoverage();
    }
}
