using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.World;

/// <summary>
/// Lightweight event record produced during simulation phases.
/// Phase 7 assigns Id, Year, Season, Tick, runs significance classification,
/// applies the event gate, and writes to SQLite + EventCache.
/// </summary>
public sealed record PendingEvent(
    EventType Type,
    TileCoord? Location,
    EventId? CauseEventId,
    string PayloadJson,
    IReadOnlyList<long>? PrimaryEntityIds = null,
    IReadOnlyList<long>? SecondaryEntityIds = null,
    long ActorId = 0,
    string? ActorName = null,
    long CivId = 0,
    string? SettlementName = null,
    EventId? Id = null,
    CauseKind Cause = CauseKind.None,
    bool IsCauseAnchor = false
)
{
    /// <summary>
    /// Marks this event as something later events will cite, and reserves its id now so they can.
    /// Anchors are always recorded, whatever their significance, so a cause link never points at
    /// an event the gate dropped.
    /// </summary>
    public PendingEvent Anchored(WorldState world) =>
        this with { Id = world.ReserveEventId(), IsCauseAnchor = true };

    /// <summary>States that nothing in the sim caused this event (old age, chance), so it is not an omission.</summary>
    public PendingEvent Natural() => this with { Cause = CauseKind.Natural };

    /// <summary>Records <paramref name="cause"/> as the primary cause of this event.</summary>
    public PendingEvent CausedBy(PendingEvent cause, CauseKind kind) =>
        CausedBy(cause.Id ?? throw new InvalidOperationException(
            $"{cause.Type} was used as a cause but is not anchored; call Anchored(world) when creating it."), kind);

    /// <summary>Cites <paramref name="causeId"/> when there is one, otherwise marks the event Natural.</summary>
    public PendingEvent CausedByOrNatural(EventId causeId, CauseKind kind) =>
        causeId.Value > 0 ? CausedBy(causeId, kind) : Natural();

    /// <summary>Records the stored event <paramref name="causeId"/> as the primary cause of this event.</summary>
    public PendingEvent CausedBy(EventId causeId, CauseKind kind) =>
        causeId.Value > 0 ? this with { CauseEventId = causeId, Cause = kind } : this;

    /// <summary>As above; a null or empty id leaves the event without a cause.</summary>
    public PendingEvent CausedBy(EventId? causeId, CauseKind kind) =>
        causeId is { } id ? CausedBy(id, kind) : this;
}
