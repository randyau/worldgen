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

/// <summary>M17.5 definition of done: from a late event, "why?" walks back to a declared root.</summary>
public sealed class CauseChainQueryTests(ITestOutputHelper output)
{
    [Fact]
    public void WhyQuery_WalksFromLateEventsBackToDeclaredRoots_AndConsequencesWalkForward()
    {
        IdGenerator.ResetForTests();
        var cfg    = new WorldConfig { Seed = 42, WidthKm = 1000, HeightKm = 800, TileWidthKm = 10 };
        var simCfg = TestSimConfig.Default();
        var world  = new WorldGenPipeline().RunFullAsync(cfg, simCfg).GetAwaiter().GetResult();

        using var store = new EventStore(":memory:");
        var beasts = BeastCatalogLoader.LoadOrCreateDefault();
        var runner = new PhaseRunner(simCfg, store, new EventCache(simCfg.Events.RecentEventCacheSize),
            new EventGate(simCfg), beastCatalog: beasts);
        foreach (var pe in BeastSpawner.SpawnAll(world, beasts)) runner.InjectPendingEvent(pe);
        foreach (var pe in CharacterSpawner.SpawnAll(world, simCfg)) runner.InjectPendingEvent(pe);
        foreach (var pe in Tier2Spawner.SpawnAll(world, simCfg)) runner.InjectPendingEvent(pe);
        new SimLoop(world, new CommandQueue(), new StateCache(), runner, new SnapshotBuilder(), simCfg,
            new EventCache(simCfg.Events.RecentEventCacheSize))
            .RunSynchronous(100 * simCfg.SimLoop.TicksPerYear);
        runner.FlushPendingEvents(world);
        store.BuildSummaries();

        var query = store.GetHistoryQuery();

        // Every ended war should trace back through its declaration to where it began.
        var lateEvents = store.GetEventsByType(EventType.WarEnded).Take(5).ToList();
        lateEvents.Should().NotBeEmpty("a 100-year run produces wars");
        int longest = 0;
        foreach (var ev in lateEvents)
        {
            var path = query.GetRootCausePath(ev.Id.Value);
            path.Should().NotBeEmpty();
            path[^1].Event.Id.Should().Be(ev.Id, "the last step is the event asked about");
            path.Take(path.Count - 1).Should().OnlyContain(p => p.LinkToNext != "None", "every step above the event names why it led on");
            longest = Math.Max(longest, path.Count);
            output.WriteLine($"{ev.TypeName} #{ev.Id.Value}: {string.Join(" → ", path.Select(p => p.Event.TypeName))}");
        }
        longest.Should().BeGreaterThan(2, "a war end follows its declaration at least");

        // Forward from any event with consequences.
        var declared = store.GetEventsByType(EventType.WarDeclared).First();
        var forward = query.GetConsequences(declared.Id.Value, maxDepth: 4, maxResults: 20);
        forward.Should().NotBeEmpty("a declared war leads to battles or its end");
        forward.Should().OnlyContain(f => f.Depth >= 1);
    }
}
