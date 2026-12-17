using FluentAssertions;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;
using Xunit;

namespace WorldEngine.Tests.Unit;

/// <summary>M17.5 Phase 0: sim-owned event ids, anchored events, and the edge label.</summary>
public sealed class CauseRecordingTests
{
    private static (WorldState world, EventStore store, PhaseRunner runner) Setup(int seed)
    {
        var world  = WorldTestHelper.CreateSmallWorld(seed);
        var simCfg = TestSimConfig.Default();
        var store  = new EventStore(":memory:");
        var runner = new PhaseRunner(simCfg, store, new EventCache(simCfg.Events.RecentEventCacheSize),
            new EventGate(simCfg), beastCatalog: BeastCatalogLoader.LoadOrCreateDefault());
        return (world, store, runner);
    }

    private static PendingEvent Pending(EventType type) =>
        new(type, null, null, "{}", ActorName: "test");

    [Fact]
    public void ReserveEventId_NeverReusesAnId()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 1);

        var a = world.ReserveEventId();
        var b = world.ReserveEventId();

        a.Value.Should().BePositive();
        b.Value.Should().Be(a.Value + 1);
        world.NextEventId.Should().Be(b.Value + 1);
    }

    [Fact]
    public void CausedBy_WithoutAnchor_Throws()
    {
        var cause = Pending(EventType.WarDeclared);

        var act = () => Pending(EventType.BattleOccurred).CausedBy(cause, CauseKind.Consequence);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not anchored*");
    }

    [Fact]
    public void AnchoredCause_IsStoredUnderItsReservedId_WithTheEdgeLabel()
    {
        var (world, store, runner) = Setup(seed: 11);
        var war    = Pending(EventType.WarDeclared).Anchored(world);
        var battle = Pending(EventType.BattleOccurred).CausedBy(war, CauseKind.Consequence);
        runner.InjectPendingEvent(war);
        runner.InjectPendingEvent(battle);

        runner.RunTick(world);
        runner.FlushPendingEvents(world);

        var history = store.GetHistoryQuery();
        var battleEvent = store.GetEventsByType(EventType.BattleOccurred)
            .First(e => e.ActorName == "test");
        var chain = history.GetCausalChain(battleEvent.Id.Value, maxDepth: 1);

        chain.Should().ContainSingle();
        chain[0].CauseEventId.Should().Be(war.Id!.Value.Value);
        chain[0].CauseEvent.Type.Should().Be(EventType.WarDeclared);
        chain[0].EdgeType.Should().Be(nameof(CauseKind.Consequence));
    }

    [Fact]
    public void Gate_DropsAnUnanchoredSuppressedType_ButKeepsAnAnchoredOne()
    {
        var (world, store, runner) = Setup(seed: 12);
        // Negotiated is on the suppressed list in the shipped config.
        runner.InjectPendingEvent(Pending(EventType.Negotiated));
        runner.InjectPendingEvent(Pending(EventType.Negotiated).Anchored(world));

        runner.RunTick(world);
        runner.FlushPendingEvents(world);

        store.CountEventsOfType(nameof(EventType.Negotiated)).Should().Be(1);
    }

    [Fact]
    public void EventIds_AreAssignedByTheSim_AndAreTheSameOnEveryRun()
    {
        static List<(long Id, string Type)> Run()
        {
            var (world, store, runner) = Setup(seed: 21);
            for (int i = 0; i < 40; i++) runner.RunTick(world);
            runner.FlushPendingEvents(world);
            var ids = Enum.GetValues<EventType>()
                .SelectMany(t => store.GetEventsByType(t))
                .OrderBy(e => e.Id.Value)
                .Select(e => (e.Id.Value, e.TypeName)).ToList();
            ids.Count.Should().BePositive();
            ids.Last().Item1.Should().BeLessThan(world.NextEventId);
            return ids;
        }

        Run().Should().Equal(Run());
    }

    [Fact]
    public void EveryEventType_IsEitherARootWithAReason_OrMustCiteACause()
    {
        foreach (var type in Enum.GetValues<EventType>())
            CausePolicy.IsRoot(type).Should().Be(CausePolicy.RootReason(type) is not null, type.ToString());
    }
}
