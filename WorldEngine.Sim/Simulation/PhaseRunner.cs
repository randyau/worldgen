using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation.Phases;
using WorldEngine.Sim.Tiles.LocalScale;
using WorldEngine.Sim.World;

namespace WorldEngine.Sim.Simulation;

/// <summary>
/// Runs the 7 simulation phases in order each tick.
/// Phase 1 (Environmental) produces PendingEvents consumed by Phase 7 (EventGeneration).
/// All other phases are stubs in M1.
/// </summary>
public sealed class PhaseRunner
{
    private readonly SimConfig _config;
    private readonly EventStore _eventStore;
    private readonly EventCache _eventCache;
    private readonly EventGate _gate;
    private readonly EnvironmentalPhase _envPhase;
    private readonly EntityBehaviorPhase _entityPhase;
    private readonly CharacterBehaviorPhase  _charPhase;
    private readonly Tier2BehaviorPhase      _tier2Phase;
    private readonly PopulationDynamicsPhase _popPhase;
    private readonly ResourcePressurePhase   _pressurePhase;
    private readonly TerritoryPhase          _territoryPhase;
    private readonly Action<SimPhase>? _phaseObserver;
    private readonly List<PendingEvent> _injectedEvents = new();

    // Event write batching: accumulate events and write in bulk every N ticks
    private readonly List<(PendingEvent Pe, SimEvent Ev)> _pendingEventBatch = new();
    private long _ticksSinceLastWrite = 0;

    // Metrics: accumulates YTD counters; sampled once per year when metrics_enabled = true.
    private readonly MetricsAccumulator _metricsAcc = new();

    public PhaseRunner(
        SimConfig config,
        EventStore eventStore,
        EventCache eventCache,
        EventGate? gate = null,
        Action<SimPhase>? phaseObserver = null,
        BeastCatalog? beastCatalog = null)
    {
        _config        = config;
        _eventStore    = eventStore;
        _eventCache    = eventCache;
        // A loaded world already has history; its event types are not "first" again.
        foreach (var type in eventStore.GetRecordedTypes())
            eventCache.MarkSeen(type);
        _gate          = gate ?? new EventGate(config);
        _envPhase      = new EnvironmentalPhase(config);
        _entityPhase   = new EntityBehaviorPhase(
            beastCatalog ?? BeastCatalogLoader.LoadOrCreateDefault(),
            config.Beasts.StarvationHealthLoss);
        _charPhase     = new CharacterBehaviorPhase(config);
        _tier2Phase    = new Tier2BehaviorPhase(config);
        _popPhase       = new PopulationDynamicsPhase(config);
        _pressurePhase  = new ResourcePressurePhase(config);
        _territoryPhase = new TerritoryPhase(config);
        _phaseObserver  = phaseObserver;
    }

    /// <summary>
    /// Inject a pending event that will be processed by Phase 7 on the next RunTick call.
    /// Used by tests to simulate Phase 1 output without running the full environmental system.
    /// </summary>
    public void InjectPendingEvent(PendingEvent pending) => _injectedEvents.Add(pending);

    /// <summary>
    /// Writes one local-tile delta to <c>world.db</c> (M11 11.5). Passthrough to
    /// <see cref="EventStore.WriteLocalTileDelta"/> — SimLoop has no direct EventStore reference,
    /// same reason FlushPendingEvents lives here rather than on SimLoop.
    /// </summary>
    public void WriteLocalTileDelta(LocalTileDelta delta) => _eventStore.WriteLocalTileDelta(delta);

    /// <summary>
    /// Run a food audit against the current world state, capturing per-tile factor breakdowns
    /// for the settlements matched by <paramref name="sink"/>. Does NOT mutate world state.
    /// Called by Program.cs when <c>--audit-food</c> is specified, after the sim completes.
    /// The ResourcePressurePhase is re-invoked read-only-style: it writes to stub fields but
    /// since we're post-run the values are immediately discarded (world isn't ticked further).
    /// </summary>
    public void RunFoodAudit(WorldState world, FoodAuditSink sink)
        => _pressurePhase.Execute(world, world.CurrentTick, sink);

    public void RunTick(WorldState world)
    {
        bool isAnnualTick = world.CurrentSeason == Season.Spring
            && world.CurrentYear != world.LastAnnualTickYear;
        if (isAnnualTick)
            world.LastAnnualTickYear = world.CurrentYear;

        var pending = RunEnvironmentalPhase(world, isAnnualTick);
        pending.AddRange(_injectedEvents);
        _injectedEvents.Clear();

        RunPhaseStub(world, SimPhase.ResourceProduction);
        RunPopulationDynamicsPhase(world, pending, isAnnualTick);
        pending.AddRange(_pressurePhase.Execute(world, world.CurrentTick));
        RunEntityBehaviorPhase(world, pending, isAnnualTick);
        RunCharacterBehaviorPhase(world, pending, isAnnualTick);
        if (isAnnualTick)
        {
            KnowledgePropagationPhase.Execute(world, pending);
            CivTracker.RunAnnualDiplomacy(world, pending);
            pending.AddRange(_territoryPhase.Execute(world));
            ArtifactDecayPhase.Execute(world, pending, _config.Artifacts);
            EconomyPhase.RunAnnual(world, _config);
        }
        RunPhaseStub(world, SimPhase.ConflictResolution);
        RunEventGeneration(world, pending);

        // Sample world health metrics once per year, after all phases and event generation.
        // Must run AFTER RunEventGeneration so YTD event-type counters include this tick's events.
        if (isAnnualTick && _config.SimLoop.MetricsEnabled)
            MetricsCollector.Sample(world, _metricsAcc, _eventStore);

        // Rebuild pre-aggregated summary tables periodically so CivHistoryPanel has live data.
        // DECISION (M11 phase 0): each sub-builder does a full DELETE+rescan of the Events table
        // (no incremental/since-last-rebuild filtering), so cost scales with total historical
        // event count, not just events since the last rebuild — repeating that every 50 years
        // was the dominant driver of a ~3x tick-rate slowdown observed over a 10k-year profiling
        // run (see docs/phases/archive/m11_phase0_longrun_performance.md). Interval is config-driven so
        // headless runs that never call GetHistoryQuery() mid-run (Program.cs) can disable this
        // entirely (0 = never auto-rebuild) instead of paying for UI data nothing reads.
        int rebuildInterval = _config.SimLoop.SummaryRebuildIntervalYears;
        if (isAnnualTick && rebuildInterval > 0 && world.CurrentYear > 0 && world.CurrentYear % rebuildInterval == 0)
            _eventStore.BuildSummaries();

        world.CurrentTick++;
    }

    private List<PendingEvent> RunEnvironmentalPhase(WorldState world, bool isAnnualTick)
    {
        _phaseObserver?.Invoke(SimPhase.Environmental);
        var pending = new List<PendingEvent>();
        _envPhase.RunTick(world, pending, isAnnualTick);
        return pending;
    }

    private void RunPopulationDynamicsPhase(WorldState world, List<PendingEvent> pending, bool isAnnualTick)
    {
        _phaseObserver?.Invoke(SimPhase.PopulationDynamics);
        pending.AddRange(_popPhase.Execute(world, isAnnualTick));
    }

    private void RunEntityBehaviorPhase(WorldState world, List<PendingEvent> pending, bool isAnnualTick)
    {
        _phaseObserver?.Invoke(SimPhase.EntityBehavior);
        _entityPhase.RunTick(world, pending, isAnnualTick);
    }

    private void RunCharacterBehaviorPhase(WorldState world, List<PendingEvent> pending, bool isAnnualTick)
    {
        _phaseObserver?.Invoke(SimPhase.CharacterDecisions);
        pending.AddRange(_charPhase.Execute(world, world.CurrentTick, isAnnualTick));
        pending.AddRange(_tier2Phase.Execute(world, world.CurrentTick));
    }

    private void RunPhaseStub(WorldState world, SimPhase phase)
    {
        _phaseObserver?.Invoke(phase);
    }

    /// <summary>
    /// Extracts a single integer field value from a JSON payload string using fast string search.
    /// Returns 0 if the field is absent or unparseable.
    /// </summary>
    private static int ExtractIntFromJson(string json, string fieldName)
    {
        string marker = $"\"{fieldName}\":";
        int start = json.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return 0;
        start += marker.Length;
        // Skip any whitespace
        while (start < json.Length && json[start] == ' ') start++;
        int end = start;
        while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-')) end++;
        return int.TryParse(json.AsSpan(start, end - start), out int v) ? v : 0;
    }

    private static string GetEventDomain(EventType type) => (int)type switch
    {
        >= 1000 and < 2000 => "Environmental",
        >= 2000 and < 3000 => "Beast",
        >= 3000 and < 7000 => "Character",
        >= 9000            => "GodMode",
        _                  => "Unknown"
    };

    private void RunEventGeneration(WorldState world, List<PendingEvent> pending)
    {
        _phaseObserver?.Invoke(SimPhase.EventGeneration);
        if (pending.Count == 0) return;

        // Step 1: classify + gate
        var classifiedBatch = new List<(PendingEvent pe, SimEvent ev)>();
        foreach (var pe in pending)
        {
            // Update YTD metrics accumulator from raw pending events (before gating).
            // This ensures metrics are gate-independent — suppressed events still count.
            UpdateMetricsAccumulator(pe);

            bool isFirst = !_eventCache.ContainsType(pe.Type);
            var (tier, impact) = SignificanceClassifier.Classify(pe.Type, pe.PayloadJson, isFirst);
            // Anchors are cited as causes by later events, so they are kept whatever their tier.
            if (!_gate.ShouldRecord(pe.Type, tier, isGodMode: pe.IsCauseAnchor)) continue;
            // Mark now: the cache itself is only filled when the write batch flushes, many ticks on.
            _eventCache.MarkSeen(pe.Type);

            var ev = new SimEvent
            {
                Id               = pe.Id ?? world.ReserveEventId(),
                Type             = pe.Type,
                TypeName         = pe.Type.ToString(),
                Domain           = GetEventDomain(pe.Type),
                Year             = world.CurrentYear,
                Season           = world.CurrentSeason,
                Tick             = world.CurrentTick,
                Location         = pe.Location,
                TierInvolvement  = tier,
                VerbClass        = EventCatalog.Get(pe.Type).Verb,
                PopulationImpact = impact,
                IsFirstOfKind    = isFirst,
                IsGodMode        = (int)pe.Type >= 9000,
                ActorId          = pe.ActorId,
                ActorName        = pe.ActorName,
                CivId            = pe.CivId,
                SettlementName   = pe.SettlementName,
                PayloadJson      = pe.PayloadJson,
            };
            classifiedBatch.Add((pe, ev));
        }

        if (classifiedBatch.Count == 0) return;

        // Step 2: Accumulate events for batched writes, or write immediately if batching is disabled
        if (_config.SimLoop.EventWriteBatchIntervalTicks <= 0)
        {
            // Legacy mode: write immediately every tick
            ProcessBatch(world, classifiedBatch);
        }
        else
        {
            // Batching mode: accumulate events for bulk write
            _pendingEventBatch.AddRange(classifiedBatch);
            _ticksSinceLastWrite++;

            if (_ticksSinceLastWrite >= _config.SimLoop.EventWriteBatchIntervalTicks)
                FlushPendingEvents(world);
        }
    }

    /// <summary>
    /// Increments YTD metrics counters for events that drive balance-relevant aggregates.
    /// Called from RunEventGeneration before gate filtering so metrics are gate-independent.
    /// </summary>
    private void UpdateMetricsAccumulator(PendingEvent pe)
    {
        switch (pe.Type)
        {
            case EventType.SettlementFounded:    _metricsAcc.SettlementsFoundedYtd++;    break;
            case EventType.SettlementAbandoned:  _metricsAcc.SettlementsAbandonedYtd++; break;
            case EventType.SettlementConquered:
                _metricsAcc.SettlementsConqueredYtd++;
                // Population-level war deaths: surviving pop ≈ pre-conquest pop / 2,
                // so deaths ≈ surviving_pop. Extract "SurvivingPop" from the payload JSON.
                // Format: {"ConquererId":..., ..., "SurvivingPop":<int>}
                _metricsAcc.DeathsWarYtd += ExtractIntFromJson(pe.PayloadJson, "SurvivingPop");
                break;
            case EventType.WarDeclared:          _metricsAcc.WarsDeclaredYtd++;          break;
            case EventType.CivSplintered:        _metricsAcc.SecessionsYtd++;            break;
            case EventType.GoalFormed:           _metricsAcc.GoalsFormedYtd++;           break;
            case EventType.GoalResolved:         _metricsAcc.GoalsResolvedYtd++;         break;
            case EventType.ArtifactCreated:      _metricsAcc.ArtifactsCreatedYtd++;      break;
            case EventType.ArtifactDestroyed:    _metricsAcc.ArtifactsDestroyedYtd++;    break;
            case EventType.ArtifactTransferred:  _metricsAcc.ArtifactsTransferredYtd++;  break;
            case EventType.CharacterDied:
                // Extract cause from CharacterDeathPayload JSON.
                // DECISION: rather than deserializing the full payload (requires reflection on
                // an internal type), extract the "Cause" field via string search.
                // Format: {"CharacterId":..., "CharacterName":"...", "Cause":"<value>", "AgeSeason":...}
                _metricsAcc.IncrementDeathCauseFromJson(pe.PayloadJson);
                break;
            case EventType.WarEnded:
                // D5: use typed WarOutcome constants — no more "Outcome":null JSON sentinel.
                // Conquest is now "conquest"; all others ("truce", "surrender", "destruction") are non-conquest.
                if (pe.PayloadJson.Contains($"\"Outcome\":\"{WarOutcome.Conquest}\""))
                    _metricsAcc.WarsEndedConquestYtd++;
                else
                    _metricsAcc.WarsEndedTruceYtd++;
                break;
        }
    }

    /// <summary>
    /// Writes accumulated events to the database and clears the pending batch.
    /// Called periodically (based on EventWriteBatchIntervalTicks) or on explicit flush.
    /// </summary>
    public void FlushPendingEvents(WorldState world)
    {
        if (_pendingEventBatch.Count == 0)
        {
            _ticksSinceLastWrite = 0;
            return;
        }

        ProcessBatch(world, _pendingEventBatch);
        _pendingEventBatch.Clear();
        _ticksSinceLastWrite = 0;
    }

    private void ProcessBatch(WorldState world, List<(PendingEvent Pe, SimEvent Ev)> batch)
    {
        // Step 1: DB — single transaction writes events + causal edges + entity refs
        var inserted = _eventStore.BatchWriteAll(batch);

        // Step 2: Update OriginEventId on matching ActiveDisasters (WorldState mutation, no DB)
        UpdateActiveDisasterOrigins(world, batch, inserted);

        // Step 3: Cache (ALWAYS after DB)
        foreach (var ev in inserted)
            _eventCache.Add(ev);
    }

    private static void UpdateActiveDisasterOrigins(
        WorldState world,
        List<(PendingEvent pe, SimEvent ev)> batch,
        IReadOnlyList<SimEvent> inserted)
    {
        for (int i = 0; i < batch.Count && i < inserted.Count; i++)
        {
            var (pe, _) = batch[i];
            var realEv = inserted[i];

            // Drought events have no Location but track ActiveDroughts.
            if (pe.Type == EventType.DroughtBegan)
            {
                for (int d = 0; d < world.ActiveDroughts.Count; d++)
                {
                    if (world.ActiveDroughts[d].OriginEventId.Value == 0)
                    {
                        world.ActiveDroughts[d] = world.ActiveDroughts[d] with { OriginEventId = realEv.Id };
                        break;
                    }
                }
                continue;
            }

            if (pe.Location is not { } coord) continue;

            DisasterType? dType = pe.Type switch
            {
                EventType.VolcanicEruption   => DisasterType.VolcanicAsh,
                EventType.EarthquakeOccurred => DisasterType.SeismicDamage,
                EventType.WildfireOccurred   => DisasterType.Wildfire,
                EventType.FloodOccurred      => DisasterType.Flood,
                _                            => null
            };
            if (dType is null) continue;

            if (!world.ActiveTileDisasters.TryGetValue(coord, out var disasters)) continue;
            for (int d = 0; d < disasters.Count; d++)
            {
                if (disasters[d].Type == dType.Value && disasters[d].OriginEventId.Value == 0)
                {
                    disasters[d] = disasters[d] with { OriginEventId = realEv.Id };
                    break;
                }
            }
        }
    }
}
