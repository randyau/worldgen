# M17.5 — Cause Recording

**Status:** COMPLETE — 2026-12-17 (phases 0-4 shipped; commits d54e57b, 7c4918b, 5185907, f98cc47, dea879e and the phase 4 commit)
**Origin:** `docs/design_ideas_2026-12-16.md` idea #1. Placed before M18 (Intrigue & Espionage)
because later narrative work (sagas, feuds, annals, "Why?" in the UI) all read the cause graph.
**Dev mode:** save format and database schema may break; no migration code.

## Goal

Every recorded event says what caused it, at the moment it is created, instead of the cause being
guessed after the run. A writer can follow any event back to its origin, and a narrative layer
can read the reason ("in revenge for…") rather than invent one.

## Why it doesn't work today

- Event ids are assigned by SQLite when a batch is flushed, up to several ticks after the event
  happened (PhaseRunner batches writes). Nothing can hold an id for an event it just emitted, so
  PendingEvent.CauseEventId is never set.
- The event gate (EventGate, via PhaseRunner.RunEventGeneration) drops events before they are
  written, so a link to one could point at nothing.
- Five patterns in CausalEdgeBuilder guess links after the run (disease then abandonment, war
  chains, death then succession, death then grief, avenge goals).

## Decisions (agreed 2026-12-16)

1. **The sim owns event ids.** A counter in WorldState, saved with it. A phase that needs to link
   to an event reserves its id when it creates the event; every other event gets one when it is
   classified. The database stores those ids instead of generating them. Allocation order follows
   phase order, so the same seed gives the same ids.
2. **Events that are a cause are always stored.** A cause anchor flag on the pending event makes
   the gate record it whatever its tier. No links to missing events, no rerouting.
3. **One primary cause per event.** The edge table keeps its shape. A full graph with
   contributing factors is a later, after-the-run analysis; Phase 4 only adds read-side
   scaffolding for it.
4. **Diffuse causes use a cause ledger per civilization:** a bounded list of recent notable
   events, ranked by weight that fades over time. Events with no single trigger (unrest,
   rebellion, secession, migration, war from pressure) cite the top matching entry. Settlements
   and characters inherit their civ's ledger when they have no cause of their own.
5. **A missing cause fails a test.** The default for every event type is "must have a cause".
   Types that are genuinely roots (disasters, births from nowhere, God Mode, world generation)
   are listed as roots. Other exceptions are added one at a time, with a reason, as edge cases
   turn up.
6. **CausalEdgeBuilder is retired.** Its patterns are used once, as a comparison check in
   Phase 1, then deleted.
7. **Link kinds are an enum.** The final list is settled in Phase 0; the starting set is
   Retaliation, Succession, Inheritance, Provocation, Consequence, Opportunity, Desperation,
   Obligation, Faith, Ambition, Grief, Discovery, Intervention.

## Phase 0 — Foundation (size M)

- Event id counter in WorldState; PhaseRunner reserves and assigns ids; EventStore inserts
  explicit ids; PendingEvent gains the reserved id, the cause id, a link kind and the anchor flag.
- Gate bypass for anchor events (reuse the existing God Mode bypass path).
- Cause policy per event type in EventCatalog: Root, RequiresCause (default), or Exempt with a
  reason string. Classify all 114 types.
- Coverage test: runs headless seeds and checks every RequiresCause event has a cause. Types not
  wired yet sit on a temporary allowlist. It is a ratchet: it fails when an allowlisted type has
  uncaused events it should not, and also when an allowlisted type is already fully covered, so
  the list can only shrink.
- Reload safety: the counter takes the larger of the saved value and the highest id already in
  the database.
- Add the link kind column to the edge table; save format version bump; update interface
  contract docs (events and core).
- Tests: id determinism, reload counter, gate bypass, flush ordering, injected and God Mode events.

## Phase 1 — Direct links (size M)

Same-tick and near-term links where the cause is on hand: death to succession, death to grief,
battle to war, conquest to war, disease to abandonment, disaster to damage and famine, conversion
after persecution, goal resolution to its goal event.
- Run the old CausalEdgeBuilder next to the new links on fixed seeds and compare; investigate
  disagreements, then delete CausalEdgeBuilder and its call in EventStore.BuildSummaries.
- Move wired types off the allowlist.

## Phase 2 — Stored origins (size L)

Things that outlive the tick carry the event that created them, so what they cause later cites it:
goals (an avenge goal points at the death), wars, trade routes, ruins, artifacts (created,
forged, claimed), relationships (rivalry, debt, marriage, estrangement), organization membership
and religion founding, settlements founded, characters exiled or crystallized.
- Every field is saved; every emit site that follows from one passes it on.
- Command resolution paths (CivTracker.Resolve and CharacterBehaviorPhase.ResolveCommand) must
  carry the cause through; follow the existing command-dispatch wiring rule.
- Most of the allowlist empties here.

## Phase 3 — Cause ledger for diffuse causes (size M)

- Per-civ ledger: entries of event id, category (famine, war loss, plague, ruler death, tax and
  unrest, religious strife, and so on), weight, year. Bounded size, weights fade each year.
- Producers push entries when notable events happen; consumers (unrest, rebellion, secession,
  migration, war from pressure, defection) take the top entry of the matching category.
- Settlement and character fall back to their civ's ledger.
- Config keys for size, fade rate and categories go in the TOML file; balance tests re-run.

## Phase 4 — Read side (size M)

- History queries: forward consequences, root-cause path, and cause plus link kind per event, next
  to the existing backward chain query.
- Rescoring uses real consequence counts instead of time windows.
- A minimal graph read model (adjacency, typed edges, traversal) for later saga work; no
  clustering logic yet.
- "Why?" action in the event detail view that follows the chain.

## Risks

- **Interface change:** PendingEvent and the id contract are cross-cutting, so Phase 0 updates
  `docs/interface_contracts_core.md` and `docs/interface_contracts_events.md` in the same commit.
- **Reload:** the sim can resume from an older snapshot than the database; handled by the
  counter rule above. Test it.
- **Volume:** anchor events bypass the gate, so the stored event count rises. Measure per phase.
- **Reproducibility:** the reproducibility test must still pass; ids are allocated
  deterministically, but check any hash that includes event ids.
- **Test helpers:** many tests build worlds without a database; the counter must work without one.

## Definition of done

Zero warnings; the fast suite and balance suite pass; the coverage allowlist is empty or every
remaining entry has a written reason; CausalEdgeBuilder is gone; a seeded 300-year run lets
GetCausalChain walk from a late-game event back to a root.


## Outcome

- Sim owns event ids; every non-root event cites one cause with a `CauseKind`. The coverage test
  (`CauseCoverageTests`) has no allowlists: new event types must cite a cause or be declared a root in
  `CausePolicy` with a reason.
- Stored origins: goals, wars, trade routes, organizations (religions), characters (infection, harm),
  the winter, and pairwise things (rivalry, debt, marriage, alliance, pilgrimage, expedition, emissary)
  via `WorldState.OriginEvents`.
- Cause ledger: per-civ, bounded, fading list of hardships (`CauseLedgerConfig`, `[cause_ledger]`);
  diffuse events cite its top entry.
- Read side: `CausalGraph` read model, `GetRootCausePath` / `GetConsequences`, rescoring from downstream
  event counts, a "Why?" dialog in the event log (not visually verified).
- Decisions left open: contributing causes (multi-cause graph) are scaffolded only (`CausalGraph` stores
  lists); `Natural` is used for "routine or chance, no event behind it", which a later pass may refine.
