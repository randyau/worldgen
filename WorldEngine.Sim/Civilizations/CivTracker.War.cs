using System.Text.Json;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities;
using WorldEngine.Sim.Entities.Artifacts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.World;
using S = WorldEngine.Sim.Simulation.SimRngSalts;

namespace WorldEngine.Sim.Civilizations;

public static partial class CivTracker
{
    private const int SaltRaidDamage  = 700;
    private const int SaltWarCampaign = 4200;

    private static void ResolveWar(DeclareWar cmd, WorldState world, List<PendingEvent> pending)
    {
        if (world.GetEntity(cmd.CharacterId) is not Tier1Character c) return;
        if (!c.CivId.IsValid) return;
        var declCiv = world.GetCivilization(c.CivId);
        var targCiv = world.GetCivilization(cmd.TargetCivId);
        if (declCiv == null || targCiv == null || declCiv.IsCollapsed || targCiv.IsCollapsed) return;
        CheckOathBreaking(c, targCiv.Id, world, pending);
        StartWarBetween(declCiv, targCiv, WarCause.CharacterEncounter, world, pending);
    }

    /// <summary>
    /// M13 13.5 — Oath-breaking: the debtor half of DebtDampening's War/Raid check (which only
    /// biases the utility score, not a hard block) sometimes wars/raids anyway despite an
    /// outstanding debt. When that happens the debt is violated rather than quietly persisting:
    /// it's wiped to 0 and the specific edge takes a heavy Trust penalty, distinct from any
    /// general war-time ruler-pair trust hit. Roadmap proposal #5.
    ///
    /// 2026-08-03: originally required the war/raid TARGET to be specifically the creditor's own
    /// civ ("you attacked the very people you owe"). Calibration found this a triple coincidence
    /// too narrow to ever fire: a Tier1-Tier1 debt edge is already rare (creditor can only be
    /// Tier1 — GrantAid's granter is always Tier1, so a Tier1 becomes a debtor only via another
    /// Tier1's aid), and it also needed the debtor to specifically war *that* creditor's civ,
    /// not just any civ, in the same narrow window before the debt got forgiven. Loosened to: any
    /// war/raid declared while ANY debt to ANY (living, still-owed) Tier1 creditor is outstanding
    /// breaks that specific debt — "went to war while owing an obligation, wherever it was aimed"
    /// is still a defensible reading of Oath-breaking, and removes the "against this exact civ"
    /// coincidence rather than the underlying rarity of Tier1-Tier1 debt itself.
    /// </summary>
    private static void CheckOathBreaking(Tier1Character actor, CivId warTargetCivId, WorldState world, List<PendingEvent> pending)
    {
        foreach (var edge in world.Relationships.GetAll(actor.Id).ToList())
        {
            if (edge.DebtorId != actor.Id) continue;
            var creditorId = edge.CreditorId!.Value;
            if (world.GetEntity(creditorId) is not Tier1Character creditor || !creditor.IsAlive) continue;

            var cfg = world.SimConfig.Debt;
            float broken = Math.Abs(edge.Debt);
            world.Relationships.Upsert(edge with
            {
                Debt  = 0f,
                Trust = Math.Max(-1f, edge.Trust - cfg.OathBreakTrustPenalty)
            });

            var payload = JsonSerializer.Serialize(new OathBrokenPayload(
                actor.Id.Value, actor.Identity.Name, creditor.Id.Value, creditor.Identity.Name,
                actor.CivId.IsValid ? actor.CivId.Value : 0, warTargetCivId.Value, broken));
            pending.Add(new PendingEvent(EventType.OathBroken, actor.Location, null, payload,
                new[] { actor.Id.Value }, new[] { creditor.Id.Value },
                ActorId: actor.Id.Value, ActorName: actor.Identity.Name)
                .CausedBy(world.GetOrigin(OriginKind.Debt, actor.Id, creditor.Id), CauseKind.Obligation));
        }
    }

    /// <summary>
    /// Records war on both sides, applies trust damage between rulers, and fires WarDeclared.
    /// Called from both character-command resolution and the annual border-tension check, so
    /// the logic lives here rather than being duplicated in ResolveWar.
    /// </summary>
    internal static void StartWarBetween(
        Civilization declCiv, Civilization targCiv, string cause,
        WorldState world, List<PendingEvent> pending)
    {
        var wCfg = world.SimConfig.War;  // D5: war knobs consolidated in WarConfig
        if (declCiv.IsAtWarWith(targCiv.Id)) return;
        if (declCiv.InPeaceCooldownWith(targCiv.Id, world.CurrentYear, wCfg.PeaceCooldownYears, wCfg.WarExhaustionYearsPerWar)) return;

        // Ramp war probability with population — no cliff at the floor
        int declPop = world.Settlements.Values.Where(s => s.CivId == declCiv.Id).Sum(s => s.Population);
        int targPop = world.Settlements.Values.Where(s => s.CivId == targCiv.Id).Sum(s => s.Population);
        int bottleneckPop = Math.Min(declPop, targPop);
        float warPopFactor = Math.Clamp(
            (bottleneckPop - wCfg.WarMinCivPop) / (float)wCfg.WarPopRampRange, 0f, 1f);
        if (warPopFactor <= 0f) return;
        if (warPopFactor < 1f)
        {
            float warRoll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear,
                declCiv.CapitalTile.X, declCiv.CapitalTile.Y, 4201);
            if (warRoll >= warPopFactor) return;
        }

        declCiv.WarsAgainst[targCiv.Id] = world.CurrentYear;
        targCiv.WarsAgainst[declCiv.Id] = world.CurrentYear;

        // Track war count for exhaustion scaling and cultural trait counters
        declCiv.WarHistory[targCiv.Id] = declCiv.WarHistory.GetValueOrDefault(targCiv.Id, 0) + 1;
        targCiv.WarHistory[declCiv.Id] = targCiv.WarHistory.GetValueOrDefault(declCiv.Id, 0) + 1;
        declCiv.TotalWarsInitiated++;  // declarer's total war count (for Militaristic trait)

        // Trust hit between current rulers even if they've never met — reputation travels
        var declRuler = world.GetEntity(declCiv.RulerId) as Tier1Character;
        var targRuler = world.GetEntity(targCiv.RulerId) as Tier1Character;
        if (declRuler != null && targRuler != null)
        {
            var rel = world.Relationships.GetOrCreate(declRuler.Id, targRuler.Id);
            bool wasAllied = rel.IsAlly;
            world.Relationships.Upsert(rel with
            {
                Trust = Math.Min(rel.Trust - 0.3f, -0.3f),
                Flags = (rel.Flags & ~RelationshipFlags.IsAlly) | RelationshipFlags.IsRival,
            });
            if (wasAllied) FireAllianceBroken(declRuler, targRuler, "war_declared", world, pending);
        }

        // Org-level alliance fact (M12 12.1) — war and alliance can't coexist regardless of
        // whether the current rulers happen to have a personal RelationshipEdge yet.
        var declOrg = GetOrg(world, declCiv);
        var targOrg = GetOrg(world, targCiv);
        if (declOrg != null && targOrg != null && declOrg.IsAllyOf(targOrg.Id))
            BreakOrgAlliance(declOrg, targOrg);

        int warNumber = declCiv.WarHistory.GetValueOrDefault(targCiv.Id, 1);
        string causeDescription = cause switch
        {
            WarCause.CharacterEncounter => "a hostile encounter between their rulers",
            WarCause.BorderTension      => $"years of territorial friction ({warNumber} total war{(warNumber > 1 ? "s" : "")} between these civs)",
            WarCause.SuccessionCrisis   => $"exploiting a succession crisis in {targCiv.Name}",
            WarCause.WeakNeighbor       => $"opportunistic attack on disease- or famine-weakened {targCiv.Name}",
            WarCause.ResourceShortage   => $"desperation raid to secure food and land for {declCiv.Name}",
            _                           => cause
        };
        var eventTile = declRuler?.Location ?? declCiv.CapitalTile;
        string[]? declarerTraits = declCiv.CulturalTraits.Count > 0
            ? declCiv.CulturalTraits.Select(t => t.ToString()).ToArray()
            : null;
        var payload = JsonSerializer.Serialize(new WarDeclaredPayload(
            declCiv.RulerId.Value, declRuler?.Identity.Name ?? declCiv.Name,
            declCiv.Id.Value, declCiv.Name,
            targCiv.Id.Value, targCiv.Name,
            cause, causeDescription, warNumber,
            DeclarerTraits: declarerTraits));
        var warEntityIds = new[] { declCiv.RulerId.Value };
        var warSecondaryIds = targRuler != null ? new[] { targCiv.RulerId.Value } : null;
        var warEvent = new PendingEvent(EventType.WarDeclared, eventTile, null, payload,
            warEntityIds, warSecondaryIds,
            ActorId: declCiv.RulerId.Value, ActorName: declRuler?.Identity.Name ?? declCiv.Name,
            CivId: declCiv.Id.Value);
        // Diffuse causes come from the ledger: what has been hurting the target (an opening) or the declarer (pressure).
        warEvent = cause switch
        {
            WarCause.SuccessionCrisis => warEvent.CausedByOrNatural(
                world.TopCause(targCiv.Id, CauseCategory.RulerDeath), CauseKind.Opportunity),
            WarCause.WeakNeighbor => warEvent.CausedByOrNatural(
                world.TopCause(targCiv.Id, CauseCategory.Plague, CauseCategory.Famine), CauseKind.Opportunity),
            WarCause.ResourceShortage => warEvent.CausedByOrNatural(
                world.TopCause(declCiv.Id, CauseCategory.Famine), CauseKind.Desperation),
            WarCause.BorderTension => warEvent.CausedByOrNatural(
                world.TopCause(declCiv.Id, CauseCategory.WarLoss), CauseKind.Retaliation),
            _ => warEvent.Natural(), // a chance meeting of rulers
        };
        warEvent = warEvent.Anchored(world);
        pending.Add(warEvent);
        declCiv.WarDeclaredEvents[targCiv.Id] = warEvent.Id!.Value;
        targCiv.WarDeclaredEvents[declCiv.Id] = warEvent.Id!.Value;

        // Defensive coalition seeding: neighbors of the target that share a common enemy
        // get a trust boost, making future alliances easier — small civs rally against aggressors.
        SeedDefensiveCoalition(declCiv, targCiv, world);
    }

    private static void SeedDefensiveCoalition(
        Civilization aggressor, Civilization target, WorldState world)
    {
        if (world.GetEntity(target.RulerId) is not Tier1Character targetRuler) return;

        int r = world.SimConfig.War.WarProximityRadius;
        float bonus = world.SimConfig.War.CoalitionTrustBonus;

        // Pre-collect target tile set for proximity check.
        var targetTiles = world.Settlements
            .Where(kv => kv.Value.CivId == target.Id)
            .Select(kv => kv.Key)
            .ToList();
        if (targetTiles.Count == 0) return;

        foreach (var (otherId, other) in world.Civilizations)
        {
            if (other.IsCollapsed) continue;
            if (other.Id == aggressor.Id || other.Id == target.Id) continue;
            if (other.IsAtWarWith(target.Id)) continue;
            if (world.GetEntity(other.RulerId) is not Tier1Character otherRuler) continue;

            // Check proximity to any target settlement.
            bool proximate = world.Settlements.Any(kv =>
            {
                if (kv.Value.CivId != other.Id) return false;
                return targetTiles.Any(t =>
                {
                    int dx = kv.Key.X - t.X, dy = kv.Key.Y - t.Y;
                    return dx * dx + dy * dy <= r * r;
                });
            });
            if (!proximate) continue;

            var rel = world.Relationships.GetOrCreate(otherRuler.Id, targetRuler.Id);
            world.Relationships.Upsert(rel with
            {
                Trust = Math.Min(1f, rel.Trust + bonus)
            });
        }
    }

    // ─── Annual war campaigns (M4.2) ─────────────────────────────────────────

    /// <summary>
    /// Fires one abstract campaign battle per active war per year.
    /// Removes the character-proximity bottleneck: declared wars now always generate battles
    /// regardless of where named characters happen to be.
    /// </summary>
    internal static void RunWarCampaigns(WorldState world, List<PendingEvent> pending)
    {
        var wCfg = world.SimConfig.War;
        var processed = new HashSet<(CivId, CivId)>();

        foreach (var civA in world.Civilizations.Values)
        {
            if (civA.IsCollapsed) continue;

            foreach (var (enemyCivId, _) in civA.WarsAgainst.ToList())
            {
                // Only process each pair once
                var key = (Min(civA.Id, enemyCivId), Max(civA.Id, enemyCivId));
                if (!processed.Add(key)) continue;

                if (!world.Civilizations.TryGetValue(enemyCivId, out var civB) || civB.IsCollapsed)
                    continue;

                // Find the nearest enemy settlement to raid via campaign
                SettlementStub? target = null;
                TileCoord targetTile = default;
                float nearestDist = float.MaxValue;
                foreach (var (tile, stub) in world.Settlements)
                {
                    if (stub.CivId != enemyCivId) continue;
                    float dist = float.MaxValue;
                    foreach (var (aTile, aStub) in world.Settlements)
                    {
                        if (aStub.CivId != civA.Id) continue;
                        int dx = aTile.X - tile.X, dy = aTile.Y - tile.Y;
                        float d = MathF.Sqrt(dx * dx + dy * dy);
                        if (d < dist) dist = d;
                    }
                    if (dist < nearestDist) { nearestDist = dist; target = stub; targetTile = tile; }
                }

                if (target == null) continue; // no settlements for civ B — handled by collapse logic

                // Find best attacker from civ A
                Tier1Character? bestAttacker = null;
                float bestCombat = -1f;
                foreach (var memberId in civA.Members)
                {
                    if (world.GetEntity(memberId) is not Tier1Character ch || !ch.IsAlive) continue;
                    if (ch.Skills.Combat > bestCombat)
                    {
                        bestCombat = ch.Skills.Combat;
                        bestAttacker = ch;
                    }
                }

                float attackerStr = bestAttacker?.Skills.Combat ?? wCfg.CampaignBattleBaseStrength;
                float defenderStr = 0.3f + (target.Health / (float)world.SimConfig.Settlement.MaxHealth) * 0.5f;

                // bonus_military_strength (M9 9.1, Scholar Metallurgy discovery): additive from
                // each side's capital stockpile, capped so it nudges rather than decides battles.
                if (world.Settlements.TryGetValue(civA.CapitalTile, out var attackerCapital))
                    attackerStr += Math.Min(wCfg.MilitaryStrengthBonusCap,
                        attackerCapital.GetStore("bonus_military_strength") * wCfg.MilitaryStrengthBonusScale);
                if (world.Settlements.TryGetValue(civB.CapitalTile, out var defenderCapital))
                    defenderStr += Math.Min(wCfg.MilitaryStrengthBonusCap,
                        defenderCapital.GetStore("bonus_military_strength") * wCfg.MilitaryStrengthBonusScale);

                // Deterministic roll seeded by world seed, year, and the pair
                float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear,
                    civA.Id.Value, enemyCivId.Value, SaltWarCampaign);
                bool attackerWins = roll < attackerStr / (attackerStr + defenderStr);

                long attackerEntityId = bestAttacker?.Id.Value ?? civA.RulerId.Value;
                string attackerName   = bestAttacker?.Identity.Name ?? civA.Name;

                if (attackerWins)
                {
                    int newHealth = Math.Max(0, target.Health - wCfg.CampaignBattleDamage);
                    world.Settlements[targetTile] = target with { Health = newHealth };
                    civA.WarBattleWins[enemyCivId] = civA.WarBattleWins.GetValueOrDefault(enemyCivId, 0) + 1;

                    var bPayload = JsonSerializer.Serialize(new BattlePayload(
                        attackerEntityId, attackerName,
                        wCfg.CampaignBattleDamage, newHealth, "campaign_victory",
                        false, 100));
                    var battle = new PendingEvent(EventType.BattleOccurred, targetTile, null, bPayload,
                        new[] { attackerEntityId },
                        CivId: civA.Id.Value, SettlementName: target.Name)
                        .CausedBy(civA.WarDeclaredEvents.GetValueOrDefault(enemyCivId), CauseKind.Consequence)
                        .Anchored(world);
                    pending.Add(battle);

                    // Decisive battle: chance to forge an artifact from the victory
                    TryForgeBattleArtifact(world, pending, targetTile, civA.Id, attackerEntityId, attackerName,
                        world.CurrentYear, world.CurrentYear * 31 + (int)civA.Id.Value, battle);

                    // Conquest if health depleted
                    if (newHealth <= 0)
                    {
                        CivId previousCivId = target.CivId;
                        int   conqueredPop  = Math.Max(1, target.Population / 2);
                        world.Settlements[targetTile] = target with
                        {
                            CivId              = civA.Id,
                            Health             = world.SimConfig.Settlement.MaxHealth / 2,
                            Population         = conqueredPop,
                            PopulationF        = 0f,
                            ConqueredYear      = world.CurrentYear,
                            ConqueredFromCivId = previousCivId.Value,
                        };

                        if (world.Civilizations.TryGetValue(previousCivId, out var losingCiv))
                        {
                            if (target.IsColony) losingCiv.ColonyCount    = Math.Max(0, losingCiv.ColonyCount    - 1);
                            else                 losingCiv.SettlementCount = Math.Max(0, losingCiv.SettlementCount - 1);
                        }
                        civA.SettlementCount++;

                        TransferTerritory(targetTile, previousCivId, civA.Id, world);

                        var conquest = new PendingEvent(EventType.SettlementConquered, targetTile, null,
                            JsonSerializer.Serialize(new SettlementConqueredPayload(
                                attackerEntityId, attackerName,
                                civA.Id.Value, previousCivId.Value, conqueredPop)),
                            new[] { attackerEntityId },
                            CivId: civA.Id.Value, SettlementName: target.Name)
                            .CausedBy(battle, CauseKind.Consequence)
                            .Anchored(world);
                        pending.Add(conquest);
                        world.PushCause(previousCivId, CauseCategory.WarLoss, conquest.Id!.Value);

                        // Conquest: transfer all artifacts held by the conquered settlement
                        TransferConquestArtifacts(world, pending, targetTile, civA.Id,
                            attackerEntityId, attackerName, conquest);

                        bool anyLeft = world.Settlements.Values.Any(s => s.CivId == previousCivId);
                        if (!anyLeft)
                        {
                            if (world.Civilizations.TryGetValue(previousCivId, out var collapsedCiv))
                                collapsedCiv.IsCollapsed = true;
                            pending.Add(new PendingEvent(EventType.CivilizationCollapsed, targetTile, null,
                                JsonSerializer.Serialize(new CivCollapsedPayload(previousCivId.Value, "conquered")),
                                CivId: previousCivId.Value)
                                .CausedBy(conquest, CauseKind.Consequence));
                        }
                    }
                }
                else
                {
                    // Defender wins — attacker repulsed
                    civB.WarBattleWins[civA.Id] = civB.WarBattleWins.GetValueOrDefault(civA.Id, 0) + 1;

                    var bPayload = JsonSerializer.Serialize(new BattlePayload(
                        attackerEntityId, attackerName,
                        0, target.Health, "repulsed",
                        false, 100));
                    pending.Add(new PendingEvent(EventType.BattleOccurred, targetTile, null, bPayload,
                        new[] { attackerEntityId },
                        CivId: civA.Id.Value, SettlementName: target.Name)
                        .CausedBy(civA.WarDeclaredEvents.GetValueOrDefault(enemyCivId), CauseKind.Consequence));
                }
            }
        }
    }

    // ─── Raid ─────────────────────────────────────────────────────────────────

    private static void ResolveRaid(
        RaidSettlement cmd, WorldState world, List<PendingEvent> pending)
    {
        if (world.GetEntity(cmd.CharacterId) is not Tier1Character raider) return;
        if (!world.Settlements.TryGetValue(cmd.SettlementTile, out var settlement)) return;

        CheckOathBreaking(raider, settlement.CivId, world, pending);

        var raidCfg = world.SimConfig.War;  // D5: raid knobs consolidated in WarConfig
        int damage = raidCfg.RaidDamageMin
            + (int)(world.GetRandomFloat(raider.Id, SaltRaidDamage)
                    * (raidCfg.RaidDamageMax - raidCfg.RaidDamageMin));
        int newHealth = settlement.Health - damage;

        // Raids burn granaries and loot vaults — all resource stores take proportional damage.
        float destroyFraction = Math.Min(1f, damage * world.SimConfig.ResourcePressure.StoreRaidDestructionPerDamage);
        IReadOnlyDictionary<string, float>? newStores = null;
        if (settlement.ResourceStores is { Count: > 0 } existingStores)
        {
            var damaged = new Dictionary<string, float>(existingStores, StringComparer.OrdinalIgnoreCase);
            foreach (var key in damaged.Keys.ToList())
                damaged[key] = Math.Max(0f, damaged[key] * (1f - destroyFraction));
            newStores = damaged;
        }

        raider.Skills = raider.Skills with
            { Combat = Math.Min(1f, raider.Skills.Combat + 0.02f) };
        raider.Needs = raider.Needs with
            { Status = Math.Min(1f, raider.Needs.Status + 0.1f) };

        // Named defenders fight back: any living character of the defending civ at this tile
        // wounds the raider and may be wounded in return. Health damage carries to next tick.
        var cfg = world.SimConfig.Character;
        Tier1Character? woundedDefender = null;
        foreach (var e in world.GetEntitiesAt(cmd.SettlementTile))
        {
            if (e is not Tier1Character defender || !defender.IsAlive) continue;
            if (defender.CivId != settlement.CivId) continue;
            if (defender.Id == raider.Id) continue;

            int counterDamage = Math.Max(1,
                (int)(defender.Skills.Combat * cfg.MaxHealth * cfg.DefenderCounterDamageMultiplier));
            int raidDamageToChar = Math.Max(1,
                (int)(raider.Skills.Combat * cfg.MaxHealth * cfg.RaiderCharDamageMultiplier));

            raider.Health   -= counterDamage;
            defender.Health -= raidDamageToChar;
            woundedDefender = defender;
            defender.Skills  = defender.Skills with
                { Combat = Math.Min(1f, defender.Skills.Combat + 0.01f) };
            break; // one named defender per raid
        }

        bool raiderWounded = raider.Health < raider.MaxHealth / 2;
        string raidOutcome = newHealth <= 0 ? "conquest" : newHealth < raidCfg.WarConquestHealthThreshold ? "critical_damage" : "damaged";  // raidCfg = WarConfig (D5)
        var payload = JsonSerializer.Serialize(new BattlePayload(
            raider.Id.Value, raider.Identity.Name, damage, newHealth,
            raidOutcome, raiderWounded, (int)(raider.Health * 100f / raider.MaxHealth)));
        bool hasDefender = world.Civilizations.TryGetValue(settlement.CivId, out var defCiv2);
        var primaryIds = new[] { raider.Id.Value };
        long[]? secondaryIds = hasDefender && defCiv2!.RulerId.Value != 0
            ? new[] { defCiv2.RulerId.Value } : null;
        var raidBattle = new PendingEvent(EventType.BattleOccurred, cmd.SettlementTile, null, payload,
            primaryIds, secondaryIds,
            ActorId: raider.Id.Value, ActorName: raider.Identity.Name,
            CivId: raider.CivId.IsValid ? raider.CivId.Value : 0,
            SettlementName: settlement.Name)
            .CausedByOrNatural(raider.CivId.IsValid && world.Civilizations.TryGetValue(raider.CivId, out var raiderCiv)
                && raiderCiv.WarDeclaredEvents.TryGetValue(settlement.CivId, out var raidWar) ? raidWar : default,
                CauseKind.Consequence)
            .Anchored(world);
        pending.Add(raidBattle);
        raider.HarmEventId = raidBattle.Id!.Value;
        if (woundedDefender != null) woundedDefender.HarmEventId = raidBattle.Id!.Value;

        if (newHealth <= 0)
        {
            bool canConquer = raider.CivId.IsValid
                           && settlement.CivId.IsValid
                           && raider.CivId != settlement.CivId;

            if (canConquer)
            {
                // Annexation: settlement survives under the raider's civ.
                // Population and health are reduced; the original founder remains in place (now a subject).
                CivId previousCivId = settlement.CivId;
                int   conqueredPop  = Math.Max(1, settlement.Population / 2);
                world.Settlements[cmd.SettlementTile] = settlement with
                {
                    CivId              = raider.CivId,
                    Health             = world.SimConfig.Settlement.MaxHealth / 2,
                    Population         = conqueredPop,
                    PopulationF        = 0f,
                    ConqueredYear      = world.CurrentYear,
                    ConqueredFromCivId = previousCivId.Value,
                    ResourceStores     = newStores,
                };

                // Transfer settlement/colony count from losing civ to winning civ
                if (world.Civilizations.TryGetValue(previousCivId, out var losingCiv))
                {
                    if (settlement.IsColony) losingCiv.ColonyCount    = Math.Max(0, losingCiv.ColonyCount    - 1);
                    else                     losingCiv.SettlementCount = Math.Max(0, losingCiv.SettlementCount - 1);
                }
                if (world.Civilizations.TryGetValue(raider.CivId, out var winningCiv))
                {
                    if (settlement.IsColony) winningCiv.ColonyCount++;
                    else                     winningCiv.SettlementCount++;
                }

                // Transfer territory: reassign all tiles of the conquered city to the winning civ's nearest city
                TransferTerritory(cmd.SettlementTile, previousCivId, raider.CivId, world);

                var conquestEntityIds = world.Civilizations.TryGetValue(previousCivId, out var losingCivForLink)
                    ? new[] { raider.Id.Value, losingCivForLink.FounderId.Value }
                    : new[] { raider.Id.Value };
                var raidConquest = new PendingEvent(EventType.SettlementConquered, cmd.SettlementTile, null,
                    JsonSerializer.Serialize(new SettlementConqueredPayload(
                        raider.Id.Value, raider.Identity.Name,
                        raider.CivId.Value, previousCivId.Value, conqueredPop)),
                    conquestEntityIds,
                    ActorId: raider.Id.Value, ActorName: raider.Identity.Name,
                    CivId: raider.CivId.Value, SettlementName: settlement.Name)
                    .CausedBy(raidBattle, CauseKind.Consequence).Anchored(world);
                pending.Add(raidConquest);
                world.PushCause(previousCivId, CauseCategory.WarLoss, raidConquest.Id!.Value);

                // Conquest: transfer all artifacts held by the conquered settlement to the raider's civ
                if (raider.CivId.IsValid)
                    TransferConquestArtifacts(world, pending, cmd.SettlementTile, raider.CivId,
                        raider.Id.Value, raider.Identity.Name, raidConquest);

                // If the losing civ has no settlements or colonies left, it collapses.
                bool anyLeft = losingCiv != null && (losingCiv.SettlementCount > 0 || losingCiv.ColonyCount > 0);
                if (!anyLeft)
                {
                    if (losingCiv != null) losingCiv.IsCollapsed = true;
                    pending.Add(new PendingEvent(EventType.CivilizationCollapsed, cmd.SettlementTile, null,
                        JsonSerializer.Serialize(new CivCollapsedPayload(previousCivId.Value, "conquered")),
                        CivId: previousCivId.Value)
                        .CausedBy(raidConquest, CauseKind.Consequence));
                }
            }
            else
            {
                world.Settlements.Remove(cmd.SettlementTile);
                int timesSettled = RegisterRuin(cmd.SettlementTile, settlement, "destroyed", world, pending, raidBattle.Id!.Value);
                pending.Add(new PendingEvent(EventType.SettlementDestroyed, cmd.SettlementTile, null,
                    JsonSerializer.Serialize(new SettlementDestroyedPayload(
                        settlement.FounderId.Value, raider.Id.Value, raider.Identity.Name, timesSettled)),
                    new[] { raider.Id.Value }, new[] { settlement.FounderId.Value },
                    ActorId: raider.Id.Value, ActorName: raider.Identity.Name,
                    CivId: settlement.CivId.Value, SettlementName: settlement.Name)
                    .CausedBy(raidBattle, CauseKind.Consequence));
            }
        }
        else
        {
            world.Settlements[cmd.SettlementTile] = settlement with
            {
                Health         = newHealth,
                ResourceStores = newStores
            };
        }
    }

    // ─── Artifact helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// On a decisive campaign battle victory, rolls battle_forge_probability to create a new artifact
    /// owned by the winning settlement tile.
    /// </summary>
    internal static void TryForgeBattleArtifact(
        WorldState world, List<PendingEvent> pending,
        TileCoord victorTile, CivId victorCivId,
        long attackerEntityId, string attackerName,
        int year, int uniqueSeed, PendingEvent? battle = null)
    {
        var artCfg = world.SimConfig.Artifacts;
        float forgeRoll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear,
            (int)victorCivId.Value, uniqueSeed, S.ArtifactBattleForge);
        if (forgeRoll >= artCfg.BattleForgeProbability) return;

        // Find the victor's nearest settlement to own the artifact
        TileCoord ownerTile = victorTile;
        if (!world.Settlements.ContainsKey(victorTile))
        {
            foreach (var (tile, stub) in world.Settlements)
            {
                if (stub.CivId == victorCivId) { ownerTile = tile; break; }
            }
        }

        float quality = Math.Clamp(0.5f + forgeRoll * 0.5f, 0f, 1f);
        // M9 G-2: weighted category roll (no CreatedGoodType context for combat-triggered forging)
        float categoryRoll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear,
            (int)victorCivId.Value, uniqueSeed, S.ArtifactBattleCategory);
        var cat = CreatedGoodTaxonomy.WeightedPick(
            [
                (ArtifactCategory.Weapon, artCfg.BattleCategoryWeightWeapon),
                (ArtifactCategory.Armor, artCfg.BattleCategoryWeightArmor),
                (ArtifactCategory.Regalia, artCfg.BattleCategoryWeightRegalia),
            ], categoryRoll);
        var name = ArtifactNameGenerator.Generate(world, cat, (int)(attackerEntityId ^ (uniqueSeed & 0xFF)));
        var artifact = ArtifactRegistry.Create(world, name, cat, year,
            creatorId:   0,
            creatorName: attackerName,
            origin:      "battle",
            quality:     quality,
            owner:       ArtifactOwner.OfSettlement(ownerTile));

        var artPayload = JsonSerializer.Serialize(new ArtifactCreatedPayload(
            artifact.Id.Value, artifact.Name, artifact.Category.ToString(),
            0, attackerName, "battle", quality));
        pending.Add(new PendingEvent(EventType.ArtifactCreated, victorTile, null, artPayload,
            new[] { attackerEntityId },
            CivId: victorCivId.Value, SettlementName: world.Settlements.TryGetValue(ownerTile, out var vs) ? vs.Name : null)
            .CausedBy(battle?.Id, CauseKind.Opportunity));
    }

    /// <summary>
    /// Transfers all artifacts owned by a settlement to the conquering civ's settlement at the same tile.
    /// Emits ArtifactTransferred for each artifact.
    /// </summary>
    private static void TransferConquestArtifacts(
        WorldState world, List<PendingEvent> pending,
        TileCoord conqueredTile, CivId victorCivId,
        long attackerEntityId, string attackerName, PendingEvent conquest)
    {
        var settlementArtifacts = ArtifactRegistry.InSettlement(world, conqueredTile).ToList();
        if (settlementArtifacts.Count == 0) return;

        // The conqueror now holds this settlement tile — artifacts stay at the tile, ownership unchanged
        // (settlement already updated to new civ). We just need to record the transfer event.
        foreach (var artifact in settlementArtifacts)
        {
            string fromOwner = artifact.Owner.Describe();
            // The settlement tile is now the conqueror's — update owner description by re-creating it
            var newOwner = ArtifactOwner.OfSettlement(conqueredTile);
            // No need to call SetOwner since tile coord is the same; just emit the transfer event
            // DECISION: The settlement tile unchanged; ArtifactOwner.SettlementTile still valid.
            // We emit the event to record the civ change; the physical location stays the same.

            var transPayload = JsonSerializer.Serialize(new ArtifactTransferredPayload(
                artifact.Id.Value, artifact.Name,
                fromOwner, newOwner.Describe(), "conquest"));
            pending.Add(new PendingEvent(EventType.ArtifactTransferred, conqueredTile, null, transPayload,
                new[] { artifact.Id.Value },
                ActorId: attackerEntityId, ActorName: attackerName,
                CivId: victorCivId.Value)
                .CausedBy(conquest, CauseKind.Consequence));
        }
    }

    // ─── Negotiate ────────────────────────────────────────────────────────────

    private static void ResolveNegotiate(
        Negotiate cmd, WorldState world, List<PendingEvent> pending)
    {
        if (world.GetEntity(cmd.CharacterId) is not Tier1Character c) return;
        if (world.GetEntity(cmd.TargetId) is not Tier1Character target) return;

        var rel = world.Relationships.GetOrCreate(c.Id, target.Id);
        float trustGain = 0.05f + c.Skills.Diplomacy * 0.1f;
        world.Relationships.Upsert(rel with { Trust = Math.Clamp(rel.Trust + trustGain, -1f, 1f) });

        c.Skills = c.Skills with { Diplomacy = Math.Min(1f, c.Skills.Diplomacy + 0.01f) };

        var payload = JsonSerializer.Serialize(new NegotiatedPayload(
            c.Id.Value, c.Identity.Name, target.Id.Value, trustGain));
        pending.Add(new PendingEvent(EventType.Negotiated, c.Location, null, payload,
            new[] { c.Id.Value }, new[] { target.Id.Value },
            ActorId: c.Id.Value, ActorName: c.Identity.Name));
    }
}
