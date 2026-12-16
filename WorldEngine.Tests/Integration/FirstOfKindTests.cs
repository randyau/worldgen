using FluentAssertions;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.World;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Core;
using WorldEngine.Tests.Helpers;
using Xunit;

namespace WorldEngine.Tests.Integration;

public class FirstOfKindTests
{
    [Fact]
    public void OnlyTheFirstEventOfAType_IsFlagged_AcrossBatchesAndReloads()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);
        var sim = world.SimConfig;
        using var store = new EventStore();
        var born = new PendingEvent(EventType.CharacterBorn, null, null, "{}", new long[] { 1 });

        var runner = new PhaseRunner(sim, store, new EventCache(), new EventGate(sim));
        runner.InjectPendingEvent(born);
        runner.InjectPendingEvent(born);
        runner.RunTick(world);
        runner.FlushPendingEvents(world);

        // A fresh runner and cache over the same history, as after a load.
        var reloaded = new PhaseRunner(sim, store, new EventCache(), new EventGate(sim));
        reloaded.InjectPendingEvent(born);
        reloaded.RunTick(world);
        reloaded.FlushPendingEvents(world);

        var flags = store.GetEventsByYearRange(0, 100)
            .Where(e => e.Type == EventType.CharacterBorn)
            .Select(e => e.IsFirstOfKind)
            .ToList();
        flags.Should().HaveCountGreaterThanOrEqualTo(3).And.StartWith(true);
        flags.Skip(1).Should().AllBeEquivalentTo(false);
    }
}
