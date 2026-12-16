# Code Review — 2026-12-16

Three parallel Opus reviewers (sim behaviour, UI/UX, data/infrastructure). Read-only: nothing was
built, run or tested. UX findings are inferred from code, not observed in the running app.

**✔** = re-checked against the code after the review. Everything else is the reviewer's reading.
Effort: S / M / L. **[output]** = changes sim results (re-check balance bands and reproducibility
baselines). **[save]** = changes the save format.

Paths are relative to the project named in each section heading unless fully qualified.

---

## Status (2026-12-16, branch `review-fixes-2026-12`)

| Items | State |
|---|---|
| U1–U8, U11, U12 | Fixed |
| U9 | Fixed by holding panel rebuilds while the mouse button is down |
| U10 | Partly: culture-safe parsing, "this session only" note; still writes from the UI thread, not saved |
| D1–D9, M1–M3, M6 | Done (save format 3.7). M1 has no save/reload continuation test, see below |
| S1–S4 | Fixed (changes sim output) |
| S5 | Fixed, followed by a balance re-tune (changes sim output and save contents) |
| S6 | Unknown affinity names now fail; payload shape and free-text death cause remain |
| D10 | Partly: missing `--config` file errors, fallback to defaults warns; C#/TOML default drift and `--set` typos remain |
| M4, M5 | M5 done. M4 partly: names parsed from enums and checked; spotlight bias and array sizing remain |
| C5, C7 | Done; a test now fails on unread numeric config keys |
| C2, C3, C6 | Partly: Save/New World buttons, `CopyStores`, `SetViewport` removed |
| C1, C4, C8, C9, C10 | Not started |
| X2, X5, X6, X8, X9 | Done (X6 tooltips only on Step) |
| X1, X3, X4, X10, X12 | Partly: confirm New World; camera stops following after a pan; most raw ids gone; Help read-only; filters above log |
| X7, X11 | Not started |

**Checks.** Fast suite: 889 passing. Balance suite: 13 of 13 after the re-tune. On six seeds not
used for tuning, one band missed (seed 1234: no estrangements).

**Still open from tuning.** Religions whose followers have all converted away are never marked
extinct, so the living-religion count only grows.

**Not verified.** No UI change has been seen or clicked; the app was only checked to start and keep
running.

**Known limitation.** A reloaded world still drifts from an uninterrupted run, because the order in
which entities, relationships and dictionaries are enumerated is not reproduced. No missing saved
state was found.

---

## Recommended order

| Stage | Goal | Items |
|---|---|---|
| 1 | Stop data loss; restore broken features | U1, U2, U3, U5, D5, D6 |
| 2 | Make save/load trustworthy | M1, then D1–D4, D7–D9 |
| 3 | Fix sim behaviour bugs, rebalance once | S1–S6, D10 |
| 4 | Make new features hard to half-wire | M2–M6 |
| 5 | UX pass | X1–X12 |
| 6 | Structural cleanup | C1–C10 |

Stage 2 starts with the round-trip test (M1) because it should catch most of the save bugs.
Stage 3 is batched so the balance bands are recalibrated once rather than after each fix.

---

## Bugs — UI (`WorldEngine.UI`)

- **U1 ✔ God Mode does nothing.** `SimLoop.ApplyCommand` (`WorldEngine.Sim/Simulation/SimLoop.cs:161`)
  has no case for the Author* commands, so they are drained and dropped. `AuthoringResolver` is only
  called by tests. Also kills Spotlight's Wander/Settle buttons. Fix: restore the case and test
  through `SimLoop`. **S**
- **U2 ✔ Hotkeys fire while typing.** `Game1.cs:858` never checks text-box focus. `N` in a filter,
  name or settings field starts a new world and deletes the save with no confirmation. Fix: skip
  `Process` when a TextBox has focus or a modal is open; confirm New World. **S**
- **U3 Failed load/generation hangs forever.** Only `IsCompletedSuccessfully` is checked
  (`Game1.cs:369`, `WorldGenPreviewScreen.cs:224,240`). Show the error and a "Start new world"
  button. **S**
- **U4 A pending rebind captures keys while its panel is hidden**; Esc gets bound instead of
  cancelling (`Game1.cs:843`, `KeybindEditor.cs:36`). **S**
- **U5 "Saving..." sticks while paused**; save errors only reach `save_error.log`
  (`SimLoop.cs:106`, `Game1.cs:432`). Show Saved / Save failed. **S**
- **U6 Map strip not drawn with a narrow dock**: `TileMapRenderer.cs:16` hardcodes width 360. **S**
- **U7 Ages are in ticks labelled "s"**, formatted three ways across five sites. One
  `Presenter.Age(ticks)` showing years. **S**
- **U8 Event-log focus lens cannot be cleared.** Nothing calls `SelectionBus.Clear()`; Esc bypasses
  the bus (`Game1.cs:217,689`). Add a "Focused on X [clear]" chip. **S**
- **U9 Lost clicks at speed**: Watch, Tile Inspector, God Mode and Ledger rebuild all widgets every
  snapshot. `EventLogPanel` already solved this for itself. **M**
- **U10 Settings › Simulation writes live `SimConfig` from the UI thread**, culture-sensitive parse,
  never persisted (`SimConfigEditor.cs:~79`). **M**
- **U11** Timeline label leaks on New World (`Game1.cs:932`). **S**
- **U12** Shortcut shows as "Ctrl+OemComma" (`KeybindRegistry.cs:95`). **S**

## Bugs — save/load and data (`WorldEngine.Sim`)

- **D1 ✔ Tile changes are lost on load.** `WorldStateMapper.FromDto:383` regenerates terrain from
  the seed, discarding moisture, biome drift, sea-level change, disaster flags and fertility
  depletion. It also uses *current* config, so edited worldgen keys silently change terrain under
  saved settlements. Fix: persist the tile grid and seasonal profiles as a blob. **M [save]**
- **D2 ✔ `GoalData.CovetedArtifactId` is not saved**, so covet goals silently complete after load.
  **S [save]**
- **D3 "First of its kind" is wrong**: the seen set isn't persisted, and within a 20-tick write batch
  every event of a new type is flagged first (`PhaseRunner.cs:207,246`). **S [output]**
- **D4 Annual tick can run twice after load**: `_lastAnnualTickYear` isn't saved. **S [save]**
- **D5 ✔ `world.db` isn't matched to the save.** Resume keeps post-save rows; "New World" from the
  startup prompt never resets the database, so the new world's events append to the old history
  (`Game1.cs:505,995`). Truncate after the saved tick on load, reset on new world, flush before save.
  **S–M**
- **D6 Saving is duplicated and not atomic**: `SimLoop.TriggerSave` reimplements
  `WorldStateSaver.Save`, overwrites `state.bin` in place, and `FormatVersion` is never checked.
  Write to a temp file and move. **S**
- **D7 UI and sim share one SQLite connection across threads** (`EventStore.cs:431`); history caches
  are never invalidated. Give queries their own read-only connection. **M**
- **D8 Snapshot shares live sim collections** (`SnapshotBuilder.cs:53,257`). Copy them. **S**
- **D9 Artifact IDs come from a process-wide static counter** that isn't restored correctly on load;
  diverges from an uninterrupted run and can overwrite artifacts. Use a saved
  `WorldState.NextArtifactId`. **S [output] [save]**
- **D10 Config defaults drift**: 48 C# defaults differ from the TOML, a missing file silently falls
  back to defaults, and 137 tests use `SimConfig.Default()` (a different sim from the shipped one).
  Headless `--set` typos only warn. Fail loudly and add a parity test. **M**

## Bugs — sim behaviour (`WorldEngine.Sim`)

- **S1 ✔ FoundCity and Alliance goals never complete** (`CivTracker.cs:218,290` set `Progress = 1`
  but not `IsComplete`). Successful founders keep counting against the 2-delegate expansion cap and
  keep a wellbeing bonus forever. **S [output]**
- **S2 ✔ Promoting a minor character mourns a living person.** `PromoteToTier1`
  (`Tier2BehaviorPhase.cs:941`) marks the old record dead; the grief sweep treats it as a death, so a
  newlywed can grieve their spouse. Artifacts and guild membership stay on the old id. **M [output]**
- **S3 ✔ Beast kills and lost expeditions get no mourners**: `KillCharacter` is called before the
  death-list check (`CharacterBehaviorPhase.cs:90,1838`, `:1450`). Have `KillCharacter` record the
  death. **S [output]**
- **S4 `LandExpedition` has no utility weights** in the TOML or `PersonalityFit`. **S [output]**
- **S5 Goal priority decays every tick** instead of scaling a base value (`GoalManager.cs:384`).
  Current tuning may depend on it. **S [output]**
- **S6 Smaller**: unknown goal/action names in TOML affinity tables are silently ignored; one
  `GoalFormed` site uses a different payload shape (`CivTracker.Diplomacy.cs:274`); death cause is a
  free string matched with `Contains`. **S**

---

## Maintainability (before expanding the sim further)

- **M1 Save coverage tests**: (a) save→load→save is byte-identical; (b) N ticks + save/load + M ticks
  equals N+M ticks. Today the round-trip test only compares counts. **M**
- **M2 No silent command drops**: `default: throw` in `CivTracker.Resolve`,
  `CharacterBehaviorPhase.ResolveCommand` and `SimLoop.ApplyCommand`, or a test that every
  `ICommand` type has a handler. This would have caught U1. **S**
- **M3 One table per event type** (verb, impact, domain). Today 42 types silently get impact None, and
  several files hardcode integer type IDs. Fold in the three UI event-type switches. **M**
- **M4 Data-driven goals and actions**: parse by enum name, size arrays from the enums, fail on
  unknown names, and derive the spotlight bias from the affinity table. Adding a goal currently
  touches up to eight places. **M**
- **M5 One "travel to tile" goal handler** replacing the three copies (voyage, pilgrimage,
  expedition), plus a `GoalData.FoundCity` factory. **M**
- **M6 Generated metrics schema** with `PRAGMA user_version` migrations; a new yearly metric
  currently needs five edits. **S–M**

## Simplification

- **C1 Split `Game1`** (1,082 lines): a per-world `SimSession` created on start and disposed on reset.
  **L**
- **C2 Panels use `PanelContext` / `CommandRegistry`** instead of Game1 callbacks; add the missing
  buttons for Save and New World while there. **M**
- **C3 Shared Tier1/Tier2 behaviour**: a shared character interface (23 type switches),
  `ArtifactRegistry.DisposeOnDeath`, `CharacterSpawner`, `SettlementStub.WithStoreDelta`
  (12 copies). **M**
- **C4 Split `CharacterBehaviorPhase`** (extract `ReligionSystem`, death handling) and separate
  `CivTracker` command resolvers from its yearly systems. **L**
- **C5 Delete dead UI code**: `WeIcon`, `Tooltip.Update`, `PanelFrameOptions.OnPin`,
  `EmptyStateSpec`/`Kind`, unused Settlement selection, six unused Presenter methods, `_mainUI`,
  `TimelineBar.ScrubYear`, the single-tab contextual machinery, leftover Myra `Window` dialogs.
- **C6 Delete dead sim code**: the empty `EmitCommands` methods, `ActionType.Establish`,
  `IHistoryGraphReadOnly`, unused `EventStore` queries, `TileData.RoadLevel`/`CivControl`, and
  `ResourceRegistry` in the DTO (once D1 is done).
- **C7 About 20 config keys are never read.** `max_settlements_per_civ` is the important one: its
  comment calls it a backstop, but nothing enforces it. Delete or implement; add a doc-check rule.
- **C8 Move remaining hardcoded sim constants into config** (`CivTracker.cs:224`,
  `UtilityScorer.cs:403,472,635`, `GoalManager.cs:33,117`, heroic forge values and others).
- **C9 Performance**: don't reallocate every tile's display data per snapshot
  (`SnapshotBuilder.cs:182`); don't parse JSON for every event's significance.
- **C10 Design question**: Tier1 characters emit and resolve one at a time, against the command
  pattern in CLAUDE.md. Changing it alters sim output substantially, so decide deliberately.

---

## User experience

- **X1** Confirm destructive actions; keep the old save until the new world exists; consider more
  than one save slot and a Load action. **S–M**
- **X2** Add a "World" menu (Save, New World, Settings, Help) with shortcuts shown. Save and New
  World are keyboard-only today. **M**
- **X3** Simplify the four "focus" concepts (selected, watched, spotlit, inspected tile): merge Watch
  and Profile into one Character panel, make God Mode target the selection, make Spotlight movement
  an explicit mode or right-click, and stop camera-follow once the user pans. **M–L**
- **X4** Remove raw ids, enum names and jargon (God Mode dropdowns, free-text "Ancestry ID", cause
  chain, Tile Inspector, civ history). **S each**
- **X5** Disable God Mode Confirm until there is a target; show whether the action worked. **S**
- **X6** Tooltips (there are none), highlight the active speed, Space resumes the previous speed. **S**
- **X7** Map legend for overlay colours and markers. **M**
- **X8** Timeline says "click to scrub to year" but does nothing: implement as a year filter or remove
  the text. **S**
- **X9** Hide settings that don't work (High Contrast, Reduce Motion, Theme, Density). **S**
- **X10** Make Help a read-only cheat sheet with re-openable Getting Started; rebind only in
  Settings. **S**
- **X11** Stacked panels can run off-screen with no scroll. **M**
- **X12** Ruler/ledger names should be links with "locate on map"; remove the disabled "Generate
  Narrative" button; put filters above the log. **S**

---

## Not covered

Runtime behaviour and visuals; economy, trade, war, border and secession internals; population,
resource, environmental (beyond tile writes), territory and knowledge phases; worldgen and local-scale
algorithms; `SimConfigValidator` and `Payloads.cs`; test quality outside save/load and
reproducibility.
