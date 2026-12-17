using FluentAssertions;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Persistence;
using Xunit;

namespace WorldEngine.Tests.Unit;

public sealed class CausalGraphTests
{
    // 1 -> 2 -> 3, 1 -> 4, 5 alone
    private static CausalGraph Sample()
    {
        var g = new CausalGraph();
        g.AddEdge(1, 2, CauseKind.Consequence);
        g.AddEdge(2, 3, CauseKind.Retaliation);
        g.AddEdge(1, 4, CauseKind.Opportunity);
        return g;
    }

    [Fact]
    public void RootPath_WalksFromEventBackToRoot_WithLinkKinds()
    {
        var path = Sample().RootPath(3);

        path.Select(p => p.EventId).Should().Equal(3, 2, 1);
        path[0].Kind.Should().Be(CauseKind.Retaliation, "2 led to 3 by retaliation");
        path[1].Kind.Should().Be(CauseKind.Consequence);
        path[2].Kind.Should().Be(CauseKind.None, "the root has no cause");
    }

    [Fact]
    public void RootPath_OfARoot_IsJustItself()
    {
        Sample().RootPath(5).Select(p => p.EventId).Should().Equal(5);
    }

    [Fact]
    public void RootPath_SurvivesACycle()
    {
        var g = new CausalGraph();
        g.AddEdge(1, 2, CauseKind.Consequence);
        g.AddEdge(2, 1, CauseKind.Consequence);

        g.RootPath(1).Should().HaveCountLessThan(5);
    }

    [Fact]
    public void Consequences_AreBreadthFirst_AndRespectDepthAndCap()
    {
        var g = Sample();

        g.Consequences(1).Select(s => (s.EventId, s.Depth)).Should().Equal((2L, 1), (4L, 1), (3L, 2));
        g.Consequences(1, maxDepth: 1).Select(s => s.EventId).Should().Equal(2, 4);
        g.Consequences(1, maxResults: 1).Should().HaveCount(1);
        g.Consequences(5).Should().BeEmpty();
    }

    [Fact]
    public void DescendantCounts_AreTransitive()
    {
        var counts = Sample().DescendantCounts();

        counts[1].Should().Be(3);
        counts[2].Should().Be(1);
        counts.ContainsKey(3).Should().BeFalse();
    }
}
