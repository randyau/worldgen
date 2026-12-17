using Dapper;
using Microsoft.Data.Sqlite;
using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.Persistence;

/// <summary>One edge of the cause graph: the event on the far side and why it led to the other.</summary>
public readonly record struct CauseLink(long EventId, CauseKind Kind);

/// <summary>An event reached by walking effects forward: how many steps from the start, and the link that led to it.</summary>
public readonly record struct ConsequenceStep(long EventId, int Depth, long FromEventId, CauseKind Kind);

// MAP: In-memory adjacency read model of the CausalEdges table: causes, effects, root paths, descendant counts.
/// <summary>
/// A read-only view of the recorded cause graph, loaded from <c>CausalEdges</c>. Today every event
/// has at most one cause, so the graph is a forest; the structure stores lists on both sides so that
/// contributing causes can be added later without changing callers. Traversal is cycle-safe.
/// Later "saga" analysis (clustering, story arcs) builds on this; none of that logic lives here.
/// </summary>
public sealed class CausalGraph
{
    private readonly Dictionary<long, List<CauseLink>> _causes  = new();
    private readonly Dictionary<long, List<CauseLink>> _effects = new();

    /// <summary>Largest root-path length returned; guards against a corrupt cycle.</summary>
    private const int MaxPathLength = 10_000;

    /// <summary>Loads every edge from the database. Unknown edge labels read as <see cref="CauseKind.None"/>.</summary>
    public static CausalGraph Load(SqliteConnection conn)
    {
        var graph = new CausalGraph();
        foreach (var (pred, succ, type) in conn.Query<(long, long, string?)>(
                     "SELECT PredecessorId, SuccessorId, EdgeType FROM CausalEdges ORDER BY SuccessorId, PredecessorId"))
            graph.AddEdge(pred, succ, Enum.TryParse<CauseKind>(type, out var kind) ? kind : CauseKind.None);
        return graph;
    }

    /// <summary>Adds one edge: <paramref name="cause"/> led to <paramref name="effect"/>.</summary>
    public void AddEdge(long cause, long effect, CauseKind kind)
    {
        if (!_causes.TryGetValue(effect, out var up)) _causes[effect] = up = [];
        up.Add(new CauseLink(cause, kind));
        if (!_effects.TryGetValue(cause, out var down)) _effects[cause] = down = [];
        down.Add(new CauseLink(effect, kind));
    }

    /// <summary>The recorded causes of an event (empty for a root or an event with no recorded cause).</summary>
    public IReadOnlyList<CauseLink> CausesOf(long eventId) =>
        _causes.TryGetValue(eventId, out var l) ? l : [];

    /// <summary>The events this event directly led to.</summary>
    public IReadOnlyList<CauseLink> EffectsOf(long eventId) =>
        _effects.TryGetValue(eventId, out var l) ? l : [];

    /// <summary>
    /// The chain from <paramref name="eventId"/> back to its root, following the primary (first) cause at each step.
    /// Element 0 is the event itself. Each element's <c>Kind</c> says why the NEXT (older) element led to it;
    /// the last element is the root, with <see cref="CauseKind.None"/>.
    /// </summary>
    public IReadOnlyList<CauseLink> RootPath(long eventId)
    {
        var path = new List<CauseLink>();
        var seen = new HashSet<long>();
        long current = eventId;
        while (seen.Add(current) && path.Count < MaxPathLength)
        {
            var causes = CausesOf(current);
            if (causes.Count == 0) { path.Add(new CauseLink(current, CauseKind.None)); break; }
            path.Add(new CauseLink(current, causes[0].Kind));
            current = causes[0].EventId;
        }
        return path;
    }

    /// <summary>
    /// Everything downstream of <paramref name="eventId"/>, breadth first, up to <paramref name="maxDepth"/> steps
    /// and <paramref name="maxResults"/> events. The start event itself is not included.
    /// </summary>
    public IReadOnlyList<ConsequenceStep> Consequences(long eventId, int maxDepth = 5, int maxResults = 200)
    {
        var result  = new List<ConsequenceStep>();
        var seen    = new HashSet<long> { eventId };
        var frontier = new Queue<(long Id, int Depth)>();
        frontier.Enqueue((eventId, 0));
        while (frontier.Count > 0 && result.Count < maxResults)
        {
            var (id, depth) = frontier.Dequeue();
            if (depth >= maxDepth) continue;
            foreach (var link in EffectsOf(id))
            {
                if (!seen.Add(link.EventId)) continue;
                result.Add(new ConsequenceStep(link.EventId, depth + 1, id, link.Kind));
                if (result.Count >= maxResults) break;
                frontier.Enqueue((link.EventId, depth + 1));
            }
        }
        return result;
    }

    /// <summary>
    /// For every event with at least one effect, how many events lie downstream of it (transitively).
    /// Events with none are absent. Relies on a cause always having a lower id than its effect, which
    /// the sim guarantees because ids are reserved when an event is created; edges that break this
    /// are skipped rather than trusted.
    /// </summary>
    public Dictionary<long, int> DescendantCounts()
    {
        var counts = new Dictionary<long, int>();
        foreach (var effect in _causes.Keys.OrderByDescending(k => k))
        {
            int below = counts.GetValueOrDefault(effect, 0);
            foreach (var link in _causes[effect])
                if (link.EventId < effect)
                    counts[link.EventId] = counts.GetValueOrDefault(link.EventId, 0) + 1 + below;
        }
        return counts;
    }
}
