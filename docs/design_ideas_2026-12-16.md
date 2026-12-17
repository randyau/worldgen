# Design Review and Mechanic Proposals — 2026-12-16

Scope: a design review of the simulation as of M17 (branch `review-fixes-2026-12`) against the
product goal: a world, history and narrative simulator that crosses Dwarf Fortress (deep emergent
legends), Minecraft (a physical, explorable world), Civilization (civs, knowledge, war, economy)
and fantasy novels (heroes, artifacts, faiths, dynasties, quests, monsters), written for
worldbuilders and writers.

It proposes 20 mechanics, then ranks the five with the best value for the effort. Nothing here is
scheduled. M18 (Intrigue & Espionage) is still the next milestone, and these ideas sit next to it;
none of them repeats it.

Sources: `CLAUDE.md`, `docs/roadmap.md`, `docs/codebase_map.md`, `docs/code_review_2026-12-16.md`,
the M13–M17 phase docs, `Core/Enumerations.cs`, `Events/Payloads.cs`,
`Persistence/CausalEdgeBuilder.cs`, `Persistence/SummaryBuilder.cs`, `Civilizations/*`,
`Organizations/*`, `World/RuinRecord.cs`, `Entities/Artifacts/Artifact.cs`,
`Entities/Beasts/*` and `config/beasts.toml`. I verified the gaps below by grep. No sim was run.

---

## 1. What is already strong (not re-proposed)

- **The Organization layer and succession kernel** (M12). Civs, families, guilds and religions
  all have a leader seat, members, loyalty and org-to-org alliances, with one succession resolver.
  Most of the proposals below build on this.
- **Relationship edges are live** (M13). Trust, Fear, Debt (which is inheritable and forgivable),
  rivalry, feuds, placation, defection, oaths and estrangement all affect behaviour.
- **Three power tracks.** Rulers, merchants (personal `Wealth`, persistent trade routes, guild
  treasuries) and religious leaders (conversion, schism, persecution, pilgrimage).
- **Disasters have consequences** (M16). They damage settlements, reuse the ruin path, cause
  famine through ash and blight, and recover over several years.
- **Ruins remember their artifacts** (M17). A destroyed settlement's artifacts become
  Lost-at-tile and can later be discovered, with their provenance.
- **The history pipeline.** Each event gets a significance tier from `SignificanceClassifier`,
  which `SignificanceRescoringPass` can raise later. There are also summary tables (dynasties,
  succession chains, eras) and a `GetCausalChain` query.

## 2. Where the simulation is thin

1. **Causes are barely recorded.** `PendingEvent.CauseEventId` exists, but no emit site sets it:
   the sites I checked pass `null`. The causal graph comes entirely from six heuristics in
   `CausalEdgeBuilder`, which run after the sim and use hardcoded windows, for example "a disease
   within 3 years at the same tile caused the abandonment". So a writer gets "A happened, then B
   happened" and rarely "B happened *because of* A". This is the main reason history reads as a
   list.
2. **Only named characters hold beliefs and identity.** `SettlementStub` stores only a head count.
   It has no faith or ancestry mix. Conversion, persecution and schism therefore happen only among
   Tier1/Tier2 characters. When a famine hits, the population shrinks but nobody moves. The
   `EntityKind` values `RefugeeGroup`, `ReligiousMovement`, `NomadGroup`, `MonsterGroup` and
   `Army` are defined but never used.
3. **After worldgen, the physical world rarely changes for civs.** `IsPOICandidate` tiles are
   flagged and nothing reads them. `TileData.RoadLevel` is always 0. Nothing in the sim writes a
   `LocalTileDelta`. Places never get names or reputations. The "Minecraft" side stops once the
   world is generated.
4. **Names don't carry deeds.** Epithets are rolled at random at birth
   (`CharacterFactory.cs:91–94`). Slaying a dragon, betraying a king or forging a legendary sword
   doesn't change what a character is called. Renown exists only as a Tier2 `Notability`
   promotion counter.
5. **Grudges die with the person who holds them.** Rivalry is stored on character-to-character
   edges. `Organization` stores only `Allies`, with no grievances. M13 passes down traits and
   debt, but not grudges. Feuds that span generations, a staple of the source genres, can't
   happen.
6. **Knowledge is a counter.** `ScholarDiscovery` increments `TotalScholarDiscoveries` and grants
   a small bonus. There are no techs: nothing is learned, spread, lost or rediscovered. This is the
   biggest gap on the Civilization side.
7. **Wars have few reasons.** `WarCause` has five values: encounter, border tension, succession
   crisis, weak neighbour and resource shortage. There is no claim, holy war, revenge or
   reconquest. Wars are also resolved abstractly, with no armies (that is fine as it stands).
8. **Monsters wander and raid but don't anchor stories.** Beasts have a `HomeTile` but no lair or
   hoard. Ocean beasts (several mythological species) can never threaten anyone, because a
   `SeaVoyage` always succeeds (the `// V2: SeaVoyageLost` stub).
9. **Artifacts are fixed at creation.** The `Artifact` record never gains history after it is
   made. A sword that killed three kings reads the same as a new one.
10. **Eras are labelled from counts.** `SummaryBuilder.BuildEras` chooses from four templates
    based on event counts, so you get "the age of conflict" or "the plague years". The roadmap
    deferred myth and unreliable history because there was no belief machinery.

---

## 3. Proposals

Size: **S** is about a day, **M** a phase, **L** a milestone-sized phase group. Every proposal
follows the project rules: constants live in `SimConfig`/TOML, randomness comes from `WorldRng`
with a new salt in `SimRngSalts`, commands and payloads are plain-data sealed records, and new
`ICommand`s are wired into both `CivTracker.Resolve` and `CharacterBehaviorPhase.ResolveCommand`.

Each new `EventType` needs an `EventCatalog` row. Each new `GoalType` needs a `GoalTypeTraits`
row and `[utility_affinity]` rows; code review item M4 notes that adding a goal currently touches
up to eight places. New persisted state goes through `WorldStateMapper`/DTO, and pre-release
saves don't need back-compat. Anything with a new frequency profile needs a band in
`config/balance_invariants.toml`.

### A. Recording and surfacing history

#### 1. Causal threading at emit time ("because" links)
- **Mechanic:** When an event is caused by another, record that cause as the event is emitted
  instead of guessing afterwards. Each goal stores the event that triggered it, for example
  `GoalData.OriginEventId` pointing to the death that created an Avenge goal or the famine that
  created a Flee goal. Each war stores its `WarDeclared` event id. Each `ActiveDisaster` stores
  its origin event, which `OriginEventId` already does. Every downstream emit (goal resolution,
  battle, conquest, grief, succession, conversion after persecution, and so on) then passes that
  id as `CauseEventId`.
- **Payoff:** This is the substrate every recording feature needs. `GetCausalChain` becomes
  real, so a writer can click "Why?" on any event and follow it back through generations:
  conquest ← war ← succession crisis ← assassination ← the rivalry that started it.
  `SignificanceRescoringPass` also gets real "had consequences" signals in place of time-window
  guesses.
- **Sketch:** `PendingEvent` already has the field and `EventStore.cs:166` already writes it to
  `CausalEdges`. Add `long OriginEventId` to `GoalData`, `Civilization.WarsAgainst`
  bookkeeping, `TradeRoute` and `RuinRecord`. Emit sites need the triggering event's id before
  Phase 7 assigns ids, so either Phase 7 hands out ids on request or each `PendingEvent` gets a
  provisional handle that Phase 7 maps to the final id. Keep `CausalEdgeBuilder`'s heuristics
  only as a fallback, flagged with `EdgeType = "inferred"`. **M.**
- **Risks:** The id handoff across phases is a cross-cutting change to the `PendingEvent`
  contract, so ask before choosing the mechanism, as CLAUDE.md requires for interface changes.
  Determinism isn't affected, because nothing reads the ids to make decisions. It adds a little
  DB size.

#### 2. Sagas: queryable narrative threads
- **Mechanic:** A post-sim pass in `SummaryBuilder` groups events into **threads**. A thread is a
  connected component of the causal graph from #1, merged with events that share protagonists,
  and is closed when its chain goes quiet for N years. Each thread gets a span, a cast (the top
  entities by participation), a peak significance, a kind (feud, war, dynasty, faith, quest,
  catastrophe) and a templated title such as "The Feud of the Harrowmere and the Vael, 312–388"
  or "The Fall of Kesh". It is stored in a `Sagas` table with a `SagaEvents` join table.
- **Payoff:** This changes the experience from "scroll the event log" to "browse the stories
  this world produced", which is the core product for a writer. It also gives a natural unit for
  export, and for a future V2 prose hook if one is ever added.
- **Sketch:** Add tables in `Persistence/DatabaseSchema.cs`, a builder next to `BuildEras`, and
  `IHistoryQuery.GetSagas(filter)` and `GetSaga(id)`. In the UI, add a Sagas panel on the
  existing kit (an `EntityLink` list plus a timeline). Title templates go in a TOML table keyed
  by saga kind. **M**, and it depends on #1, since without it the threads are weak.
- **Risks:** Thresholds need tuning so it doesn't return one giant thread or a thousand tiny
  ones; expose them in config. Runtime is a graph pass after the sim, cheap at about 1.7M events.

#### 3. Annals: the biased civic record
- **Mechanic:** Each civ keeps **annals**, a record of the events it knows about. Knowledge
  comes from membership, `KnownCivs` fidelity and the reach of the civ's chroniclers (Scholar
  Tier2s). Each entry gets a **framing** chosen deterministically from the civ's stance: its own
  victories are inflated (the casualties or significance it records are scaled up), its defeats
  are omitted or recast as "treachery", and rulers of rival civs get pejorative epithets. A civ
  without scholars records only Headline events. A collapsed civ's annals become an artifact-like
  "chronicle" that later explorers can discover in its ruins.
- **Payoff:** This is the deferred "myth / unreliable history" feature, with the minimum belief
  machinery it needs: who knew, and how they told it. A writer can compare the truth with what
  Kesh believed. It ties scholars, contact fidelity, war, ruins and M17 discovery together.
- **Sketch:** Add a `CivAnnals(CivId, EventId, Framing, Distortion, RecordedYear)` table, written
  in Phase 7 when an event is gated. Framing comes from a small rule table in a TOML
  `[annals]` section. Add `IHistoryQuery.GetAnnals(civId)` and a "Their version" tab in the Civ
  History panel. Behaviour stays unaffected in v1; later, annals could feed grievances (#6) and
  claims (#10). **M–L.**
- **Risks:** Storage, since it writes one row per (civ, event) pair. Limit it to Regional tier
  and above and to civs that know the event. Keep it out of decisions at first to protect the
  balance bands.

#### 4. Place names: a toponym registry
- **Mechanic:** When significant events cluster at a tile (a battle, a massacre, a beast slain, a
  martyrdom, an eruption that buried a town), the tile gets a **name** built from templates and
  the cause: "the Field of Ashes", "Wyrmfall", "the Weeping Ford". Ruins, holy sites (#9), lairs
  (#5) and road junctions (#12) are named the same way. Later events at that tile use the name in
  their text: "fought again at the Weeping Ford".
- **Payoff:** It produces a map a writer can use: a world whose geography holds its history, in
  the style of Dwarf Fortress legends. Repeated battles at one name build resonance. Cheap.
- **Sketch:** Add `WorldState.PlaceNames: Dictionary<TileCoord, PlaceName(Name, OriginEventId,
  Year)>` and an annual pass that checks a per-tile accumulator of significance against
  `[toponyms].naming_threshold`. Name pools go in a TOML file the way `settlement_names` does.
  Payloads gain an optional `PlaceName`. Show it in the tile inspector and as a map label. **S–M.**
- **Risks:** Iterate the accumulator in sorted order to stay deterministic. Name repetition can be
  handled with the syllable generator from the M15 namespace work.

### B. Characters, legends and fantasy tropes

#### 5. Lairs and hoards
- **Mechanic:** A legendary or mythological beast's `HomeTile` becomes a **lair**. When it kills a
  character or raids a settlement, it carries the spoils home: the victim's artifacts become
  Lost-at-lair, and stolen stores and wealth become a `WealthDrop` at the lair. A lair with a
  hoard above a threshold becomes a known site that emits `LairEstablished`. That draws
  `SlayBeast` and `CovetArtifact` goals from characters who know of it, using region or civ
  knowledge. The slayer claims the hoard, and a lair whose beast dies becomes a ruin-like site
  with its own place name (#4).
- **Payoff:** This is the dragon-and-gold story, built from parts that already exist: M5 Lost
  artifacts, the `WealthDrop` claim, `SlayBeast` and beast raids. It joins monsters, the economy,
  artifacts and heroism, and gives beasts a reason to be remembered.
- **Sketch:** In `EntityBehaviorPhase` and `CharacterBehaviorPhase.cs:1838` (BeastSlain), plus the
  wildlife-raid code, move spoils to `HomeTile` through `ArtifactRegistry` and `WealthDrop`. Add a
  `Lair` registry keyed by beast id. Add `LairEstablished` and `HoardClaimed` events and a
  `[beasts.lairs]` config section (hoard threshold, carry fraction). Goal formation reads lair
  sites in `GoalManager`. **M.**
- **Risks:** This adds a new wealth sink and source, and M14 calibrated the money supply.
  `WealthDrop` spoilage already covers drops, so lair wealth needs the same treatment. Add a
  balance band for `HoardClaimed`.

#### 6. House feuds: grievances between organizations
- **Mechanic:** Add `Organization.Grievances: Dictionary<OrganizationId, Grievance(Weight,
  OriginEventId, SinceYear)>`. A killing, a betrayal, a broken oath or a seized inheritance
  between members of two Family (or Guild or Religion) orgs adds weight. The grievance belongs
  to the house, so it outlives the people. Heirs who join or succeed to the seat take on Avenge
  or Rivalry goals against *any* adult member of the other house, chosen by kin closeness.
  Weight decays slowly. A feud can be settled by an intermarriage, by paid wergild (a `Debt` or
  `Wealth` transfer through existing commands) or by a ruler's arbitration.
- **Payoff:** It produces Montague-and-Capulet stories that span centuries, the clearest missing
  fantasy and saga trope. It links M13 family, M14 wealth (wergild), M12 orgs and the Avenge
  goals, and it is a strong source of threads for Sagas (#2).
- **Sketch:** `Organization.cs` gets the field. Org-pair rules are generalised from the existing
  `RivalryEscalatedToFeud` code in `CivTracker`. Goal seeding happens in `GoalManager` when
  someone joins or succeeds (the `SuccessionResolver` hook). New events: `FeudDeclared`,
  `FeudEnded` with outcome `marriage|wergild|extinction|arbitration`. New `[feuds]` config.
  **M.**
- **Risks:** Kill feedback could run away and wipe out families; cap it with a max active weight
  and a decay rate, and track `FeudDeclared` per century in the balance bands. Iterate
  `Grievances` in sorted key order.

#### 7. Earned epithets and renown
- **Mechanic:** Characters gain **Renown** (a float) from deeds, and their first big deed rewrites
  their epithet from a deed table: BeastSlain gives "Wyrmbane", winning a decisive battle "the
  Conqueror", forging an artifact "the Smith", OathBroken "Oathbreaker", kin-slaying "Kinslayer",
  founding a religion "the Prophet". Renown raises a candidate's score in succession, attracts
  followers (higher loyalty when people join an org this character leads) and replaces
  `Notability` for Tier2→Tier1 promotion.
- **Payoff:** Names start telling stories, and the event log reads "Aldric Wyrmbane" without
  extra effort. Heroic deeds now have lasting stakes, since they turn into political capital. It
  joins beasts, war, artifacts, religion and succession.
- **Sketch:** Add `Renown` and `EpithetSource` to `Tier1Character` (and `Tier2Character`, folding
  in `Notability`). Add a `[renown]` table (deed → renown gain, epithet pool, priority) and an
  `EpithetEarned` event. `SuccessionResolver`'s scoring adds a renown weight. Changes to
  `IdentityData` stay immutable by using record `with`. **S–M.**
- **Risks:** It touches succession scoring, so the band for the `UnstableThrone` trait may move.
  Old events keep the old epithet, which is correct.

#### 8. Artifact biographies and curses
- **Mechanic:** Each artifact keeps a short **deed list**: each owner, each kill or battle it was
  present at, and how each owner died. This is capped at about eight entries plus a counter.
  Quality-derived covet value grows with fame. Once N consecutive owners have died violently,
  the artifact is marked **cursed**. Cursed items repel cautious characters (dampened covet),
  attract ambitious and aggressive ones, and become a target for a "destroy it" goal by
  high-Compassion or devout characters.
- **Payoff:** The cursed ring and the sword of kings, emerging from what actually happened rather
  than being authored. It gives M5 artifacts stories that grow over time and strengthens the
  covet, theft and war motives.
- **Sketch:** Add `Deeds` (an immutable list of value records) and `IsCursed` to `Artifact`.
  Append through `ArtifactRegistry` from the existing transfer, death and battle sites. Add an
  `ArtifactCursed` event and a `DestroyArtifact` goal and command, with a `[artifacts.curse]`
  config. **S–M.**
- **Risks:** The save grows by a bounded amount per artifact. The decay sink in
  `ArtifactDecayPhase` already bounds the artifact count.

#### 9. Holy sites and sacred geography
- **Mechanic:** When a religion is founded, it consecrates a **holy site**: the nearest
  `IsPOICandidate` tile (a volcanic high-magic tile, a river mouth or a fault junction), or the
  founder's place of martyrdom if they die violently. Holy sites become pilgrimage targets in
  place of the current target, raise local conversion and can change hands in war. A site
  captured by a rival faith is **desecrated**. That creates a grievance (#6) and a new
  `WarCause.HolyWar`, which can lead to crusade-style wars.
- **Payoff:** It finally uses the POI layer, which costs nothing because it is already generated.
  Religion becomes geography, wars gain a motive that isn't about resources, and pilgrimage
  roads (#12) follow. `MagicIntensity` is used only as a site-selection weight; magic has no
  behaviour, as the V2 rule requires.
- **Sketch:** Add `HolySites: List<TileCoord>` to the religion `Organization`, set at
  `ReligionFounded` in `CharacterBehaviorPhase`. Retarget the Pilgrimage goal. Add
  `HolySiteConsecrated` and `HolySiteDesecrated` events and a `WarCause.HolyWar` branch in
  `CivTracker.War.cs`'s cause switch. New `[religion.holy_sites]` keys. **M.**
- **Risks:** Holy war could add to the war-dominance headline bias the roadmap warns about, so
  keep its weight modest and check the war-rate band.

#### 10. Claims, pretenders and reconquest
- **Mechanic:** Record **claims**: `Claim(ClaimantOrgOrDynasty, SettlementTile, Kind, SinceYear,
  OriginEventId)`. Claims arise when a settlement is conquered (the former civ or dynasty claims
  it back), when a civ splinters (the parent claims the splinter), when a ruler is exiled or
  dispossessed, and when a collapsed civ's last dynasty survives in exile. A claim passes down
  through family succession. When a claimant gains power, a new `WarCause.Claim` drives
  reconquest wars. Exiles at a foreign court can become pretenders backed by that host civ.
- **Payoff:** "The rightful king in exile" and centuries of irredentist wars. This links
  conquest, splinters, dynasties, defection and war. A collapse becomes a seed for later stories
  instead of an ending, and it complements M18's coups without duplicating them.
- **Sketch:** Add `WorldState.Claims`, written in `CivTracker.War.cs` (conquest),
  `CivTracker.Unrest.cs` (splinter) and the civ-collapse path. Family succession carries them
  through `SuccessionResolver`. Add `ClaimPressed` and `ClaimRenounced` events and `[claims]`
  config (decay, strength by kinship). **M.**
- **Risks:** Over a long run, claims pile up into permanent war; decay them and drop them when
  the claimant's line dies out. Add a band for the claim-war share of wars.

#### 11. Prophecies
- **Mechanic:** A religion's leader can **proclaim a prophecy** when a rare event happens near a
  holy site, such as an eruption, a harsh winter or a beast's awakening. A prophecy is a plain
  data record with an *omen* (the event), a *condition* chosen from a small grammar ("a ruler of
  {civ} falls", "{beast} is slain", "{holy site} is taken") and a deadline. The sim checks each
  open prophecy every year. Devout characters form goals to *fulfil* it (for example SlayBeast
  against the named beast); characters it targets form goals to *prevent* it. If it is
  fulfilled, the religion gains converts and the prophet gains renown. If it fails, a schism
  becomes more likely.
- **Payoff:** Self-fulfilling prophecies are a classic fantasy-novel driver, and here they come
  from real sim state, not authored text. They join religion, disasters, beasts and succession,
  and they give writers built-in foreshadowing, since the prophecy event appears before the
  outcome in the log.
- **Sketch:** Add `WorldState.Prophecies`, the `ProphecyProclaimed`, `ProphecyFulfilled` and
  `ProphecyFailed` events, and an annual check in the religion code (the extraction suggested by
  code review item C4, `ReligionSystem`). Condition templates go in `config/religions.toml` per
  archetype. Goal seeding reuses the existing goal types with a `TargetId`. **M.**
- **Risks:** Characters steering toward fulfilment can skew rates, so cap open prophecies per
  religion. The checks are cheap.

#### 12. Commissions and quests
- **Mechanic:** Leaders of orgs (rulers, guild masters, high priests) can **issue a commission**
  when a problem hurts their org: a beast keeps raiding, an artifact is lost in a ruin, a member
  has been murdered, a holy site has been taken. It is a posted record with a reward (treasury
  wealth, a land grant to found a settlement, or marriage into the leader's family). Characters
  who see it weigh the reward through the utility scorer and take it on. Success pays out and
  gives renown; failure or death can lead to Avenge goals and more commissions.
- **Payoff:** It turns the existing SlayBeast, CovetArtifact and Avenge goals into *quests* with
  a patron and a stake, the backbone of fantasy plots. It also gives org treasuries a use beyond
  hoarding, and joins orgs, economy, monsters, artifacts and renown.
- **Sketch:** Add `WorldState.Commissions` and an `IssueCommission` command for leaders (wired in
  both resolvers). Add a `GoalData.CommissionId` link, the `CommissionIssued`,
  `CommissionFulfilled` and `CommissionFailed` events, and a `[commissions]` config (reward
  scaling, max open per org). **M.**
- **Risks:** Treasury drain changes M14 balance; cap rewards as a fraction of the treasury.

#### 13. Royal marriages and wards
- **Mechanic:** A peace treaty or alliance between civs can be sealed with a **political
  marriage** between members of the two ruling Family orgs, or with a **ward** (a child fostered
  at the other court, a softer version of a hostage). The alliance's durability depends on the
  bond: if the spouse dies, is estranged or the ward is harmed, the alliance breaks and a
  grievance forms (#6). Children of such marriages inherit claims (#10) to both thrones.
- **Payoff:** Marriage becomes statecraft, and the M13 domestic drama spreads into diplomacy: a
  divorce can now start a war. It joins family, alliances, claims and succession.
- **Sketch:** In `CivTracker.Diplomacy.cs`'s alliance and peace path, pick the best eligible pair
  and emit a `Marry` with a `Political` flag. Add an `AllianceBondId` on the org alliance and
  watch for the bond's death or estrangement. Add `WardTaken` and `WardReturned` events and a
  `[diplomacy.marriage]` config. **M.**
- **Risks:** It depends on how many eligible unmarried kin there are, so fall back to a plain
  treaty. It interacts with marriage-rate bands.

### C. Society, economy and knowledge (the Civilization side)

#### 14. Settlement demographics: faith and ancestry shares
- **Mechanic:** Each settlement carries small fixed arrays: the top three faiths (religion org id
  and share, plus an "unaffiliated" share) and the top three ancestries. Conversion by Tier1/Tier2
  missionaries, emissaries and pilgrims now moves a share, not one person. Persecution targets
  minority shares, which raises unrest and starts migration (#15). A settlement whose majority
  faith or ancestry differs from its civ's sees more secession pressure.
- **Payoff:** Faith and identity stop being only elite affairs. Schisms gain a regional base, and
  splinters follow real faultlines. Religion, unrest, secession, war and culture are linked.
  Most later social mechanics need this layer.
- **Sketch:** Extend the `SettlementStub` record with two value-type arrays of
  (`long id`, `float share`), or two sidecar dictionaries on `WorldState` keyed by tile to keep the
  record small. Initialise from the founder. Apply annual drift in a new new demographics phase
  (annual, after `PopulationDynamics`). Add a `MajorityFaithChanged` event and a `[demographics]`
  config. **L**, because there are many touch-points.
- **Risks:** Per-tick cost has to stay annual-only. Snapshot and DTO size grow. Changing the unrest
  formula shifts the splinter band, so re-baseline it deliberately.

#### 15. Refugee waves and diasporas
- **Mechanic:** When famine, war conquest, disaster or persecution passes a threshold, a share of
  a settlement's population leaves as a `RefugeeGroup`. That entity kind already exists and is
  unused. The group moves toward the nearest settlement that shares its faith or ancestry and
  isn't hostile, or founds a camp that can become a settlement. Hosts gain population and
  pressure on food and unrest. Refugees bring their faith and ancestry shares (#14), forming
  diasporas, and lasting grievances (#6) against whoever drove them out.
- **Payoff:** This is the "famine causes migration, migration causes a new faith or a war"
  chain the brief asks for. Catastrophes now redistribute people and culture across the map
  instead of only reducing numbers.
- **Sketch:** Add a `RefugeeGroup : SimEntity` (or a lightweight record in `WorldState`) that steps
  toward its target in `EntityBehaviorPhase` using the travel-to-tile logic (code review item M5
  dedups the three copies first). Add `ExodusBegan`, `RefugeesSettled` and `RefugeesPerished`
  events, and a `[migration]` config. **M**, after #14.
- **Risks:** Population accounting must be conserved, so add an invariant test. Disease can travel
  with refugees, which is good drama but needs a band.

#### 16. Knowledge as a tradeable, losable asset
- **Mechanic:** Turn `ScholarDiscovery` into a per-civ **knowledge set** built from the existing
  discovery categories in `CreatedGoodType`: Agriculture, Medicine, Astronomy, Mathematics,
  Engineering, Philosophy, Navigation and Metallurgy. Each category has a few levels with small
  mechanical effects:
  - Agriculture: fertility multiplier
  - Medicine: disease mortality
  - Navigation: required for or improves `SeaVoyage`
  - Metallurgy: war strength
  - Engineering: improvement cost and road building
  - Astronomy: lets prophecies (#11) be proclaimed from eclipses
  - Philosophy: unrest damping

  Knowledge spreads along trade routes, through contact fidelity and by conquest. It is **lost**
  when a civ collapses and no successor holds it. It can be **rediscovered** by finding a ruin's
  library, a "Codex" artifact category that M17 discovery can find.
- **Payoff:** It fills in the Civilization pillar with lost golden ages, rediscovery from ruins
  and trade as a vector for ideas. It links scholars, trade, exploration, war, disease and
  seafaring.
- **Sketch:** Add `Civilization.Knowledge: Dictionary<CreatedGoodType, byte>`, raised in
  `Tier2BehaviorPhase` (Scholar). Diffusion is an annual pass in `KnowledgePropagationPhase`, which
  already has the right name and cadence. Effects are read through config multipliers in the
  phases that use them. Add `KnowledgeGained`, `KnowledgeLost` and `KnowledgeRediscovered` events
  and a `[knowledge]` config. **M–L.**
- **Risks:** Every effect changes balance. Ship it with all effects scaled to 0, then switch them
  on one at a time with bands.

### D. The physical world (the Minecraft side)

#### 17. Roads that emerge from traffic
- **Mechanic:** Trade caravans, pilgrims, expeditions and war movement raise the
  `TileData.RoadLevel` byte (unused today) on the tiles they cross. Roads decay without traffic.
  Higher levels speed travel and caravans, carry disease, faith and knowledge faster, and give
  invaders a route. An abandoned high-level road survives as an "old road", shown on the map
  and in local view, through a local-scale delta along the path.
- **Payoff:** The map records its own history, Roman-road style: a road network grows out of
  real trade and pilgrimage, and an empire's old roads outlast it. It links M14 trade, M15
  pilgrimage, M17 expeditions, disease and war.
- **Sketch:** Traffic is accumulated where `TradeRoute` caravans step and where the
  travel-to-tile goal moves characters. An annual decay pass runs in `EnvironmentalPhase`.
  Movement cost reads `RoadLevel`. Add a `[roads]` config, a map overlay and a `RoadBuilt` event
  for a level crossing (Regional tier at most). **M.**
- **Risks:** Tile writes happen on the sim thread, which is fine. Cost is per stepped tile per
  tick, so do bounded work. The snapshot already copies the tile grid.

#### 18. Perilous seas: shipwrecks and sea monsters
- **Mechanic:** Fill in the `// V2: SeaVoyageLost` stub. Voyage risk depends on the storm
  corridor, which `WorldState.StormCorridorNormalizedLat` and `StormCorridorHalfWidth` already
  store, on season, on Navigation knowledge (#16) and on ocean mythological beasts along the
  route. Several species in `beasts.toml` are ocean or coastal, and today they can never
  interact with anyone. A failed voyage either sinks, leaving the party dead and artifacts
  Lost-at-sea for a later diver or legend, or wrecks the party on an unknown coast, which can
  trigger an M17 first-contact event.
- **Payoff:** Odysseys and shipwrecks, sea monsters with real victims, and lost treasure under
  the waves. It gives purpose to dormant ocean beasts and joins seafaring, exploration, beasts
  and artifacts. It also raises the near-zero first-contact rate the M17 balance pass reported.
- **Sketch:** In the voyage-resolution code from the M11 water-crossing phases, add a `WorldRng`
  roll with a new salt. Add `SeaVoyageLost` (5103, already reserved) and `ShipwreckSurvived`
  events and `[seafaring]` risk keys. A sea beast encounter reuses `CheckBeastEncounters`. **S–M.**
- **Risks:** It lowers the colonisation rate overseas, so check the colony and settlement bands.
  Default risk should be modest.

#### 19. Monuments, tombs and grave goods as physical sites
- **Mechanic:** The `Monument` created good becomes a tile improvement instead of a transient
  event or Regalia artifact. Rulers and heroes with enough renown (#7) are buried in a **tomb**
  at or near the capital, and some of their artifacts are entombed with them as Lost-at-tile
  with an `Entombed` flag. Monuments and tombs survive their settlement as ruin features. They
  can be visited as minor pilgrimages, defaced in conquest (a grievance for #6) and **robbed**:
  entombed artifacts can be discovered and taken, and robbing a tomb gives the "Graverobber"
  epithet and angers the descendant house.
- **Payoff:** Barrows, pyramids and haunted tombs: the classic dungeon of a fantasy world,
  arising from real dead kings. It links artifacts, dynasties, ruins, exploration, renown and
  feuds, and it places tangible objects in the local view.
- **Sketch:** Add `ImprovementType.Monument` and `ImprovementType.Tomb` in
  `World/TileImprovement.cs`. Burial goes in the death path (`KillCharacter`); entombing reuses
  the `RegisterRuin` → Lost-at-tile mechanism. Add a `TileImprovement.Dedicatee` id, the
  `MonumentRaised`, `RulerEntombed` and `TombRobbed` events, and a `[monuments]` config.
  Optionally write a local-scale delta for the structure's footprint. **M.**
- **Risks:** More Lost artifacts strain the decay sink, so give entombed artifacts a lower decay
  rate tuned in config. Watch the artifact-stock band.

#### 20. Crisis-born movements: millenarian cults and peasant risings
- **Mechanic:** When a settlement goes through compounding crises within a window (famine plus
  disease, or disaster plus conquest), a Tier2 character with high Piety or Aggression
  crystallizes as a **prophet or rebel leader**. That uses the `ReligiousMovement` entity kind,
  which is unused. Depending on personality, the leader either founds an apocalyptic sect, a
  `ReligionFounded` with a "doom" archetype, or leads a rising that forces an early
  `CivSplintered` with that leader at its head. Crushing the movement creates martyrs, which
  feed holy sites (#9) and grievances (#6).
- **Payoff:** History stops treating catastrophes as single events: a plague year becomes the
  origin of a faith or a rebel state, with a named founder and a cause the writer can see. It
  links disasters, food pressure, disease, religion, unrest and succession, and it adds headline
  events that aren't wars.
- **Sketch:** Add a per-settlement crisis accumulator, updated in `ResourcePressurePhase`,
  `PopulationDynamicsPhase` (disease) and the disaster damage path, and decayed every year. On a
  threshold crossing, promote a resident Tier2 through the existing crystallisation path and seed
  a FoundReligion goal or call the splinter path in `CivTracker.Unrest.cs` with that founder.
  Add a `MovementArose` event (with `CauseEventId` pointing to the crises, see #1) and a
  `[movements]` config. **S–M**, mostly reuse.
- **Risks:** It raises the religion-founding and splinter rates, so add balance bands. Use a
  cooldown per settlement.

---

## 4. Ranked recommendation: best value for effort

| Rank | Idea | Size | Why |
|---|---|---|---|
| 1 | **#1 Causal threading at emit time** | M | It fixes the main reason history reads as a list. The `CauseEventId` plumbing already exists and is simply never set. Every recording idea and the rescoring pass depend on it. |
| 2 | **#7 Earned epithets and renown** | S–M | It is cheap and visible right away in every log line, and deeds gain lasting stakes. Lairs, quests, tombs and succession all reuse it. |
| 3 | **#6 House feuds (org grievances)** | M | The biggest missing trope (grudges across generations). It sits on the M12/M13 layers that already exist and produces many saga threads. |
| 4 | **#5 Lairs and hoards** | M | Almost entirely built from existing parts (Lost artifacts, `WealthDrop`, `SlayBeast`). It turns beasts from background noise into anchors for stories. |
| 5 | **#2 Sagas (narrative threads)** | M | It surfaces everything above to the writer as stories rather than rows. This is the payoff layer for the product's core audience. |

**Suggested order:**
1. **#1 Causal threading.** It has no dependencies, but it changes the `PendingEvent` contract,
   so confirm the id-handoff design first.
2. **#7 Renown.** Independent, so it can run alongside #1.
3. **#6 Feuds.** It uses #1 for `OriginEventId` and gets better with #7, since a renowned victim
   produces a heavier grievance.
4. **#5 Lairs.** It uses #7 for the slayer epithet and #4 if place names are already in.
5. **#2 Sagas.** Last, so it has real causal edges and feud/lair threads to group.

**Next tier, for a later "people move" milestone:** #14 Demographics, then #15 Refugees, then
#20 Movements, with #9 Holy sites and #16 Knowledge after that. These have the deepest
cross-system payoff, but #14 is an L-sized foundation and changes the unrest and secession
balance, so it deserves its own milestone with a balance pass.

**Cheap extras that fit anywhere:** #4 Place names and #18 Perilous seas.
