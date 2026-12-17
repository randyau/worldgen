using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.Organizations;

/// <summary>
/// Shared organization layer backing Civilization (M12) and, from M13-M15, Guild/Religion/Family.
/// Holds membership, the leader seat, and org-to-org relationship state (alliance/war/tension)
/// as an independent fact rather than one derived from the leader's personal RelationshipEdge —
/// see roadmap M12 design decision 1. Civ-specific mechanics that aren't about
/// membership/leadership/relationships (territory, CulturalProfile, war resolution itself) stay
/// on Civilization; only the generalizable state lives here.
/// </summary>
public sealed class Organization
{
    public OrganizationId Id       { get; }
    public OrganizationKind Kind   { get; }
    public string Name             { get; set; }
    public EntityId LeaderId       { get; set; }
    public int FoundedYear         { get; }

    public Dictionary<EntityId, Membership> Members { get; } = new();

    // M15.95: SuccessionCrisisEndYear/WarsAgainst/BorderTension/PeaceTreaties previously lived
    // here too as an intended generalization of Civilization's war/succession state, but no
    // production code ever wrote them for any Organization Kind (Civilization's war/tension/peace
    // mechanics deliberately stayed on Civilization per the M12 12.1 scope decision — entangled
    // with territory/conquest/population, not generalizable membership/leadership state; nothing
    // else populated them either). Removed rather than left as permanent dead weight — see
    // docs/roadmap.md M15.95.

    /// <summary>Standing alliances, tracked as an independent fact rather than derived from leader trust.</summary>
    public HashSet<OrganizationId> Allies { get; } = new();

    /// <summary>
    /// M14 14.0 (decision 10) — a real stored balance, not a live-computed claim on shared
    /// settlement ResourceStores (the original design couldn't represent insolvency or distinguish
    /// one org's money from another's sharing a settlement — see
    /// docs/phases/archive/m14_economy_independent_wealth.md decision 10). Nothing credits this except a
    /// real Wealth transfer in (14.4's ContributeToTreasury); 14.0 only adds the field and its
    /// persistence coverage — no command moves it yet.
    /// </summary>
    public float Treasury { get; internal set; } = 0f;

    /// <summary>
    /// M14 14.0 (decision 10) — resolved once at founding/HQ designation, never re-derived from
    /// the current leader's location (that would make the treasury teleport on every succession).
    /// Null when no settlement context was available at founding (e.g. a Family organization formed
    /// away from any settlement record) — left unpopulated rather than guessed.
    /// </summary>
    public TileCoord? HomeSettlementCoord { get; internal set; }

    /// <summary>
    /// M14 14.4 — edge-trigger latch for <see cref="Core.EventType.TreasuryInsolvent"/>: true while
    /// <see cref="Treasury"/> has been negative since the last time it was seen at or above zero.
    /// Lets CivTracker.CheckTreasuryInsolvency fire the event once per crossing rather than once
    /// per tick the Treasury happens to stay negative — same "fire on crossing, not on every tick
    /// past it" shape as the M13.5 Estrangement/OathBroken cooldown fix.
    /// </summary>
    public bool TreasuryInsolvencyFlagged { get; internal set; } = false;

    /// <summary>
    /// M15 — true once this Organization has no living member left (currently only set for
    /// Religion, the sink half of M15's population balance — see
    /// docs/phases/archive/m15_religion_deepened.md "Long-run balance constraints"). Members/relationship
    /// state are left in place for history queries, same convention as a dead leader never being
    /// removed from Members; conversion/exposure logic (M15 15.1+) must skip extinct religions.
    /// </summary>
    public bool IsExtinct { get; internal set; } = false;

    /// <summary>
    /// The event that emptied the leader seat (the leader's death, or their leaving the faith), kept
    /// until the seat is refilled so the new leader's appointment can cite it. Zero when the seat is held.
    /// </summary>
    public EventId VacatedByEventId { get; internal set; }

    /// <summary>The event that founded this organization (religions), cited by what follows from its existence.</summary>
    public EventId FoundingEventId { get; internal set; }

    /// <summary>
    /// M15 — the ReligionArchetypeConfig.Id this Organization was founded from (Religion kind
    /// only, "" otherwise). Denormalized here rather than re-derived, same precedent as
    /// Membership.CivId being carried for Civilization-kind orgs — conversion/persecution logic
    /// (M15 15.1/15.3) needs a religion's Zealotry/appeal without a config round-trip per roll.
    /// </summary>
    public string ReligionArchetypeId { get; internal set; } = "";

    public Organization(OrganizationId id, OrganizationKind kind, string name, EntityId leaderId, int foundedYear,
        TileCoord? homeSettlementCoord = null)
    {
        Id = id;
        Kind = kind;
        Name = name;
        LeaderId = leaderId;
        FoundedYear = foundedYear;
        HomeSettlementCoord = homeSettlementCoord;
    }

    public bool IsAllyOf(OrganizationId other) => Allies.Contains(other);
}
