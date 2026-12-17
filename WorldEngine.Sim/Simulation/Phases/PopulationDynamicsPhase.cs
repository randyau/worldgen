using System.Text.Json;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Tiles;
using WorldEngine.Sim.World;
using S = WorldEngine.Sim.Simulation.SimRngSalts;

namespace WorldEngine.Sim.Simulation.Phases;

/// <summary>
/// Phase 3 — per-season settlement population growth/decay, specialist crystallization,
/// and abandonment. Replaces the PopulationDynamics stub.
/// </summary>
public sealed class PopulationDynamicsPhase
{
    private readonly SettlementConfig _cfg;
    private readonly SimConfig _simCfg;
    private readonly int _ticksPerYear;

    // Pre-baked per-biome wildlife risk multipliers, indexed by (int)BiomeType.
    // Built once at construction from WildlifeRiskConfig (same pattern as ResourcePressurePhase._foodTable).
    private readonly float[] _wildlifeRiskTable;

    public PopulationDynamicsPhase(SimConfig cfg)
    {
        _simCfg           = cfg;
        _cfg              = cfg.Settlement;
        // Derive from SimLoopConfig so the rate scales if TicksPerSeasonalChange is changed.
        _ticksPerYear      = cfg.SimLoop.TicksPerYear;
        _wildlifeRiskTable = cfg.WildlifeRisk.BuildTable();
    }

    public List<PendingEvent> Execute(WorldState world, bool isAnnualTick = false)
    {
        var pending = new List<PendingEvent>();
        var toAbandon = new List<TileCoord>();

        foreach (var kvp in world.Settlements)
        {
            var tile    = kvp.Key;
            var stub    = kvp.Value;
            var updated = UpdateSettlement(stub, tile, world, pending, isAnnualTick);

            if (updated.Population <= 0)
                toAbandon.Add(tile);
            else
                world.Settlements[tile] = updated;
        }

        foreach (var tile in toAbandon)
            AbandonSettlement(tile, world, pending);

        if (isAnnualTick)
        {
            RunAnnualDiseaseChecks(world, pending);
            RunAnnualWildlifeAttacks(world, pending);
            RunAnnualRuinDecay(world);
        }

        // Refresh TotalPopulation on each civ so InCivFoundingCooldown can read it without
        // scanning all settlements. Cost: O(settlements), paid once here vs. per-character.
        foreach (var civ in world.Civilizations.Values)
            civ.TotalPopulation = 0;
        foreach (var stub in world.Settlements.Values)
            if (world.Civilizations.TryGetValue(stub.CivId, out var civ))
                civ.TotalPopulation += stub.Population;

        return pending;
    }

    // ─── Per-settlement update ────────────────────────────────────────────────

    private SettlementStub UpdateSettlement(
        SettlementStub stub, TileCoord tile, WorldState world, List<PendingEvent> pending,
        bool isAnnualTick = false)
    {
        var tileData = world.GetTile(tile);
        // Per-settlement founding-time variance permanently differentiates otherwise similar tiles
        float fertility = tileData.Fertility / 255f * stub.FertilityMultiplier;

        // Safety score: entities nearby provide protection. Saturates at 7+ characters → 1.0.
        // Skip the spatial scan for established settlements (pop > 200) — they're inherently safe.
        float safetyScore;
        if (stub.Population > 200)
        {
            safetyScore = 1.0f;
        }
        else
        {
            int nearby = world.GetEntitiesInRadius(tile, 3)
                .Count(e => e is Tier1Character or Tier2Character);
            safetyScore = Math.Clamp(0.3f + nearby * 0.1f, 0f, 1f);
        }

        // Biome-based carrying capacity: computed by ResourcePressurePhase during its tile walk
        // and cached on the stub — reading it here adds zero per-tick cost.
        int carryingCapacity = stub.CarryingCapacity;

        // Decay responds to food pressure from the resource ledger
        float foodRatio = stub.FoodPressureRatio;
        float starvationDecay = foodRatio < _cfg.PopMinViable / 100f ? 0f
            : foodRatio < _simCfg.ResourcePressure.CrisisThreshold
                ? (1f - foodRatio) * _cfg.FamineDecayRate
            : foodRatio < _simCfg.ResourcePressure.ShortageThreshold
                ? (1f - foodRatio) * _cfg.StarvationDecayRate
            : 0f;

        // Logistic suppression: as population approaches carrying capacity, growth decelerates.
        // Below half capacity growth is nearly unconstrained; above it growth increasingly fights back.
        float logisticFactor = Math.Clamp(1f - (float)stub.Population / carryingCapacity, 0f, 1f);
        float foodGrowthScale = Math.Clamp(foodRatio, 0f, 1f);
        float growthF  = fertility * safetyScore * _cfg.PopGrowthRate * foodGrowthScale * logisticFactor;
        float decayF   = _cfg.PopDecayRate + starvationDecay;
        if (world.HarshWinterTicksRemaining > 0)
            decayF += _simCfg.Disasters.HarshWinterSettlementDecayBonus;

        // Succession crisis: distant settlements decay faster after the founding ruler dies
        var charCfg = _simCfg.Character;
        if (world.Civilizations.TryGetValue(stub.CivId, out var settleCiv)
            && settleCiv.SuccessionCrisisEndYear != int.MinValue
            && world.CurrentYear < settleCiv.SuccessionCrisisEndYear)
        {
            int sdx = stub.Tile.X - settleCiv.CapitalTile.X;
            int sdy = stub.Tile.Y - settleCiv.CapitalTile.Y;
            if (sdx * sdx + sdy * sdy > charCfg.SuccessionStableRadius * charCfg.SuccessionStableRadius)
                decayF *= charCfg.SuccessionCrisisDecayMult;
        }

        float deltaF   = growthF - decayF;
        float newPopF  = stub.PopulationF + deltaF;
        int   newPop   = Math.Clamp(stub.Population + (int)Math.Floor(newPopF), 0, Math.Min(carryingCapacity, _cfg.PopMax));
        float remainder = newPopF - (int)Math.Floor(newPopF);

        // Disease: proportional per-tick mortality while settlement is infected
        if (stub.IsInfected && newPop > 0)
        {
            int diseaseDrain = Math.Max(1, (int)(newPop * _cfg.DiseaseMortalityPerYear / _ticksPerYear));
            newPop = Math.Max(0, newPop - diseaseDrain);
        }

        // Emit SettlementGrew / SettlementShrank once per year (annual tick only).
        // Per-tick checks were too noisy (tiny pop changes every season); annual comparison
        // catches meaningful year-over-year shifts with the same config thresholds.
        if (isAnnualTick && stub.Population > 0)
        {
            float changeRatio = (float)(newPop - stub.Population) / stub.Population;
            if (changeRatio >= _cfg.GrowthEventThresholdPct)
                pending.Add(MakePopEvent(EventType.SettlementGrew, stub, tile, newPop));
            else if (changeRatio <= -_cfg.ShrinkEventThresholdPct)
                pending.Add(MakePopEvent(EventType.SettlementShrank, stub, tile, newPop));
        }

        // Specialist crystallization
        int newThresh = stub.LastCrystalThresh;
        newThresh = TryCrystallize(stub, tile, newPop, newThresh, world, pending);

        // Passive health recovery: settlements repair between raids
        int newHealth = Math.Min(_cfg.MaxHealth, stub.Health + _cfg.HealthRecoveryPerTick);

        return stub with
        {
            Population        = newPop,
            PopulationF       = remainder,
            LastCrystalThresh = newThresh,
            Health            = newHealth
        };
    }

    private int TryCrystallize(
        SettlementStub stub, TileCoord tile,
        int pop, int currentThresh,
        WorldState world, List<PendingEvent> pending)
    {
        // Check thresholds in order; spawn one specialist per newly crossed threshold
        var thresholds = new[]
        {
            (_cfg.CrystalPopArtisan,   Tier2Role.Artisan),
            (_cfg.CrystalPopScholar,   Tier2Role.Scholar),
            (_cfg.CrystalPopPhysician, Tier2Role.Physician),
            (_cfg.CrystalPopMerchant,  Tier2Role.Merchant),
        };

        foreach (var (threshold, role) in thresholds)
        {
            if (pop < threshold) break;
            // Allow re-spawn if population still meets threshold but specialist has died
            bool hasLiving = world.Entities.Tier2Chars.Any(t =>
                t.IsAlive && t.Livelihood.SettlementTile == tile && t.Livelihood.Role == role);
            if (hasLiving) continue;

            // Spawn a Tier 2 specialist
            var personality = PersonalityVector6.Default; // stub — future: random personality
            var livelihood  = new LivelihoodData(role, null, tile, 0.5f);
            int nameSeq     = Math.Abs(tile.GetHashCode() + threshold);
            string name     = NameGenerator.AssembleGivenName(
                _simCfg.CharacterNames.NameOnsets, _simCfg.CharacterNames.NameMiddles, _simCfg.CharacterNames.NameCodas,
                world.WorldSeed, nameSeq, S.PopCrystalliseName);

            int ageRange = _simCfg.Character.Tier2MaxAgeSeasonsMax - _simCfg.Character.Tier2MaxAgeSeasonsMin;
            int maxAge   = _simCfg.Character.Tier2MaxAgeSeasonsMin
                         + (int)(WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, threshold, 0, S.PopCrystallise) * ageRange);
            // DECISION: EntityId derived deterministically from tile+threshold+year for reproducibility.
            long crystalSeq = DeterministicId.Seq(DeterministicIdSystem.Crystallization,
                (long)tile.X * 9973 + tile.Y * 1009 + threshold + world.CurrentYear * 1997L);
            var specialist = new Tier2Character(
                new EntityId(crystalSeq), tile, name,
                personality, livelihood,
                maxHealth: _simCfg.Character.MaxHealth,
                maxAgeSeason: maxAge);
            world.Entities.Add(specialist);

            var payload = JsonSerializer.Serialize(new SpecialistAppointedPayload(
                specialist.Id.Value, name, role.ToString(), pop, threshold));
            pending.Add(new PendingEvent(EventType.AppointedToRole, tile, null, payload,
                new[] { specialist.Id.Value },
                ActorId: specialist.Id.Value, ActorName: name).Natural()); // the settlement outgrew its need for the role

            currentThresh = threshold;
        }
        return currentThresh;
    }

    // ─── Abandonment ──────────────────────────────────────────────────────────

    private static void AbandonSettlement(TileCoord tile, WorldState world, List<PendingEvent> pending)
    {
        if (!world.Settlements.TryGetValue(tile, out var stub)) return;
        world.Settlements.Remove(tile);

        // Attribute cause: low health at death implies war damage rather than natural abandonment
        string cause = stub.Health < world.SimConfig.Settlement.MaxHealth / 2 ? "war_damage" : "abandoned";
        var abandonId = world.ReserveEventId(); // cited by the ruin's territory and artifact events
        int timesSettled = CivTracker.RegisterRuin(tile, stub, cause, world, pending, abandonId);

        var payload = JsonSerializer.Serialize(new SettlementAbandonedPayload(
            stub.FounderId.Value, stub.FoundedYear, timesSettled, stub.Population));
        pending.Add(new PendingEvent(EventType.SettlementAbandoned, tile, null, payload,
            new[] { stub.FounderId.Value },
            ActorId: stub.FounderId.Value,
            CivId: stub.CivId.Value, SettlementName: stub.Name)
            .CausedByOrNatural(stub.IsInfected ? stub.InfectionEventId
                : world.TopCause(stub.CivId, CauseCategory.Famine, CauseCategory.WarLoss, CauseCategory.Plague),
                CauseKind.Desperation)
            with { Id = abandonId, IsCauseAnchor = true });
    }

    // ─── Annual disease checks ────────────────────────────────────────────────

    /// <summary>
    /// Annual pass: new outbreaks (scaled by population density), disease spread between nearby
    /// settlements, and recovery checks. Per-tick mortality is applied in UpdateSettlement.
    /// </summary>
    private void RunAnnualDiseaseChecks(WorldState world, List<PendingEvent> pending)
    {
        int year        = world.CurrentYear;
        var settlements = world.Settlements.ToList(); // snapshot; we mutate the dict during iteration
        var toInfect    = new HashSet<TileCoord>();
        var toRecover   = new HashSet<TileCoord>();
        // D4: context factors for each new outbreak origin (spread infections default to 1/1/1)
        var infectionContext = new Dictionary<TileCoord, (float Density, float Contact, float Famine, bool InWar, bool InFamine)>();
        // Which infected settlement each spread infection came from, so the new outbreak can cite it.
        var infectionSource = new Dictionary<TileCoord, EventId>();

        foreach (var (coord, stub) in settlements)
        {
            if (stub.IsInfected)
            {
                int yearsInfected = year - stub.InfectedSinceYear;
                bool recover = yearsInfected >= _cfg.DiseaseMaxDurationYears;
                if (!recover)
                {
                    float roll = WorldRng.FloatAt(world.WorldSeed, year, coord.X * 31 + coord.Y, 0, S.PopDiseaseRecovery);
                    recover = roll < _cfg.DiseaseRecoveryChance;
                }
                if (recover) { toRecover.Add(coord); continue; }

                // Spread to nearby uninfected settlements
                foreach (var (nCoord, nStub) in settlements)
                {
                    if (nCoord == coord || nStub.IsInfected || toInfect.Contains(nCoord)) continue;
                    int dx = coord.X - nCoord.X, dy = coord.Y - nCoord.Y;
                    if (dx * dx + dy * dy > _cfg.DiseaseSpreadRadius * _cfg.DiseaseSpreadRadius) continue;
                    float roll = WorldRng.FloatAt(world.WorldSeed, year, nCoord.X * 31 + nCoord.Y, 1, S.PopDiseaseSpread);
                    if (roll < _cfg.DiseaseSpreadChance && toInfect.Add(nCoord)) infectionSource[nCoord] = stub.InfectionEventId;
                }
            }
            else
            {
                // Outbreaks require minimum population — small settlements can't sustain endemic disease
                if (stub.Population < _cfg.DiseaseMinPop) continue;

                // ── Structural outbreak probability (D4) ──────────────────────────────
                // base × density_factor × contact_factor × famine_factor

                float density       = Math.Min(1f, (float)stub.Population / Math.Max(1, stub.CarryingCapacity));
                float densityFactor = 1f + density * _cfg.DiseaseDensityMult;

                // Contact factor: civ at war OR has active emissary-exchange-level contact
                bool inWar = false;
                bool hasContact = false;
                if (world.Civilizations.TryGetValue(stub.CivId, out var civ))
                {
                    inWar      = civ.WarsAgainst.Count > 0;
                    hasContact = inWar ||
                                 civ.KnownCivs.Values.Any(kc =>
                                     kc.BestSource >= CivContactSource.EmissaryExchange);
                }
                float contactFactor = hasContact ? _cfg.DiseaseContactMult : 1f;

                // Famine factor: immune suppression from food shortage
                bool inFamine    = stub.FoodPressureRatio < _cfg.DiseaseFamineThreshold;
                float famineFactor = inFamine ? _cfg.DiseaseFamineMult : 1f;

                // bonus_disease_resistance (M9 9.1, Scholar Medicine discovery): reduces outbreak
                // chance, capped so accumulated resistance can dampen but never eliminate risk.
                float resistanceFactor = 1f - Math.Min(_cfg.DiseaseResistanceBonusCap,
                    stub.GetStore("bonus_disease_resistance") * _cfg.DiseaseResistanceBonusScale);
                float outbreakChance = _cfg.DiseaseBaseChance * densityFactor * contactFactor
                                     * famineFactor * resistanceFactor;
                float roll = WorldRng.FloatAt(world.WorldSeed, year, coord.X * 31 + coord.Y, 0, S.PopDiseaseOutbreak);
                if (roll < outbreakChance)
                {
                    toInfect.Add(coord);
                    // Store context tuple for the payload below
                    infectionContext[coord] = (densityFactor, contactFactor, famineFactor, inWar, inFamine);
                }
            }
        }

        foreach (var coord in toInfect)
        {
            if (!world.Settlements.TryGetValue(coord, out var stub) || stub.IsInfected) continue;
            // D4: include structural context; spread infections have default factors (1.0/1.0/1.0)
            var ctx = infectionContext.TryGetValue(coord, out var c)
                ? c : (Density: 1f, Contact: 1f, Famine: 1f, InWar: false, InFamine: false);
            var outbreak = new PendingEvent(EventType.DiseaseOutbreak, coord, null,
                JsonSerializer.Serialize(new DiseaseOutbreakPayload(
                    stub.Population,
                    DensityFactor:  ctx.Density,
                    ContactFactor:  ctx.Contact,
                    FamineFactor:   ctx.Famine,
                    InWar:          ctx.InWar,
                    InFamine:       ctx.InFamine)),
                CivId: stub.CivId.Value, SettlementName: stub.Name).Anchored(world);
            if (infectionSource.TryGetValue(coord, out var sourceOutbreak))
                outbreak = outbreak.CausedBy(sourceOutbreak, CauseKind.Consequence);
            else if (ctx.InFamine && world.TopCause(stub.CivId, CauseCategory.Famine) is { Value: > 0 } famine)
                outbreak = outbreak.CausedBy(famine, CauseKind.Consequence);
            else if (ctx.InWar && world.Civilizations.TryGetValue(stub.CivId, out var warCiv)
                     && warCiv.WarDeclaredEvents.Values.FirstOrDefault() is { Value: > 0 } warEvt)
                outbreak = outbreak.CausedBy(warEvt, CauseKind.Consequence);
            else
                outbreak = outbreak.Natural(); // a chance outbreak with nothing in the civ's recent past behind it
            world.PushCause(stub.CivId, CauseCategory.Plague, outbreak.Id!.Value);
            pending.Add(outbreak);
            world.Settlements[coord] = stub with { IsInfected = true, InfectedSinceYear = year, InfectionEventId = outbreak.Id!.Value };
        }

        foreach (var coord in toRecover)
        {
            if (!world.Settlements.TryGetValue(coord, out var stub)) continue;
            world.Settlements[coord] = stub with { IsInfected = false, InfectedSinceYear = 0, InfectionEventId = default };
            pending.Add(new PendingEvent(EventType.DiseaseRecovered, coord, null,
                JsonSerializer.Serialize(new DiseaseRecoveredPayload(
                    stub.Population, year - stub.InfectedSinceYear)),
                CivId: stub.CivId.Value, SettlementName: stub.Name)
                .CausedBy(stub.InfectionEventId, CauseKind.Consequence));
        }
    }

    // ─── Annual wildlife attacks ──────────────────────────────────────────────

    /// <summary>
    /// Annual pass: each settlement has a chance of a wildlife raid proportional to its
    /// vulnerability (inverse of population). Large settlements can defend themselves.
    /// </summary>
    private void RunAnnualWildlifeAttacks(WorldState world, List<PendingEvent> pending)
    {
        int year = world.CurrentYear;
        foreach (var (coord, stub) in world.Settlements.ToList())
        {
            if (stub.Population <= 0) continue;

            var biome         = (BiomeType)world.TileGrid.GetTile(coord).BiomeType;
            int  biomeIdx     = (int)biome;
            float biomeMult   = (biomeIdx >= 0 && biomeIdx < _wildlifeRiskTable.Length)
                              ? _wildlifeRiskTable[biomeIdx]
                              : _simCfg.WildlifeRisk.DefaultRisk;
            float sizeDefense = Math.Min(1f, (float)stub.Population / _cfg.WildlifeDefensePopScale);
            float attackChance = _cfg.WildlifeAttackBaseChance * biomeMult * (1f - sizeDefense * 0.8f);
            float roll = WorldRng.FloatAt(world.WorldSeed, year, coord.X * 31 + coord.Y, 0, S.PopWildlife);
            if (roll >= attackChance) continue;

            int damage = Math.Max(1, (int)(stub.Population * _cfg.WildlifeAttackDamage * (1f - sizeDefense)));

            // Named characters at the settlement can defend, reducing casualties and taking wounds
            long defenderId = 0;
            string? defenderName = null;
            foreach (var e in world.GetEntitiesAt(coord))
            {
                if (e is not Tier1Character defender || !defender.IsAlive) continue;
                if (defender.CivId != stub.CivId) continue;

                var charCfg = _simCfg.Character;
                float defenseReduction = defender.Skills.Combat * charCfg.WildlifeCharDefenseReduction;
                damage = Math.Max(1, (int)(damage * (1f - defenseReduction)));
                int injury = Math.Max(1, (int)(charCfg.MaxHealth * charCfg.WildlifeCharInjuryFraction));
                defender.Health -= injury;
                defender.Skills  = defender.Skills with
                    { Combat = Math.Min(1f, defender.Skills.Combat + 0.01f) };
                defenderId   = defender.Id.Value;
                defenderName = defender.Identity.Name;
                break;
            }

            world.Settlements[coord] = stub with { Population = Math.Max(0, stub.Population - damage) };
            pending.Add(new PendingEvent(EventType.WildlifeRaid, coord, null,
                JsonSerializer.Serialize(new WildlifeRaidPayload(
                    stub.Population, damage, defenderId, defenderName)),
                CivId: stub.CivId.Value, SettlementName: stub.Name));
        }
    }

    // ─── Ruin decay ───────────────────────────────────────────────────────────

    private void RunAnnualRuinDecay(WorldState world)
    {
        var cfg = _cfg;
        int year = world.CurrentYear;
        var toRemove = new List<TileCoord>();

        foreach (var (tile, ruin) in world.Ruins)
        {
            int age = year - ruin.DestroyedYear;
            if (age < cfg.RuinDecayStartYears) continue;
            float roll = WorldRng.FloatAt(world.WorldSeed, world.CurrentYear, tile.X, tile.Y, S.PopRuinDecay);
            if (roll < cfg.RuinDecayChancePerYear)
                toRemove.Add(tile);
        }

        foreach (var tile in toRemove)
            world.Ruins.Remove(tile);
    }

    // ─── Helper ───────────────────────────────────────────────────────────────

    private static PendingEvent MakePopEvent(EventType type, SettlementStub stub, TileCoord tile, int newPop)
    {
        var payload = JsonSerializer.Serialize(new { oldPop = stub.Population, newPop });
        return new PendingEvent(type, tile, null, payload,
            CivId: stub.CivId.Value, SettlementName: stub.Name);
    }
}
