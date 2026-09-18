# M17 — Exploration & the Unknown

**Status:** COMPLETE — 2026-09-17. All phases (17.0-17.4) shipped same day.

See `docs/roadmap.md` § "M17" for the one-line scope statement: land expeditions mirroring the
M11 water-crossing pattern; first contact with an unknown ancestry or beast species; ruins/
artifacts from a previously collapsed civ discoverable by a later civ.

## Audit (2026-09-17)

Traced the systems M17 needs to extend or mirror:

- **M11's `SeaVoyage` pattern is the template but is itself incomplete.** `GoalType.SeaVoyage`
  is formed in `CharacterBehaviorPhase` when a civ has no local land frontier and owns a `Port`;
  travel is a plain `MoveToTile`, with land↔water transitions detected in
  `ResolveMoveWithVoyageTracking` to emit `SeaVoyageEmbarked` (5101) / `SeaVoyageCompleted`
  (5102). `Enumerations.cs` has a standing `// V2: SeaVoyageLost = 5103` stub — the failure mode
  was never built. M17's land-expedition goal should mirror the EMIT/RESOLVE shape but is the
  first to actually implement a "lost" failure roll; once proven out, `SeaVoyageLost` becomes a
  trivial follow-up (not in scope here, but flag it as a fast-follow).
- **No "unknown territory" or "known ancestry/civ" concept exists below the civ level.**
  `CivContact` (`YearFirstContact`/`YearLastContact`) already tracks civ↔civ first contact, but
  there is nothing for civ↔ancestry or civ↔anything-else. `AncestryConfig` is static per-world
  gen config, not a per-civ discovery state. Confirmed via grep: no `fog`/`discovered`/
  `explored`/`visible`/`undiscovered` concept anywhere in `WorldEngine.Sim`. This is genuinely
  net-new — keep it minimal: a per-civ `HashSet`-shaped "known ancestries" record, mirroring
  `CivContact`'s shape rather than inventing a tile-visibility/fog-of-war system (out of scope —
  no gameplay reason yet for per-tile fog when the deliverable is a first-contact narrative beat).
- **Correction (2026-09-17):** an initial pass of this doc claimed no beast/wildlife entity type
  exists — wrong, only `TileData` was checked. `LegendaryBeast` (`Entities/Beasts/`) is a full
  entity type with a `SpeciesId`, spawned/tracked by `BeastSpawner`/`EntityBehaviorPhase`, already
  hunted via `GoalType.SlayBeast`. **Second correction:** `EventType.BeastEncountered` (2006) is
  beast-vs-beast only (`EntityBehaviorPhase.FireEncounterEvent`) — the character-facing path is
  `CharacterBehaviorPhase.CheckBeastEncounters`, which iterates every `LegendaryBeast` sharing a
  character's tile and, past an aggression floor, rolls `BeastEncounterChance` to decide whether
  it turns into an attack (`BeastAttackedChar`). "First contact with a beast species" hooks at the
  top of that per-tile iteration — before the aggression filter and before the attack roll, since
  simply sighting a beast (not necessarily being attacked by it) is the encounter — with a per-civ
  "first time this species was sighted" check, mirroring the ancestry-contact record below. This
  fires for expedition travelers with zero new movement code, since they're ordinary characters
  already running through `CheckBeastEncounters` every tick.
- **Ruins and artifacts are separate systems that never talk to each other.**
  `CivTracker.RegisterRuin` (called from war destruction, M16 disasters, and starvation
  abandonment) records a `RuinRecord` (tile, settlement name, origin civ, year, cause) into
  `world.Ruins` but never touches artifacts. Separately, the M5 artifact system already has
  `ArtifactOwnerKind.Lost` with a static `ArtifactOwner.Lost` instance — built but never assigned
  by anything. The natural hook: `RegisterRuin` should transition any artifact owned by the
  destroyed settlement to `ArtifactOwner.Lost`, and a new discovery mechanic re-assigns ownership
  away from `Lost` when a later character finds the ruin. This reuses two existing substrates
  instead of building a parallel "buried treasure" system.
- **EventType ranges:** SeaVoyage occupies 5101-5102 (5103 reserved, unused). Artifact events are
  6001-6003. M17 claims **5200-5299** for expedition events (mirroring the 5100 block) and
  **6004+** for the artifact-discovery event, both open ranges per
  `docs/interface_contracts_events.md`.

## Phase plan

- **17.0 — Land expedition goal.** ✅ Shipped 2026-09-17. New `GoalType.LandExpedition`, formed in
  `CharacterBehaviorPhase` analogous to `SeaVoyage`'s formation conditions but for characters
  facing a land frontier that is distant/hazardous rather than a coastline (config-gated distance
  threshold, new `SimConfig` section). Plain `MoveToTile` travel; a new resolve-tracking wrapper
  rolls expedition risk per tick in transit (config-driven probability, scaling with distance from
  known territory) and can kill the character outright as a "lost expedition" outcome — the first
  real implementation of the failure mode M11 stubbed out and never built. New events:
  `LandExpeditionEmbarked` (5200), `LandExpeditionCompleted` (5201), `LandExpeditionLost` (5202).
  On success, the character gets a fresh `FoundCity` goal at the destination, same loop-closing
  pattern as `SeaVoyageCompleted`.
- **17.1 — First contact.** ✅ Shipped 2026-09-17. Per-civ "known ancestries" record (new table, shaped like
  `CivContact` but keyed by ancestry rather than civ), populated when an expedition or ordinary
  settlement founding brings a civ's territory adjacent to a settlement of an ancestry it has
  never met. New event `AncestryFirstContact` (5203). Beast-species first contact reuses the
  existing `CheckBeastEncounters`/`BeastEncountered` (2006) path rather than a new hazard system:
  add a per-civ "known species" set (same shape as known-ancestries) and, at the point
  `BeastEncountered` is already emitted, additionally emit `SpeciesFirstEncountered` (5204) the
  first time any member of a civ encounters a given `SpeciesId`. No new risk roll, no new tile
  flag — expedition travelers get this for free since they're ordinary characters already running
  through `CheckBeastEncounters` every tick.
- **17.2 — Ruin & artifact discovery.** ✅ Shipped 2026-09-17. `RegisterRuin` transitions any artifact owned by the
  destroyed settlement to `ArtifactOwner.Lost` (zero new schema — the enum member already
  exists). A character whose expedition or ordinary movement reaches a ruin tile rolls a discovery
  chance against `world.Ruins` at that location; on success, one `Lost` artifact at that ruin
  transfers to the discovering character (reuses the existing ownership-transfer path, cause
  `"discovered_ruin"`). New event `ArtifactDiscovered` (6004), carrying the artifact id and the
  originating `RuinRecord`'s origin-civ/year so the discovery event can narrate "recovered from
  the ruins of the [long-dead civ]."
- **17.3 — Narrative/UI parity.** ✅ Shipped 2026-09-17. `Presenter.EventVerbPhrase`/
  `GoalIntentPhrase` labels added for all new event/goal types (done incrementally in 17.0-17.2).
  Added the new events to `EventLogPanel.IsCharacterEvent` and `CharacterProfilePanel`'s event
  label switch (`AncestryFirstContact` excluded — it's civ-level, no character actor).
  `TileInspectorPanel`'s ruin-cause rendering needed no changes — confirmed it already renders
  `RuinRecord.Cause` as raw text, so `"lost_expedition"` shows up automatically. No new panel.
- **17.4 — Balance pass.** ✅ Shipped 2026-09-17. `ExplorationBalanceInstrumentationTests`
  (3 seeds x 300 years, default 1000x800km world). Real finding: `AncestryFirstContact` fires
  reliably (4-17 per seed) since it's purely proximity-based. `LandExpeditionEmbarked` and
  `SpeciesFirstEncountered` were **both 0 across all 3 seeds**, even at 600 years — instrumenting
  `SeaVoyageEmbarked` (also 0) and `BeastAttackedChar` (0-1) alongside them confirmed this isn't
  an M17 regression: LandExpedition fires exactly as rarely as its pre-existing SeaVoyage sibling
  under the same compound trigger (overCapacity + no local frontier), and SpeciesFirstEncountered
  is gated behind the same rare beast/character tile co-location `CheckBeastEncounters` already
  required pre-M17. At this world scale/settlement density both are near-zero by default — a
  world-scale/density tuning question for a future pass, not a defect in 17.0/17.1's mechanics.
  Not asserted as "must fire" since the honest default-config floor is 0; documented as an
  observed-not-asserted note in the test instead of a false claim.
