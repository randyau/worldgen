using System.Text.Json;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Organizations;
using WorldEngine.Sim.World;

namespace WorldEngine.Sim.Civilizations;

public static partial class CivTracker
{
    private const int SaltCivFloor = 760;

    /// <summary>Looks up the M12 Organization backing a Civilization, if one exists (see 12.0). Null for pre-M12 test fixtures that construct Civilization directly.</summary>
    private static Organization? GetOrg(WorldState world, Civilization civ) =>
        civ.OrgId.HasValue && world.Organizations.TryGetValue(civ.OrgId.Value, out var org) ? org : null;

    /// <summary>
    /// Forms a mutual alliance fact between two Organizations — independent of which characters
    /// currently hold the leader seats. Per M12 design decision 1, this is what makes an alliance
    /// survive a ruler's death instead of evaporating with their personal RelationshipEdge.
    /// </summary>
    private static void FormOrgAlliance(Organization a, Organization b)
    {
        a.Allies.Add(b.Id);
        b.Allies.Add(a.Id);
    }

    /// <summary>Breaks a mutual alliance fact between two Organizations. See FormOrgAlliance.</summary>
    private static void BreakOrgAlliance(Organization a, Organization b)
    {
        a.Allies.Remove(b.Id);
        b.Allies.Remove(a.Id);
    }

    /// <summary>
    /// Called once per year (Spring).
    /// 1. Dissolves alliances where trust has fallen below the floor.
    /// 2. Expires wars that have lasted beyond MaxWarDurationYears.
    /// 3. Prunes relationship edges where both characters are dead (keeps graph lean).
    /// </summary>
    public static void RunAnnualDiplomacy(WorldState world, List<PendingEvent> pending)
    {
        var cfg       = world.SimConfig.Character;
        var wCfg      = world.SimConfig.War;  // D5: war knobs live here now
        var toProcess = world.Relationships.AllEdges.ToList(); // snapshot before mutations

        foreach (var edge in toProcess)
        {
            bool aAlive = world.GetEntity(edge.From) is Tier1Character;
            bool bAlive = world.GetEntity(edge.To)   is Tier1Character;

            // 1. Prune stale edges where both chars are dead
            if (!aAlive && !bAlive)
            {
                world.Relationships.Remove(edge.From, edge.To);
                continue;
            }

            // 2. Alliance dissolution on trust decay
            if (edge.IsAlly && edge.Trust < cfg.AllianceTrustFloor)
            {
                world.Relationships.Upsert(edge with
                {
                    Flags = edge.Flags & ~RelationshipFlags.IsAlly
                });

                if (aAlive && bAlive &&
                    world.GetEntity(edge.From) is Tier1Character a &&
                    world.GetEntity(edge.To)   is Tier1Character b)
                    FireAllianceBroken(a, b, "trust_decay", world, pending);
            }

            // War expiry is handled at civ level below; no character-level war state here.
        }

        // 2b. Org-level alliance dissolution (M12 12.1) — see RunOrgAllianceDissolution.
        RunOrgAllianceDissolution(world, pending);

        // 3. Border tension: accumulate territorial pressure; declare war if threshold crossed
        RunBorderTension(world, pending);
        // 3b. Territory-adjacency tension: adjacent territory tiles build conflict pressure
        RunTerritoryBorderTension(world, pending);
        // 3c. Annual war campaigns: one abstract battle attempt per active war per year
        RunWarCampaigns(world, pending);

        // 4. Succession crisis: if no living ruler exists AND no succession occurred this year,
        //    flag distant settlements. (Normal succession is handled immediately in KillCharacter.)
        foreach (var civ in world.Civilizations.Values)
        {
            if (civ.IsCollapsed || civ.SuccessionCrisisEndYear != int.MinValue) continue;
            bool rulerAlive = world.GetEntity(civ.RulerId) is Tier1Character rc && rc.IsAlive;
            if (rulerAlive) continue;
            bool anyLivingMember = civ.Members.Any(m => world.GetEntity(m) is Tier1Character mc && mc.IsAlive);
            if (anyLivingMember) continue;

            civ.SuccessionCrisisEndYear = world.CurrentYear + cfg.SuccessionCrisisYears;
            pending.Add(new PendingEvent(EventType.SuccessionCrisis, civ.CapitalTile, null,
                JsonSerializer.Serialize(new SuccessionCrisisPayload(
                    civ.Id.Value, civ.Name, civ.SuccessionCrisisEndYear)),
                CivId: civ.Id.Value)
                .CausedByOrNatural(world.TopCause(civ.Id, CauseCategory.RulerDeath), CauseKind.Succession));
        }

        // 5. Civilisation floor: spawn new founders if active civ count falls below threshold
        RunCivFloorSpawns(world, pending, world.SimConfig);

        // 5b. City expansion decisions: rulers delegate FoundCity goals to ambitious members.
        RunCityExpansionDecisions(world, pending);

        // 5b2. Unrest + secession: distant/oversized-empire settlements accumulate unrest;
        //      settlements over the threshold may splinter into a new civilization (S2).
        RunUnrestAndSecession(world, pending);

        // 5c. Cultural trait evaluation: assign permanent traits when thresholds are crossed.
        EvaluateCulturalTraits(world, pending);

        // 5d. Emissary dispatch: rulers consider sending emissaries every DispatchCheckYears.
        if (world.CurrentYear % world.SimConfig.Emissary.DispatchCheckYears == 0)
            RunEmissaryDispatch(world, pending);

        // 5e. Emissary resolution: arrivals for this year are processed.
        RunEmissaryResolution(world, pending);

        // 6. Civ-level war resolution: expiry, surrender, and collapse
        var processed = new HashSet<(CivId, CivId)>();
        foreach (var civ in world.Civilizations.Values)
        {
            foreach (var (enemyCivId, yearDeclared) in civ.WarsAgainst.ToList())
            {
                var key = (Min(civ.Id, enemyCivId), Max(civ.Id, enemyCivId));
                if (!processed.Add(key)) continue;

                string? reason = null;

                // Truce by expiry — but if the defender's capital is critically damaged, the
                // attacker can force a conquest rather than accepting a mere truce.
                if (world.CurrentYear - yearDeclared >= wCfg.MaxWarDurationYears)
                {
                    bool conquestForced = false;
                    if (world.Civilizations.TryGetValue(enemyCivId, out var enemyCiv)
                        && world.Settlements.TryGetValue(enemyCiv.CapitalTile, out var capitalStub)
                        && capitalStub.Health <= wCfg.WarConquestHealthThreshold
                        && civ.RulerId.Value != 0)
                    {
                        var attacker = world.GetEntity(civ.RulerId) as Tier1Character;
                        if (attacker != null)
                        {
                            var siegeCmd = new RaidSettlement(attacker.Id, enemyCiv.CapitalTile);
                            world.Settlements[enemyCiv.CapitalTile] = capitalStub with { Health = 0 };
                            ResolveRaid(siegeCmd, world, pending);
                            conquestForced = true;
                        }
                    }
                    // D5: use typed WarOutcome constants; "conquest" replaces the previous null sentinel
                    reason = conquestForced ? WarOutcome.Conquest : WarOutcome.Truce;
                }

                if (reason == null)
                {
                    int popA = CivTotalPop(civ.Id, world);
                    int popB = CivTotalPop(enemyCivId, world);
                    if (popA < wCfg.WarSurrenderPopThreshold || popB < wCfg.WarSurrenderPopThreshold)
                        reason = WarOutcome.Surrender;
                }

                if (reason == null)
                {
                    bool aGone = civ.IsCollapsed;
                    bool bGone = world.Civilizations.TryGetValue(enemyCivId, out var ec) && ec.IsCollapsed;
                    if (aGone || bGone)
                        reason = WarOutcome.Destruction;
                }

                if (reason != null)
                    EndWarBetween(civ.Id, enemyCivId, reason, world, pending);
            }
        }
    }

    /// <summary>
    /// M12 12.1: annual org-level alliance dissolution, decoupled from ruler death. An alliance
    /// only dissolves when the *current* rulers of both sides both exist and their personal trust
    /// has decayed below the floor — a vacant/succeeding seat simply skips the check that year,
    /// so the alliance survives the succession instead of silently lapsing.
    /// </summary>
    private static void RunOrgAllianceDissolution(WorldState world, List<PendingEvent> pending)
    {
        var cfg = world.SimConfig.Character;

        foreach (var org in world.Organizations.Values)
        {
            foreach (var alliedOrgId in org.Allies.ToList())
            {
                if (org.Id.Value >= alliedOrgId.Value) continue; // process each pair once
                if (!world.Organizations.TryGetValue(alliedOrgId, out var alliedOrg)) continue;

                if (world.GetEntity(org.LeaderId) is not Tier1Character rulerA) continue;
                if (world.GetEntity(alliedOrg.LeaderId) is not Tier1Character rulerB) continue;

                var rel = world.Relationships.Get(rulerA.Id, rulerB.Id);
                if (rel == null || rel.Trust >= cfg.AllianceTrustFloor) continue;

                BreakOrgAlliance(org, alliedOrg);
                FireAllianceBroken(rulerA, rulerB, "trust_decay", world, pending);
            }
        }
    }

    // ─── City expansion decisions ─────────────────────────────────────────────

    /// <summary>
    /// Annual: rulers with room to grow delegate FoundCity goals to ambitious non-founder civ members.
    /// Only one delegation per civ per year; won't delegate if any member already has a FoundCity goal.
    /// </summary>
    private static void RunCityExpansionDecisions(WorldState world, List<PendingEvent> pending)
    {
        var cfg = world.SimConfig.Character;

        foreach (var civ in world.Civilizations.Values)
        {
            if (civ.IsCollapsed) continue;
            int totalCities = civ.SettlementCount + civ.ColonyCount;
            if (totalCities >= cfg.MaxCitiesPerCiv) continue;

            // Allow at most 2 concurrent delegates per civ — one active delegate often takes many
            // years to find a qualifying tile; a second increases throughput without flooding.
            int activeFoundCityDelegates = 0;
            foreach (var memberId in civ.Members)
            {
                if (world.GetEntity(memberId) is Tier1Character mc && mc.IsAlive
                    && mc.Goals.Any(g => g.Type == GoalType.FoundCity))
                    activeFoundCityDelegates++;
            }
            if (activeFoundCityDelegates >= 2) continue;

            // Pick the most ambitious non-ruler, non-founder living member.
            // This is the sole place the founding-cooldown formula is evaluated — delegation
            // only fires when the delegate can actually establish (avoids goal-prune cycles).
            Tier1Character? best = null;
            float bestAmbition = cfg.CityFoundingAmbitionThreshold;
            float effectiveCooldown = cfg.BaseFoundingCooldownYears
                                    / (1f + civ.TotalPopulation / (float)cfg.FoundingCooldownPopScale);
            int   cooldownYears     = Math.Max(cfg.MinFoundingCooldownYears, (int)effectiveCooldown);
            bool  isFoundingCooldown = world.CurrentYear - civ.LastSettlementFoundedYear < cooldownYears;
            if (isFoundingCooldown) continue;

            foreach (var memberId in civ.Members)
            {
                if (world.GetEntity(memberId) is not Tier1Character m || !m.IsAlive) continue;
                if (m.Id == civ.RulerId) continue;     // ruler doesn't self-delegate
                if (world.ActiveFounders.Contains(m.Id)) continue; // already a founder
                if (m.Goals.Any(g => g.Type == GoalType.FoundCity)) continue; // already has goal
                if (m.Personality.Ambition > bestAmbition)
                {
                    bestAmbition = m.Personality.Ambition;
                    best = m;
                }
            }

            if (best == null) continue;

            var delegatedGoal = GoalData.FoundCity(world.CurrentTick, bestAmbition * 0.9f, bestAmbition);
            best.Goals.Add(delegatedGoal);

            // Log as a GoalFormed event so it appears in the history graph
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                CharacterId = best.Id.Value,
                CharacterName = best.Identity.Name,
                GoalType = GoalType.FoundCity.ToString(),
                Priority = bestAmbition,
                Outcome = "delegated_by_ruler"
            });
            var delegated = new PendingEvent(EventType.GoalFormed, best.Location, null, payload,
                new[] { best.Id.Value },
                ActorId: best.Id.Value, ActorName: best.Identity.Name,
                CivId: civ.Id.Value).Natural().Anchored(world); // the ruler's own ambition, no event behind it
            delegatedGoal.FormedEventId = delegated.Id!.Value;
            pending.Add(delegated);
        }
    }

    // ─── Civilisation floor ───────────────────────────────────────────────────

    /// <summary>
    /// If active civs drop below the configured floor, probabilistically spawn new free-agent
    /// founders on unclaimed fertile land with an Expansion goal.
    /// </summary>
    private static void RunCivFloorSpawns(WorldState world, List<PendingEvent> pending, SimConfig cfg)
    {
        int activeCivs = 0;
        foreach (var c in world.Civilizations.Values)
            if (!c.IsCollapsed) activeCivs++;

        int deficit = cfg.Character.CivFloorCount - activeCivs;
        if (deficit <= 0) return;

        var charCfg = cfg.Character;
        for (int slot = 0; slot < deficit; slot++)
        {
            float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, slot, 0, SaltCivFloor);
            if (roll >= charCfg.CivFloorSpawnChance) continue;

            var tile = FindCivFloorSpawnTile(world, cfg);
            if (tile is null) continue;

            long seq     = DeterministicId.Seq(DeterministicIdSystem.CivFloorSpawn,
                world.CurrentYear * 997L + slot * 31L);
            var  biome   = (BiomeType)world.TileGrid.GetTile(tile.Value).BiomeType;
            var  founder = CharacterFactory.Spawn(tile.Value, biome, world.WorldSeed, seq, cfg, world.CurrentYear, startAsAdult: true);
            int  founderOrdinal = world.ClaimNameOrdinal(founder.Identity.Name);
            if (founderOrdinal > 0)
                founder.Identity = founder.Identity with { NameOrdinal = founderOrdinal };

            founder.Goals.Add(GoalData.FoundCity(world.CurrentTick, 1.0f));

            world.Entities.Add(founder);
            pending.Add(new PendingEvent(EventType.CharacterBorn, tile.Value, null,
                JsonSerializer.Serialize(new CharacterBornPayload(
                    founder.Id.Value, founder.Identity.Name, founder.Identity.Epithet,
                    founder.Personality.Ambition, founder.Personality.Aggression,
                    Source: "civ_floor", AncestryId: founder.Identity.AncestryId, Surname: founder.Identity.Surname)),
                new[] { founder.Id.Value },
                ActorId: founder.Id.Value, ActorName: founder.Identity.Name));
        }
    }

    private static TileCoord? FindCivFloorSpawnTile(WorldState world, SimConfig cfg)
    {
        int minFertility = cfg.Character.MinFertilityToSettle;
        int minDist      = cfg.Character.CivFloorMinDist;
        int minDistSq    = minDist * minDist;
        int w = world.TileGrid.TileWidth;
        int h = world.TileGrid.TileHeight;

        // S3: prefer sites within CivFloorPreferredMaxDist of an existing settlement so new
        // civs spawn at moderate spacing (they eventually meet neighbours instead of being
        // isolated forever). Falls back to any qualifying site when none are in range.
        int prefMax   = cfg.Character.CivFloorPreferredMaxDist;
        int prefMaxSq = prefMax * prefMax;

        var candidates = new List<(TileCoord Coord, float Weight)>();
        var fallback   = new List<(TileCoord Coord, float Weight)>();
        for (int y = 1; y < h - 1; y++)
        for (int x = 0; x < w; x++)
        {
            var coord = new TileCoord(x, y);
            if (!world.IsLand(coord)) continue;
            var tile = world.TileGrid.GetTile(coord);
            var biome = (BiomeType)tile.BiomeType;
            if (biome == BiomeType.HighMountain) continue;
            if (tile.Fertility < minFertility) continue;

            bool tooClose  = false;
            bool preferred = world.Settlements.Count == 0; // empty world: all sites equal
            foreach (var s in world.Settlements.Keys)
            {
                int dx = coord.X - s.X, dy = coord.Y - s.Y;
                int d2 = dx * dx + dy * dy;
                if (d2 < minDistSq) { tooClose = true; break; }
                if (d2 <= prefMaxSq) preferred = true;
            }
            if (tooClose) continue;

            // S3: biome-weighted spawn placement — harsh biomes get proportionally less likely
            float weight = cfg.Character.BiomeSpawnWeight(biome);
            if (weight <= 0f) continue;
            if (preferred) candidates.Add((coord, weight));
            else           fallback.Add((coord, weight));
        }

        var pool = candidates.Count > 0 ? candidates : fallback;
        if (pool.Count == 0) return null;

        // Weighted roulette selection, deterministic via WorldRng
        double totalWeight = 0;
        foreach (var (_, wt) in pool) totalWeight += wt;
        double pick = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, 0, 1, SaltCivFloor) * totalWeight;
        foreach (var (coord, wt) in pool)
        {
            pick -= wt;
            if (pick <= 0) return coord;
        }
        return pool[^1].Coord;
    }

    /// <summary>
    /// Ends a war between two civs, records a peace treaty on both sides, and fires the event.
    /// Safe to call regardless of which side initiated; handles asymmetric state gracefully.
    /// Transfers border territory from the loser to the winner proportional to battle advantage.
    /// </summary>
    internal static void EndWarBetween(
        CivId civA, CivId civB, string reason, WorldState world, List<PendingEvent> pending)
    {
        if (!world.Civilizations.TryGetValue(civA, out var ca)) return;
        if (!world.Civilizations.TryGetValue(civB, out var cb)) return;

        // Built first so the territory and reparations it leads to can cite it; added to the list last.
        int warCount = ca.WarHistory.GetValueOrDefault(civB, 0);
        long[]? warEndSecondary = cb.RulerId.Value != ca.RulerId.Value ? new[] { cb.RulerId.Value } : null;
        var warEnded = new PendingEvent(EventType.WarEnded, ca.CapitalTile, null,
            JsonSerializer.Serialize(new WarEndedPayload(
                civA.Value, ca.Name, civB.Value, cb.Name, reason, warCount)),
            new[] { ca.RulerId.Value }, warEndSecondary,
            CivId: civA.Value)
            .CausedBy(ca.WarDeclaredEvents.GetValueOrDefault(civB), CauseKind.Consequence)
            .Anchored(world);

        // Territory transfer based on battle wins accrued during the war
        int aWins = ca.WarBattleWins.GetValueOrDefault(civB, 0);
        int bWins = cb.WarBattleWins.GetValueOrDefault(civA, 0);
        int advantage = aWins - bWins;

        if (Math.Abs(advantage) >= 1)
        {
            var wCfg = world.SimConfig.War;
            (CivId winner, CivId loser) = advantage > 0 ? (civA, civB) : (civB, civA);
            int tilesToTransfer = Math.Min(Math.Abs(advantage) * wCfg.TilesPerBattleWin,
                                           wCfg.MaxTilesTransferredPerWar);
            world.PushCause(loser, CauseCategory.WarLoss, warEnded.Id!.Value);
            TransferBorderTiles(winner, loser, tilesToTransfer, world, pending, warEnded);

            // M14 14.4 (deep-review finding) — war reparations: a one-time Wealth transfer from
            // the loser's Treasury to the winner's, scaled by the same battle-win advantage just
            // used for territory. See CivTracker.ApplyWarReparations's doc comment for the
            // same-tick sequencing analysis relative to RunUnrestAndSecession/CheckTreasuryInsolvency.
            ApplyWarReparations(winner, loser, Math.Abs(advantage), world, pending, warEnded);
        }

        // Reset per-war battle win counters
        ca.WarBattleWins.Remove(civB);
        cb.WarBattleWins.Remove(civA);

        ca.WarsAgainst.Remove(civB);
        cb.WarsAgainst.Remove(civA);
        ca.WarDeclaredEvents.Remove(civB);
        cb.WarDeclaredEvents.Remove(civA);

        ca.PeaceTreaties[civB] = world.CurrentYear;
        cb.PeaceTreaties[civA] = world.CurrentYear;

        // Peace resolves territorial tension — reset so the clock restarts after the cooldown
        ca.BorderTension.Remove(civB);
        cb.BorderTension.Remove(civA);

        pending.Add(warEnded);
    }

    private static void FireAllianceBroken(
        Tier1Character a, Tier1Character b, string reason,
        WorldState world, List<PendingEvent> pending)
    {
        var payload = JsonSerializer.Serialize(new AllianceBrokenPayload(
            a.Id.Value, a.Identity.Name, b.Id.Value, b.Identity.Name, reason));
        pending.Add(new PendingEvent(EventType.AllianceBroken, a.Location, null, payload,
            new[] { a.Id.Value }, new[] { b.Id.Value },
            ActorId: a.Id.Value, ActorName: a.Identity.Name)
            .CausedByOrNatural(world.GetOrigin(OriginKind.Alliance, a.Id, b.Id), CauseKind.Consequence));
    }

    // ─── Border tension ───────────────────────────────────────────────────────

    /// <summary>
    /// Annual civ-level territorial pressure scan. Tension accrues when settlements of non-enemy
    /// civs are within WarProximityRadius. Crossing TensionWarThreshold triggers war if the
    /// ruler's Aggression meets the threshold.
    /// </summary>
    private static void RunBorderTension(WorldState world, List<PendingEvent> pending)
    {
        var cfg  = world.SimConfig.Character;
        var wCfg = world.SimConfig.War;  // D5: war knobs consolidated here
        int r    = wCfg.WarProximityRadius;

        var byCiv = new Dictionary<CivId, List<TileCoord>>();
        foreach (var (coord, stub) in world.Settlements)
        {
            if (!byCiv.TryGetValue(stub.CivId, out var list))
                byCiv[stub.CivId] = list = new();
            list.Add(coord);
        }

        var activeCivs = world.Civilizations.Values
            .Where(c => !c.IsCollapsed && byCiv.ContainsKey(c.Id))
            .ToList();

        for (int i = 0; i < activeCivs.Count; i++)
        for (int j = i + 1; j < activeCivs.Count; j++)
        {
            var a = activeCivs[i];
            var b = activeCivs[j];

            if (a.IsAtWarWith(b.Id)) continue;
            if (a.InPeaceCooldownWith(b.Id, world.CurrentYear, wCfg.PeaceCooldownYears, wCfg.WarExhaustionYearsPerWar)) continue;

            // Allied civs: decay tension and skip accrual — respect the alliance.
            // M12 12.1: this is now the org-to-org alliance fact, not the current rulers'
            // personal RelationshipEdge, so it survives either ruler dying mid-alliance.
            var orgA = GetOrg(world, a);
            var orgB = GetOrg(world, b);
            if (orgA != null && orgB != null && orgA.IsAllyOf(orgB.Id))
            {
                Decay(a.BorderTension, b.Id, wCfg.TensionDecayRate * 2f);
                Decay(b.BorderTension, a.Id, wCfg.TensionDecayRate * 2f);
                continue;
            }

            float proximity = 0f;
            foreach (var ca in byCiv[a.Id])
            foreach (var cb in byCiv[b.Id])
            {
                int dx = ca.X - cb.X, dy = ca.Y - cb.Y;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist <= r) proximity += 1f - dist / r;
            }

            if (proximity <= 0f)
            {
                Decay(a.BorderTension, b.Id, wCfg.TensionDecayRate);
                Decay(b.BorderTension, a.Id, wCfg.TensionDecayRate);
                continue;
            }

            float aggrA = (world.GetEntity(a.RulerId) as Tier1Character)?.Personality.Aggression ?? 0.5f;
            float aggrB = (world.GetEntity(b.RulerId) as Tier1Character)?.Personality.Aggression ?? 0.5f;

            // ── Opportunistic tension modifiers (D5) ────────────────────────────
            // Succession crisis: neighbors exploit a power vacuum — double tension accrual
            // against a civ in crisis.
            float crisisMult = 1f;
            if (b.SuccessionCrisisEndYear != int.MinValue && world.CurrentYear < b.SuccessionCrisisEndYear)
                crisisMult = wCfg.SuccessionCrisisWarTensionMult;

            // Weak-neighbor: target civ has infected/starving settlements → bonus tension from a
            float weakNeighborBonusA = ComputeWeakNeighborTension(b, world, wCfg);
            // Weak-neighbor: aggressor civ is resource-short → it becomes more aggressive
            float resourceShortBonusA = ComputeResourceShortageTension(a, world, wCfg);

            // M13 13.4: a strong cross-civ friendship dampens tension accrual — "cross-civ
            // friendship could dampen war tension" (roadmap proposal #4).
            float friendshipDampenA = FriendshipDampening(a, b, world, wCfg);

            a.BorderTension[b.Id] = a.BorderTension.GetValueOrDefault(b.Id, 0f)
                + (proximity * aggrA * wCfg.TensionAccrualPerPair * crisisMult
                    + weakNeighborBonusA + resourceShortBonusA) * friendshipDampenA;

            // Symmetric: A may also be in crisis; B accrues tension against A
            float crisisMultB     = 1f;
            if (a.SuccessionCrisisEndYear != int.MinValue && world.CurrentYear < a.SuccessionCrisisEndYear)
                crisisMultB = wCfg.SuccessionCrisisWarTensionMult;
            float weakNeighborBonusB   = ComputeWeakNeighborTension(a, world, wCfg);
            float resourceShortBonusB  = ComputeResourceShortageTension(b, world, wCfg);
            float friendshipDampenB    = FriendshipDampening(b, a, world, wCfg);
            b.BorderTension[a.Id] = b.BorderTension.GetValueOrDefault(a.Id, 0f)
                + (proximity * aggrB * wCfg.TensionAccrualPerPair * crisisMultB
                    + weakNeighborBonusB + resourceShortBonusB) * friendshipDampenB;
        }

        foreach (var civ in activeCivs)
        {
            if (civ.WarsAgainst.Count >= wCfg.MaxActiveWars) continue;
            float rulerAggr = (world.GetEntity(civ.RulerId) as Tier1Character)?.Personality.Aggression ?? 0f;
            if (rulerAggr < wCfg.WarAggressionThreshold) continue;

            foreach (var (enemyCivId, tension) in civ.BorderTension.ToList())
            {
                if (tension < wCfg.TensionWarThreshold) continue;
                if (civ.IsAtWarWith(enemyCivId)) continue;
                if (civ.InPeaceCooldownWith(enemyCivId, world.CurrentYear, wCfg.PeaceCooldownYears, wCfg.WarExhaustionYearsPerWar)) continue;
                if (!world.Civilizations.TryGetValue(enemyCivId, out var enemy) || enemy.IsCollapsed) continue;

                // Determine the opportunistic cause for the payload
                string cause = DetermineOpportunisticCause(civ, enemy, world, wCfg);
                StartWarBetween(civ, enemy, cause, world, pending);
                civ.BorderTension.Remove(enemyCivId);
                enemy.BorderTension.Remove(civ.Id);
                break;
            }
        }
    }

    /// <summary>
    /// Returns extra tension added against a "weak" neighbor — one with infected or
    /// starving settlements exceeding WeakNeighborSettlementFraction of their total.
    /// </summary>
    private static float ComputeWeakNeighborTension(Civilization target, WorldState world, WarConfig wCfg)
    {
        var targetSettlements = world.Settlements.Values
            .Where(s => s.CivId == target.Id)
            .ToList();
        if (targetSettlements.Count == 0) return 0f;

        int weakCount = targetSettlements.Count(s =>
            s.IsInfected || s.FoodPressureRatio < wCfg.WarWeakNeighborFoodThreshold);
        float fraction = (float)weakCount / targetSettlements.Count;
        return fraction >= wCfg.WeakNeighborSettlementFraction ? wCfg.WeakNeighborTensionBonus : 0f;
    }

    /// <summary>
    /// Returns extra tension generated by an aggressor civ that is itself in food shortage.
    /// Hungry civs push harder to acquire neighbors' resources.
    /// </summary>
    private static float ComputeResourceShortageTension(Civilization aggressor, WorldState world, WarConfig wCfg)
    {
        var aggressorSettlements = world.Settlements.Values
            .Where(s => s.CivId == aggressor.Id)
            .ToList();
        if (aggressorSettlements.Count == 0) return 0f;
        float meanFood = aggressorSettlements.Average(s => s.FoodPressureRatio);
        return meanFood < wCfg.ResourceShortageWarFoodThreshold ? wCfg.ResourceShortageTensionBonus : 0f;
    }

    /// <summary>
    /// M13 13.4: "cross-civ friendship could dampen war tension" (roadmap proposal #4) — scans
    /// civ <paramref name="from"/>'s non-ruler members for the strongest Trust edge to a living
    /// member of civ <paramref name="to"/>; no such friendship found returns 1 (no dampening).
    /// Same shape as UtilityScorer.KinDampening/DebtDampening/FearDampening, applied at civ scope
    /// (over an Organization's whole membership) instead of a single character's relationships.
    /// </summary>
    internal static float FriendshipDampening(Civilization from, Civilization to, WorldState world, WarConfig cfg)
    {
        var org = GetOrg(world, from);
        if (org == null) return 1f;

        float maxTrust = 0f;
        foreach (var memberId in org.Members.Keys)
        {
            foreach (var edge in world.GetRelationships(memberId))
            {
                if (edge.Trust < cfg.FriendshipTrustThreshold) continue;
                var otherId = edge.From == memberId ? edge.To : edge.From;
                if (world.GetEntity(otherId) is Tier1Character other && other.IsAlive && other.CivId == to.Id)
                    maxTrust = Math.Max(maxTrust, edge.Trust);
            }
        }
        if (maxTrust <= 0f) return 1f;
        return 1f - maxTrust * (1f - cfg.FriendshipWarDampenMin);
    }

    /// <summary>
    /// When tension crosses the war threshold, pick the most specific cause string
    /// for the WarDeclared payload. Opportunistic causes from D5 take priority over
    /// the generic "border_tension" if they were the dominant driver.
    /// </summary>
    private static string DetermineOpportunisticCause(
        Civilization aggressor, Civilization target, WorldState world, WarConfig wCfg)
    {
        // SuccessionCrisis: target civ is in power vacuum
        if (target.SuccessionCrisisEndYear != int.MinValue
            && world.CurrentYear < target.SuccessionCrisisEndYear)
            return WarCause.SuccessionCrisis;

        // WeakNeighbor: target has many infected/starving settlements
        var targetSettlements = world.Settlements.Values.Where(s => s.CivId == target.Id).ToList();
        if (targetSettlements.Count > 0)
        {
            int weakCount = targetSettlements.Count(s =>
                s.IsInfected || s.FoodPressureRatio < wCfg.WarWeakNeighborFoodThreshold);
            if ((float)weakCount / targetSettlements.Count >= wCfg.WeakNeighborSettlementFraction)
                return WarCause.WeakNeighbor;
        }

        // ResourceShortage: aggressor is hungry and needs land
        var aggressorSettlements = world.Settlements.Values.Where(s => s.CivId == aggressor.Id).ToList();
        if (aggressorSettlements.Count > 0
            && aggressorSettlements.Average(s => s.FoodPressureRatio) < wCfg.ResourceShortageWarFoodThreshold)
            return WarCause.ResourceShortage;

        return WarCause.BorderTension;
    }

    private static void Decay(Dictionary<CivId, float> tension, CivId key, float rate)
    {
        if (!tension.TryGetValue(key, out float t)) return;
        t *= (1f - rate);
        if (t < 0.01f) tension.Remove(key);
        else tension[key] = t;
    }

    // ─── Territory-adjacency border tension (M4.2) ────────────────────────────

    /// <summary>
    /// Scans every tile in the territory map and accrues border tension between civs whose
    /// territory tiles share an edge. Works independently of city-proximity tension.
    /// Only counts each pair once by requiring the lower-Id civ's tile to initiate.
    /// </summary>
    private static void RunTerritoryBorderTension(WorldState world, List<PendingEvent> pending)
    {
        float tensionRate = world.SimConfig.War.TerritoryTensionPerAdjacentPair;
        int w = world.TileGrid.TileWidth;
        int h = world.TileGrid.TileHeight;
        ReadOnlySpan<(int dx, int dy)> neighbors = [(1, 0), (0, 1), (-1, 0), (0, -1)];

        foreach (var (tile, cityTile) in world.TerritoryMap)
        {
            if (!world.Settlements.TryGetValue(cityTile, out var ownerStub)) continue;
            var ownerCivId = ownerStub.CivId;

            foreach (var (dx, dy) in neighbors)
            {
                int nx = ((tile.X + dx) % w + w) % w;
                int ny = tile.Y + dy;
                if (ny < 0 || ny >= h) continue;
                var nCoord = new TileCoord(nx, ny);

                if (!world.TerritoryMap.TryGetValue(nCoord, out var nCityTile)) continue;
                if (!world.Settlements.TryGetValue(nCityTile, out var nStub)) continue;
                var nCivId = nStub.CivId;

                if (nCivId == ownerCivId) continue;
                // Count each pair once: only process when this tile's civ has the lower Id
                if (ownerCivId.Value > nCivId.Value) continue;

                if (!world.Civilizations.TryGetValue(ownerCivId, out var civA)) continue;
                if (!world.Civilizations.TryGetValue(nCivId, out var civB)) continue;

                // Don't accrue tension if already at war — war is the outcome, not the cause
                if (civA.IsAtWarWith(nCivId)) continue;

                civA.BorderTension[nCivId] = civA.BorderTension.GetValueOrDefault(nCivId, 0f) + tensionRate;
                civB.BorderTension[ownerCivId] = civB.BorderTension.GetValueOrDefault(ownerCivId, 0f) + tensionRate;
            }
        }
        // War declaration from the accumulated tension is handled in the next call to RunBorderTension
    }

    /// <summary>
    /// Transfers up to <paramref name="count"/> border tiles from the loser's territory to the winner's.
    /// Picks tiles on the loser's border adjacent to the winner's territory, sorted by proximity
    /// to the loser's capital (closest tiles are most painful to lose — most strategically significant).
    /// Emits TerritoryLost for the loser and TerritoryExpanded for the winner.
    /// </summary>
    private static void TransferBorderTiles(
        CivId winnerCivId, CivId loserCivId, int count,
        WorldState world, List<PendingEvent> pending, PendingEvent warEnded)
    {
        if (!world.Civilizations.TryGetValue(winnerCivId, out var winner)) return;
        if (!world.Civilizations.TryGetValue(loserCivId, out var loser)) return;
        if (count <= 0) return;

        int w = world.TileGrid.TileWidth;
        int h = world.TileGrid.TileHeight;
        ReadOnlySpan<(int dx, int dy)> neighbors = [(1, 0), (0, 1), (-1, 0), (0, -1)];

        // Find loser's border tiles adjacent to winner's territory
        var candidates = new List<(TileCoord tile, TileCoord loserCity, float distToLoserCapital)>();
        foreach (var (tile, cityTile) in world.TerritoryMap)
        {
            if (!world.Settlements.TryGetValue(cityTile, out var stub)) continue;
            if (stub.CivId != loserCivId) continue;

            bool adjacentToWinner = false;
            foreach (var (dx, dy) in neighbors)
            {
                int nx = ((tile.X + dx) % w + w) % w;
                int ny = tile.Y + dy;
                if (ny < 0 || ny >= h) continue;
                var nc = new TileCoord(nx, ny);
                if (!world.TerritoryMap.TryGetValue(nc, out var nCity)) continue;
                if (!world.Settlements.TryGetValue(nCity, out var nStub)) continue;
                if (nStub.CivId == winnerCivId) { adjacentToWinner = true; break; }
            }
            if (!adjacentToWinner) continue;

            // Sort by distance to loser capital — closest = highest strategic value to lose
            int cdx = tile.X - loser.CapitalTile.X, cdy = tile.Y - loser.CapitalTile.Y;
            float dist = MathF.Sqrt(cdx * cdx + cdy * cdy);
            candidates.Add((tile, cityTile, dist));
        }

        if (candidates.Count == 0) return;

        // Sort ascending by distance to loser capital (closest first)
        candidates.Sort((a, b) => a.distToLoserCapital.CompareTo(b.distToLoserCapital));

        int toTransfer = Math.Min(count, candidates.Count);

        // Find nearest winner city (for assignment of transferred tiles)
        TileCoord winnerCity = winner.CapitalTile;
        float nearestWinnerDist = float.MaxValue;
        foreach (var cityTile in winner.CityTerritories.Keys)
        {
            int dx = cityTile.X - loser.CapitalTile.X, dy = cityTile.Y - loser.CapitalTile.Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < nearestWinnerDist) { nearestWinnerDist = d; winnerCity = cityTile; }
        }

        // Transfer each candidate tile
        var loserCityCountLost = new Dictionary<TileCoord, int>();
        for (int i = 0; i < toTransfer; i++)
        {
            var (tile, loserCity, _) = candidates[i];

            // Remove from loser
            if (loser.CityTerritories.TryGetValue(loserCity, out var loserTiles))
                loserTiles.Remove(tile);
            world.TerritoryMap.Remove(tile);

            // Add to winner
            if (!winner.CityTerritories.TryGetValue(winnerCity, out var winnerTiles))
                winner.CityTerritories[winnerCity] = winnerTiles = new HashSet<TileCoord>();
            winnerTiles.Add(tile);
            world.TerritoryMap[tile] = winnerCity;

            loserCityCountLost[loserCity] = loserCityCountLost.GetValueOrDefault(loserCity, 0) + 1;
        }

        // Emit TerritoryLost per affected loser city
        foreach (var (loserCity, lostCount) in loserCityCountLost)
        {
            int loserRemaining = loser.CityTerritories.TryGetValue(loserCity, out var rt) ? rt.Count : 0;
            var lostPayload = JsonSerializer.Serialize(new TerritoryLostPayload(
                loserCivId.Value, loser.Name, loserCity.X, loserCity.Y,
                lostCount, loserRemaining, "war_outcome"));
            pending.Add(new PendingEvent(EventType.TerritoryLost, loserCity, null, lostPayload,
                CivId: loserCivId.Value)
                .CausedBy(warEnded, CauseKind.Consequence));
        }

        // Emit TerritoryExpanded for winner
        int winnerTotal = winner.CityTerritories.TryGetValue(winnerCity, out var wt) ? wt.Count : 0;
        var gainPayload = JsonSerializer.Serialize(new TerritoryExpandedPayload(
            winnerCivId.Value, winner.Name, winnerCity.X, winnerCity.Y, toTransfer, winnerTotal));
        pending.Add(new PendingEvent(EventType.TerritoryExpanded, winnerCity, null, gainPayload,
            CivId: winnerCivId.Value)
            .CausedBy(warEnded, CauseKind.Consequence));
    }

    // ─── War helpers ──────────────────────────────────────────────────────────

    private static int CivTotalPop(CivId civId, WorldState world)
    {
        int total = 0;
        foreach (var s in world.Settlements.Values)
            if (s.CivId == civId) total += s.Population;
        return total;
    }

    private static CivId Min(CivId a, CivId b) => a.Value < b.Value ? a : b;
    private static CivId Max(CivId a, CivId b) => a.Value > b.Value ? a : b;

    // ─── Cultural trait evaluation ────────────────────────────────────────────

    /// <summary>
    /// Annual evaluation pass: assigns permanent cultural traits to civs that have crossed
    /// historical thresholds. Traits are never removed once assigned.
    /// Fires CivTraitAcquired events for new assignments.
    /// </summary>
    private static void EvaluateCulturalTraits(WorldState world, List<PendingEvent> pending)
    {
        var cfg = world.SimConfig.CulturalTraits;

        foreach (var (_, civ) in world.Civilizations)
        {
            if (civ.IsCollapsed) continue;
            int yearsElapsed = world.CurrentYear - civ.FoundedYear;
            if (yearsElapsed < 10) continue;  // not enough history to classify

            // Track near-collapse each year (TotalPopulation refreshed by PopulationDynamicsPhase)
            if (civ.TotalPopulation > 0 && civ.TotalPopulation < cfg.ResilientNearCollapsePopThreshold)
                civ.NearCollapseCount++;

            TryAssignTrait(civ, CulturalTrait.Militaristic, world, pending,
                MilitaristicQualifies(civ, yearsElapsed, cfg));

            TryAssignTrait(civ, CulturalTrait.Expansionist, world, pending,
                ExpansionistQualifies(civ, yearsElapsed, cfg));

            TryAssignTrait(civ, CulturalTrait.WarWeary, world, pending,
                WarWearyQualifies(civ, cfg));

            TryAssignTrait(civ, CulturalTrait.Resilient, world, pending,
                ResilientQualifies(civ, cfg));

            TryAssignTrait(civ, CulturalTrait.Scholarly, world, pending,
                civ.TotalScholarDiscoveries >= cfg.ScholarlyMinDiscoveries);

            TryAssignTrait(civ, CulturalTrait.UnstableThrone, world, pending,
                UnstableThroneQualifies(civ, yearsElapsed, cfg));
        }
    }

    private static void TryAssignTrait(
        Civilization civ, CulturalTrait trait,
        WorldState world, List<PendingEvent> pending,
        bool qualifies)
    {
        if (!qualifies) return;
        if (!civ.CulturalTraits.Add(trait)) return;  // already assigned — no duplicate event
        string traitName = trait.ToString();

        string reason = trait switch
        {
            CulturalTrait.Militaristic   => $"initiated {civ.TotalWarsInitiated} total wars",
            CulturalTrait.Expansionist   => $"founded {civ.TotalSettlementsFounded} settlements",
            CulturalTrait.WarWeary       => "repeatedly exhausted by wars against the same rival",
            CulturalTrait.Resilient      => $"survived {civ.NearCollapseCount} near-collapse episode(s)",
            CulturalTrait.Scholarly      => $"made {civ.TotalScholarDiscoveries} scholarly discoveries",
            CulturalTrait.UnstableThrone => $"had {civ.TotalSuccessions} successions in recent history",
            _                            => "threshold crossed"
        };

        var payload = JsonSerializer.Serialize(new CivTraitAcquiredPayload(
            (int)civ.Id.Value, civ.Name, traitName, reason));
        pending.Add(new PendingEvent(EventType.CivTraitAcquired, civ.CapitalTile, null, payload,
            CivId: civ.Id.Value));
    }

    private static bool MilitaristicQualifies(Civilization civ, int yearsElapsed, CulturalTraitsConfig cfg)
    {
        if (civ.TotalWarsInitiated < cfg.MilitaristicMinWars) return false;
        float decades = yearsElapsed / 10f;
        return decades > 0 && (civ.TotalWarsInitiated / decades) >= cfg.MilitaristicWarsPerDecade;
    }

    private static bool ExpansionistQualifies(Civilization civ, int yearsElapsed, CulturalTraitsConfig cfg)
    {
        if (yearsElapsed < cfg.ExpansionistSustainedYears) return false;
        float rate = civ.TotalSettlementsFounded / (yearsElapsed / 10f);
        return rate >= cfg.ExpansionistFoundingRate;
    }

    private static bool WarWearyQualifies(Civilization civ, CulturalTraitsConfig cfg)
    {
        foreach (var count in civ.WarHistory.Values)
            if (count >= cfg.WarWearyMinRepeatWars) return true;
        return false;
    }

    private static bool ResilientQualifies(Civilization civ, CulturalTraitsConfig cfg)
        => civ.NearCollapseCount >= cfg.ResilientMinNearCollapseCount;

    private static bool UnstableThroneQualifies(Civilization civ, int yearsElapsed, CulturalTraitsConfig cfg)
    {
        // DECISION: uses TotalSuccessions as proxy; a proper rolling window would require
        // per-succession year tracking which adds significant state. This approximation
        // checks if rate-over-lifetime exceeds the per-window threshold.
        if (yearsElapsed < cfg.UnstableThroneYears) return false;
        float windows = yearsElapsed / (float)cfg.UnstableThroneYears;
        return civ.TotalSuccessions / windows >= cfg.UnstableThroneMinSuccessions;
    }

    // ─── Civ knowledge system (M4.1) ─────────────────────────────────────────

    private const int SaltEmissaryResolution = 4103;

    /// <summary>
    /// Upserts a CivContact into the target civ's KnownCivs. If the contact already exists,
    /// upgrades BestSource if the new source is higher-fidelity, adds confidence (clamped to 1),
    /// and updates YearLastContact. If new, creates the contact.
    /// </summary>
    public static void SeedCivContact(
        CivId knowerCivId, CivId knownCivId,
        CivContactSource source, TileCoord capitalTile,
        float confidenceGain, WorldState world)
    {
        if (!world.Civilizations.TryGetValue(knowerCivId, out var knower)) return;

        if (knower.KnownCivs.TryGetValue(knownCivId, out var existing))
        {
            knower.KnownCivs[knownCivId] = existing with
            {
                YearLastContact = world.CurrentYear,
                BestSource      = (CivContactSource)Math.Max((int)existing.BestSource, (int)source),
                CapitalTile     = source >= existing.BestSource ? capitalTile : existing.CapitalTile,
                Confidence      = Math.Min(1f, existing.Confidence + confidenceGain)
            };
        }
        else
        {
            knower.KnownCivs[knownCivId] = new CivContact(
                KnownCivId:      knownCivId,
                YearFirstContact: world.CurrentYear,
                YearLastContact: world.CurrentYear,
                BestSource:      source,
                CapitalTile:     capitalTile,
                Confidence:      Math.Min(1f, confidenceGain));
        }
    }

    // ─── Emissary dispatch ────────────────────────────────────────────────────

    /// <summary>
    /// Annual emissary dispatch decision. Called from RunAnnualDiplomacy when
    /// CurrentYear % DispatchCheckYears == 0.
    ///
    /// For each non-collapsed civ that is under the active emissary cap, evaluates
    /// known civs with sufficient confidence and dispatches emissaries based on
    /// ruler personality and trust levels.
    /// </summary>
    internal static void RunEmissaryDispatch(WorldState world, List<PendingEvent> pending)
    {
        var cfg = world.SimConfig.Emissary;

        foreach (var civ in world.Civilizations.Values)
        {
            if (civ.IsCollapsed) continue;

            int totalActive = 0;
            foreach (var count in civ.ActiveEmissaryCountByTarget.Values) totalActive += count;
            if (totalActive >= cfg.MaxActiveEmissariesPerCiv) continue;

            var ruler = world.GetEntity(civ.RulerId) as Tier1Character;

            foreach (var (targetCivId, contact) in civ.KnownCivs)
            {
                if (contact.Confidence <= 0.1f) continue;
                if (!world.Civilizations.TryGetValue(targetCivId, out var targetCiv)) continue;
                if (targetCiv.IsCollapsed) continue;
                if (civ.IsAtWarWith(targetCivId)) continue;

                // Cap re-check (may have dispatched earlier in this loop)
                totalActive = 0;
                foreach (var count in civ.ActiveEmissaryCountByTarget.Values) totalActive += count;
                if (totalActive >= cfg.MaxActiveEmissariesPerCiv) break;

                // Already have an active emissary to this target
                if (civ.ActiveEmissaryCountByTarget.GetValueOrDefault(targetCivId, 0) > 0) continue;

                // Determine purpose
                float trust = 0f;
                if (ruler != null && world.GetEntity(targetCiv.RulerId) is Tier1Character targetRuler)
                    trust = world.Relationships.Get(civ.RulerId, targetRuler.Id)?.Trust ?? 0f;

                // M13 13.4: "a trusted confidant could become an emissary candidate" (roadmap
                // proposal #4) — a strong non-ruler cross-civ friendship credits toward the
                // ruler-trust figure, opening a back channel even when the rulers barely know
                // each other.
                trust = Math.Max(trust, ConfidantTrustCredit(civ, targetCivId, world, cfg));

                EmissaryPurpose? purpose = SelectEmissaryPurpose(ruler, trust, civ, targetCivId, cfg, world);
                if (purpose is null) continue;

                // Distance and survival chance
                int dx = civ.CapitalTile.X - contact.CapitalTile.X;
                int dy = civ.CapitalTile.Y - contact.CapitalTile.Y;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float survivalChance = Math.Clamp(
                    1f - dist * cfg.EmissaryDeathPerTile,
                    cfg.EmissaryMinSurvivalChance, 1f);
                int arrivalYear = world.CurrentYear + (int)MathF.Ceiling(dist / cfg.EmissaryTravelSpeedTilesPerYear);

                var emissary = new PendingEmissary(
                    FromCiv: civ.Id, ToCiv: targetCivId,
                    Purpose: purpose.Value,
                    DepartedYear: world.CurrentYear,
                    ArrivalYear: arrivalYear,
                    SurvivalChance: survivalChance);

                world.PendingEmissaries.Add(emissary);
                civ.ActiveEmissaryCountByTarget[targetCivId] =
                    civ.ActiveEmissaryCountByTarget.GetValueOrDefault(targetCivId, 0) + 1;

                // Fire EmissaryDispatched event for history log
                var payload = JsonSerializer.Serialize(new EmissaryDispatchedPayload(
                    civ.Id.Value, civ.Name, targetCivId.Value, targetCiv.Name,
                    purpose.Value.ToString(), arrivalYear, survivalChance));
                var dispatched = new PendingEvent(EventType.EmissaryDispatched, civ.CapitalTile,
                    null, payload, CivId: civ.Id.Value).Natural().Anchored(world); // the ruler's initiative
                world.SetOrigin(OriginKind.Emissary, new EntityId(civ.Id.Value), new EntityId(targetCivId.Value), dispatched.Id!.Value);
                pending.Add(dispatched);
            }
        }
    }

    private static EmissaryPurpose? SelectEmissaryPurpose(
        Tier1Character? ruler, float trust, Civilization civ,
        CivId targetCivId, EmissaryConfig cfg, WorldState world)
    {
        // DECISION: Cunning is proxied from Rationality + (1 - Honesty) since Tier1 has no
        // explicit Cunning trait. Piety comes from Skills.Piety (a skill, not personality).
        float cunning = ruler != null
            ? (ruler.Personality.Rationality + (1f - ruler.Personality.Honesty)) * 0.5f
            : 0.3f;
        float piety = ruler?.Skills.Piety ?? 0f;

        if (trust < cfg.SpyDispatchMaxTrust && cunning > 0.5f)
            return EmissaryPurpose.Spy;
        // Diplomacy is checked before Trade: it's the higher-trust, more exclusive purpose
        // (feeds alliance formation). DiplomacyDispatchMinTrust must stay meaningfully above
        // TradeDispatchMinTrust or Trade's broad catch-all range swallows it entirely and
        // Diplomacy emissaries — and the alliances they lead to — can never be dispatched.
        if (trust >= cfg.DiplomacyDispatchMinTrust && !civ.IsAtWarWith(targetCivId))
            return EmissaryPurpose.Diplomacy;
        if (trust >= cfg.TradeDispatchMinTrust)
            return EmissaryPurpose.Trade;
        if (piety > 0.6f)
            return EmissaryPurpose.Religious;
        return null;
    }

    /// <summary>
    /// M13 13.4: scans <paramref name="civ"/>'s non-ruler members for the strongest Trust edge to
    /// a living member of <paramref name="targetCivId"/>'s civ, and returns that Trust scaled by
    /// <see cref="EmissaryConfig.ConfidantTrustCredit"/> — deliberately worth less than the same
    /// Trust held directly by the ruler. Same scan shape as CivTracker.Diplomacy's
    /// FriendshipDampening, reused here to feed SelectEmissaryPurpose instead of tension accrual.
    /// </summary>
    internal static float ConfidantTrustCredit(Civilization civ, CivId targetCivId, WorldState world, EmissaryConfig cfg)
    {
        var org = GetOrg(world, civ);
        if (org == null) return 0f;

        float maxTrust = 0f;
        foreach (var memberId in org.Members.Keys)
        {
            if (memberId == civ.RulerId) continue;
            foreach (var edge in world.GetRelationships(memberId))
            {
                if (edge.Trust <= 0f) continue;
                var otherId = edge.From == memberId ? edge.To : edge.From;
                if (world.GetEntity(otherId) is Tier1Character other && other.IsAlive && other.CivId == targetCivId)
                    maxTrust = Math.Max(maxTrust, edge.Trust);
            }
        }
        return maxTrust * cfg.ConfidantTrustCredit;
    }

    // ─── Emissary resolution ──────────────────────────────────────────────────

    /// <summary>
    /// Resolves all emissaries whose ArrivalYear == CurrentYear.
    /// Applies mortality roll, then purpose-specific outcomes.
    /// </summary>
    internal static void RunEmissaryResolution(WorldState world, List<PendingEvent> pending)
    {
        var cfg      = world.SimConfig.Emissary;
        var arrivals = world.PendingEmissaries
            .Where(e => e.ArrivalYear == world.CurrentYear)
            .ToList();

        foreach (var emissary in arrivals)
        {
            world.PendingEmissaries.Remove(emissary);

            if (!world.Civilizations.TryGetValue(emissary.FromCiv, out var fromCiv)) continue;
            if (!world.Civilizations.TryGetValue(emissary.ToCiv,   out var toCiv))   continue;

            // Decrement active count
            if (fromCiv.ActiveEmissaryCountByTarget.TryGetValue(emissary.ToCiv, out int cur) && cur > 0)
                fromCiv.ActiveEmissaryCountByTarget[emissary.ToCiv] = cur - 1;

            // Mark emissary dispatch-refreshed so proximity decay doesn't erase the contact this tick
            // (the emissary itself is knowledge; the seed below handles the confidence bump)

            // Mortality roll
            float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear,
                emissary.FromCiv.Value, emissary.ToCiv.Value, SaltEmissaryResolution);

            if (roll > emissary.SurvivalChance)
            {
                var lostPayload = JsonSerializer.Serialize(new EmissaryLostPayload(
                    emissary.FromCiv.Value, fromCiv.Name,
                    emissary.ToCiv.Value,   toCiv.Name,
                    emissary.Purpose.ToString()));
                pending.Add(new PendingEvent(EventType.EmissaryLost, fromCiv.CapitalTile,
                    null, lostPayload, CivId: emissary.FromCiv.Value)
                    .CausedByOrNatural(world.GetOrigin(OriginKind.Emissary,
                        new EntityId(emissary.FromCiv.Value), new EntityId(emissary.ToCiv.Value)), CauseKind.Consequence));
                continue;
            }

            // Successful arrival — upgrade contact to EmissaryExchange
            SeedCivContact(emissary.FromCiv, emissary.ToCiv,
                CivContactSource.EmissaryExchange, toCiv.CapitalTile, 1f, world);

            ResolveEmissaryArrival(emissary, fromCiv, toCiv, world, pending, cfg);
        }
    }

    private static void ResolveEmissaryArrival(
        PendingEmissary emissary,
        Civilization fromCiv, Civilization toCiv,
        WorldState world, List<PendingEvent> pending,
        EmissaryConfig cfg)
    {
        switch (emissary.Purpose)
        {
            case EmissaryPurpose.Trade:
                ResolveTrade(emissary, fromCiv, toCiv, world, pending, cfg);
                break;
            case EmissaryPurpose.Diplomacy:
                ResolveDiplomacy(emissary, fromCiv, toCiv, world, pending, cfg);
                break;
            case EmissaryPurpose.Spy:
                ResolveSpy(emissary, fromCiv, toCiv, world, pending, cfg);
                break;
            case EmissaryPurpose.Religious:
                ResolveReligious(emissary, fromCiv, toCiv, world, pending, cfg);
                break;
        }
    }

    private static void ResolveTrade(
        PendingEmissary emissary, Civilization fromCiv, Civilization toCiv,
        WorldState world, List<PendingEvent> pending, EmissaryConfig cfg)
    {
        // Both civs need minimum population to meaningfully trade
        if (fromCiv.TotalPopulation < cfg.TradeMinPopForGoods ||
            toCiv.TotalPopulation   < cfg.TradeMinPopForGoods)
            return;

        // Fire MerchantTradeCompleted (reuses existing event type)
        var tradePayload = JsonSerializer.Serialize(new MerchantTradePayload(
            fromCiv.RulerId.Value, fromCiv.Name, "diplomacy_goods",
            toCiv.CapitalTile.X, toCiv.CapitalTile.Y));
        pending.Add(new PendingEvent(EventType.MerchantTradeCompleted, fromCiv.CapitalTile,
            null, tradePayload, CivId: fromCiv.Id.Value));

        // Trust bump between rulers
        if (world.GetEntity(fromCiv.RulerId) is Tier1Character fromRuler &&
            world.GetEntity(toCiv.RulerId)   is Tier1Character toRuler)
        {
            var rel = world.Relationships.GetOrCreate(fromRuler.Id, toRuler.Id);
            world.Relationships.Upsert(rel with
            {
                Trust = Math.Clamp(rel.Trust + cfg.TradeTrustGain, -1f, 1f)
            });
        }
    }

    private static void ResolveDiplomacy(
        PendingEmissary emissary, Civilization fromCiv, Civilization toCiv,
        WorldState world, List<PendingEvent> pending, EmissaryConfig cfg)
    {
        if (world.GetEntity(fromCiv.RulerId) is not Tier1Character fromRuler) return;
        if (world.GetEntity(toCiv.RulerId)   is not Tier1Character toRuler)   return;

        var rel = world.Relationships.GetOrCreate(fromRuler.Id, toRuler.Id);
        float newTrust = Math.Clamp(rel.Trust + cfg.TradeTrustGain * 2f, -1f, 1f);
        world.Relationships.Upsert(rel with { Trust = newTrust });

        // Check if trust now crosses alliance threshold
        if (newTrust >= cfg.DiplomacyAllianceMinTrust && !rel.IsAlly)
        {
            world.Relationships.Upsert(world.Relationships.GetOrCreate(fromRuler.Id, toRuler.Id) with
            {
                Flags = rel.Flags | RelationshipFlags.IsAlly
            });

            // Org-level alliance fact (M12 12.1) — the ruler's trust is the trigger, but the
            // resulting alliance is recorded against the civs, not the ruler pair, so it survives
            // succession. See FormOrgAlliance.
            var fromOrg = GetOrg(world, fromCiv);
            var toOrg   = GetOrg(world, toCiv);
            if (fromOrg != null && toOrg != null) FormOrgAlliance(fromOrg, toOrg);

            var alliancePayload = JsonSerializer.Serialize(new AllianceFormedPayload(
                fromRuler.Id.Value, fromRuler.Identity.Name,
                toRuler.Id.Value,   toRuler.Identity.Name,
                fromCiv.Id.Value, toCiv.Id.Value));
            var allied = new PendingEvent(EventType.AllianceFormed, fromCiv.CapitalTile,
                null, alliancePayload, new[] { fromRuler.Id.Value }, new[] { toRuler.Id.Value },
                ActorId: fromRuler.Id.Value, ActorName: fromRuler.Identity.Name,
                CivId: fromCiv.Id.Value).Natural().Anchored(world); // trust built up over many exchanges
            world.SetOrigin(OriginKind.Alliance, fromRuler.Id, toRuler.Id, allied.Id!.Value);
            pending.Add(allied);
        }
    }

    private static void ResolveSpy(
        PendingEmissary emissary, Civilization fromCiv, Civilization toCiv,
        WorldState world, List<PendingEvent> pending, EmissaryConfig cfg)
    {
        // Spy emissaries upgrade confidence significantly; no visible event to target civ
        if (fromCiv.KnownCivs.TryGetValue(toCiv.Id, out var contact))
        {
            fromCiv.KnownCivs[toCiv.Id] = contact with
            {
                Confidence  = Math.Min(1f, contact.Confidence + cfg.SpyConfidenceBoost),
                BestSource  = (CivContactSource)Math.Max((int)contact.BestSource,
                                                          (int)CivContactSource.EmissaryExchange)
            };
        }

        // Fire CivIntelGathered for the history log (silent to target)
        float finalConfidence = fromCiv.KnownCivs.TryGetValue(toCiv.Id, out var updated)
            ? updated.Confidence : cfg.SpyConfidenceBoost;

        var intelPayload = JsonSerializer.Serialize(new CivIntelGatheredPayload(
            fromCiv.Id.Value, fromCiv.Name, toCiv.Id.Value, toCiv.Name, finalConfidence));
        pending.Add(new PendingEvent(EventType.CivIntelGathered, fromCiv.CapitalTile,
            null, intelPayload, CivId: fromCiv.Id.Value));
    }

    private static void ResolveReligious(
        PendingEmissary emissary, Civilization fromCiv, Civilization toCiv,
        WorldState world, List<PendingEvent> pending, EmissaryConfig cfg)
    {
        int affected = 0;

        // Boost Spiritual need for all target-civ living characters — seeds religion founding
        foreach (var memberId in toCiv.Members)
        {
            if (world.GetEntity(memberId) is not Tier1Character member || !member.IsAlive) continue;
            member.Needs = member.Needs with
            {
                Spiritual = Math.Min(1f, member.Needs.Spiritual + cfg.ReligiousSpreadAweBoost)
            };
            affected++;
        }

        var payload = JsonSerializer.Serialize(new ReligiousEmissaryArrivedPayload(
            fromCiv.Id.Value, fromCiv.Name, toCiv.Id.Value, toCiv.Name, affected));
        pending.Add(new PendingEvent(EventType.ReligiousEmissaryArrived, toCiv.CapitalTile,
            null, payload, CivId: toCiv.Id.Value).Natural()); // a faith spreading by its own momentum
    }
}
