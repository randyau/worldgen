using FluentAssertions;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.World;
using Xunit;

namespace WorldEngine.Tests.Integration;

public class SaveHistoryConsistencyTests
{
    private static (PendingEvent, SimEvent) Event(long tick, int year)
    {
        var pending = new PendingEvent(EventType.CharacterBorn, null, null, "{}", new long[] { 1 });
        var ev = new SimEvent
        {
            Id = new(0), Type = EventType.CharacterBorn, TypeName = nameof(EventType.CharacterBorn),
            Domain = "Character", Year = year, Tick = tick, PayloadJson = "{}",
            Season = default, TierInvolvement = default, VerbClass = default, PopulationImpact = default,
            IsFirstOfKind = false, IsGodMode = false,
        };
        return (pending, ev);
    }

    [Fact]
    public void TruncateAfter_RemovesOnlyHistoryPastTheSavePoint()
    {
        using var store = new EventStore();
        store.BatchWriteAll([Event(tick: 9, year: 0), Event(tick: 10, year: 1), Event(tick: 25, year: 2)]);

        store.TruncateAfter(savedTick: 10, savedYear: 1);

        store.GetEventsByYearRange(0, 100).Select(e => e.Tick).Should().Equal(9);
    }
}
