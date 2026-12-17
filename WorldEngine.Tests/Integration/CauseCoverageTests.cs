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

namespace WorldEngine.Tests.Integration;

/// <summary>
/// M17.5: every recorded event cites its cause unless its type is a declared root
/// (<see cref="CausePolicy"/>). Types whose emit sites do not pass a cause yet are listed in
/// <see cref="NotYetWired"/>; the list can only shrink. Wiring a type without removing it here
/// fails this test too, so the list never hides finished work.
/// </summary>
public sealed class CauseCoverageTests
{
    private static readonly int[] Seeds = [42, 777];
    private const int Years = 100;

    /// <summary>
    /// Event types still emitted without a cause. Remove a type the moment its sites are wired.
    /// Empty means every non-root event has a cause.
    /// </summary>
    private static readonly HashSet<EventType> NotYetWired = Enum.GetValues<EventType>()
        .Where(t => !CausePolicy.IsRoot(t))
        .ToHashSet();

    [Fact]
    public void EveryRecordedEvent_HasACause_ExceptRootsAndTypesNotYetWired()
    {
        var failures = new List<string>();
        foreach (int seed in Seeds)
        {
            var rows = RunSim(seed);
            foreach (var row in rows)
            {
                if (!Enum.TryParse<EventType>(row.TypeName, out var type)) continue;
                long uncaused = row.Total - row.Caused;

                if (CausePolicy.IsRoot(type))
                {
                    if (row.Caused > 0)
                        failures.Add($"seed={seed} {type} is a root but {row.Caused} of its events cite a cause; drop it from CausePolicy");
                }
                else if (NotYetWired.Contains(type))
                {
                    if (uncaused == 0)
                        failures.Add($"seed={seed} {type} is fully covered ({row.Total} events); remove it from NotYetWired");
                }
                else if (uncaused > 0)
                {
                    failures.Add($"seed={seed} {type}: {uncaused} of {row.Total} events have no cause");
                }
            }
        }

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
