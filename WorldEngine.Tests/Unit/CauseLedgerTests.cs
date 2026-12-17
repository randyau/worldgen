using FluentAssertions;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using Xunit;

namespace WorldEngine.Tests.Unit;

public sealed class CauseLedgerTests
{
    private static readonly CauseLedgerConfig Cfg = new();

    [Fact]
    public void Top_ReturnsStrongestMatchingCategory_AndIgnoresOthers()
    {
        var ledger = new CauseLedger();
        ledger.Push(new EventId(1), CauseCategory.Famine, 10, Cfg);
        ledger.Push(new EventId(2), CauseCategory.Plague, 12, Cfg);

        ledger.Top(12, Cfg, CauseCategory.Famine).Should().Be(new EventId(1));
        ledger.Top(12, Cfg, CauseCategory.Plague).Should().Be(new EventId(2));
        ledger.Top(12, Cfg, CauseCategory.WarLoss).Value.Should().Be(0);
        ledger.Top(12, Cfg).Should().Be(new EventId(2), "the newer entry has faded less");
    }

    [Fact]
    public void Entries_FadeOut_AndNoLongerCited()
    {
        var ledger = new CauseLedger();
        ledger.Push(new EventId(1), CauseCategory.Famine, 0, Cfg);

        ledger.Top(1, Cfg).Value.Should().Be(1);
        ledger.Top(40, Cfg).Value.Should().Be(0, "0.85^40 is far below the minimum weight");
    }

    [Fact]
    public void Ledger_IsBounded_DroppingTheWeakest()
    {
        var cfg = new CauseLedgerConfig { MaxEntries = 3 };
        var ledger = new CauseLedger();
        for (int i = 1; i <= 5; i++) ledger.Push(new EventId(i), CauseCategory.Disaster, i, cfg);

        ledger.Entries.Should().HaveCount(3);
        ledger.Entries.Select(e => e.Event.Value).Should().BeEquivalentTo(new long[] { 3, 4, 5 });
    }

    [Fact]
    public void Push_IgnoresEmptyEventId()
    {
        var ledger = new CauseLedger();
        ledger.Push(default, CauseCategory.Famine, 1, Cfg);
        ledger.Entries.Should().BeEmpty();
    }
}
