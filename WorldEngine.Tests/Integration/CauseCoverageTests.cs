using FluentAssertions;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Beasts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Simulation;
using WorldEngine.Sim.World;
using WorldEngine.Sim.WorldGen;
using WorldEngine.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// M17.5: every recorded event cites its cause unless its type is a declared root
/// (<see cref="CausePolicy"/>). Types whose emit sites do not pass a cause yet are listed in
/// <see cref="NotYetWired"/>; the list can only shrink. Wiring a type without removing it here
/// fails this test too, so the list never hides finished work.
/// </summary>
public sealed class CauseCoverageTests(ITestOutputHelper output)
{
    private static readonly int[] Seeds = [42, 777];
    private const int Years = 100;

    /// <summary>
    /// Event types still emitted without a cause. Remove a type the moment its sites are wired.
    /// The list is written out, not computed, so a new event type is not on it and fails here
    /// until it either cites a cause or is declared a root in <see cref="CausePolicy"/>.
    /// </summary>
    private static readonly HashSet<EventType> NotYetWired =
    [
        EventType.TerritoryLost,
        EventType.BeastAwakened,
        EventType.BeastDied,
        EventType.BeastSlain,
        EventType.BeastEncountered,
        EventType.BeastAttackedChar,
        EventType.CharacterBorn,
        EventType.CharacterMarried,
        EventType.CharacterExiled,
        EventType.CharacterFlourishing,
        EventType.CharacterSpiraling,
        EventType.AllianceFormed,
        EventType.AllianceBroken,
        EventType.WarDeclared,
        EventType.RivalryFormed,
        EventType.Negotiated,
        EventType.ArtworkCreated,
        EventType.GoalFormed,
        EventType.GoalResolved,
        EventType.DebtIncurred,
        EventType.DebtForgiven,
        EventType.RivalryPlacated,
        EventType.CharacterDefected,
        EventType.RivalsReconciled,
        EventType.RivalryEscalatedToFeud,
        EventType.CharacterEstranged,
        EventType.OathBroken,
        EventType.CivilizationFounded,
        EventType.CivilizationCollapsed,
        EventType.SettlementFounded,
        EventType.SettlementDestroyed,
        EventType.SettlementStraining,
        EventType.TerritoryExpanded,
        EventType.ImprovementBuilt,
        EventType.CivTraitAcquired,
        EventType.CivSplintered,
        EventType.SettlementGrew,
        EventType.SettlementShrank,
        EventType.DiseaseOutbreak,
        EventType.WildlifeRaid,
        EventType.SuccessionCrisis,
        EventType.AppointedToRole,
        EventType.MerchantTradeCompleted,
        EventType.ScholarDiscovery,
        EventType.PhysicianHealed,
        EventType.CharacterCrystallized,
        EventType.ArtisanCrafted,
        EventType.TradePaid,
        EventType.TradeRouteFormed,
        EventType.TradeRouteSevered,
        EventType.CaravanRaided,
        EventType.ArtifactPurchased,
        EventType.GuildFormed,
        EventType.TreasuryContribution,
        EventType.TreasuryWithdrawal,
        EventType.TreasuryInsolvent,
        EventType.ArtifactCreated,
        EventType.ArtifactDestroyed,
        EventType.ArtifactTransferred,
        EventType.ArtifactDiscovered,
        EventType.ReligionFounded,
        EventType.ReligionExtinct,
        EventType.CharacterConvertedReligion,
        EventType.ReligionSchism,
        EventType.PersecutionOccurred,
        EventType.PilgrimageEmbarked,
        EventType.PilgrimageCompleted,
        EventType.EmissaryDispatched,
        EventType.EmissaryLost,
        EventType.ReligiousEmissaryArrived,
        EventType.CivIntelGathered,
        EventType.SeaVoyageEmbarked,
        EventType.SeaVoyageCompleted,
        EventType.LandExpeditionEmbarked,
        EventType.LandExpeditionCompleted,
        EventType.LandExpeditionLost,
        EventType.AncestryFirstContact,
        EventType.SpeciesFirstEncountered
    ];

    /// <summary>Types wired at some sites but not others; exempt from both checks, with the reason.</summary>
    private static readonly Dictionary<EventType, string> PartlyWired = new()
    {
        [EventType.SettlementAbandoned] = "only an infected settlement cites its outbreak; starvation and war abandonments need the cause ledger (Phase 3)",
        [EventType.CharacterDied] = "only old-age deaths are marked Natural; deaths from wounds, disease, starvation, winter and expeditions need the event that harmed the character (Phase 2)",
        [EventType.BattleOccurred] = "war campaign battles cite their declaration; raids by a single character still need the raid's own cause (Phase 2)"
    };

    [Fact]
    public void EveryRecordedEvent_HasACause_ExceptRootsAndTypesNotYetWired()
    {
        var totals = new Dictionary<string, (long Total, long Caused)>();
        foreach (int seed in Seeds)
            foreach (var row in RunSim(seed))
            {
                var (t, c) = totals.GetValueOrDefault(row.TypeName);
                totals[row.TypeName] = (t + row.Total, c + row.Caused);
            }

        foreach (var (name, (total, caused)) in totals.OrderByDescending(kv => kv.Value.Total - kv.Value.Caused))
            if (total > caused) output.WriteLine($"UNCAUSED {name} {total - caused}/{total}");

        var failures = new List<string>();
        foreach (var (name, (total, caused)) in totals)
        {
            if (!Enum.TryParse<EventType>(name, out var type)) continue;
            long uncaused = total - caused;

            if (PartlyWired.ContainsKey(type)) continue;
            if (CausePolicy.IsRoot(type))
            {
                if (caused > 0)
                    failures.Add($"{type} is a root but {caused} of its events cite a cause; drop it from CausePolicy");
            }
            else if (NotYetWired.Contains(type))
            {
                if (uncaused == 0)
                    failures.Add($"{type} is fully covered ({total} events); remove it from NotYetWired");
            }
            else if (uncaused > 0)
            {
                failures.Add($"{type}: {uncaused} of {total} events have no cause");
            }
        }

        foreach (var f in failures) output.WriteLine("FAILURE " + f);
        failures.Should().BeEmpty("every event must name its cause, or its type must be a declared root");
    }

    private static IReadOnlyList<CauseCoverageRow> RunSim(int seed)
    {
        IdGenerator.ResetForTests();
        var cfg    = new WorldConfig { Seed = seed, WidthKm = 1000, HeightKm = 800, TileWidthKm = 10 };
        var simCfg = TestSimConfig.Default();
        var world  = new WorldGenPipeline().RunFullAsync(cfg, simCfg).GetAwaiter().GetResult();

        using var eventStore = new EventStore(":memory:");
        var beastCatalog = BeastCatalogLoader.LoadOrCreateDefault();
        var phaseRunner  = new PhaseRunner(simCfg, eventStore, new EventCache(simCfg.Events.RecentEventCacheSize),
            new EventGate(simCfg), beastCatalog: beastCatalog);

        foreach (var pe in BeastSpawner.SpawnAll(world, beastCatalog)) phaseRunner.InjectPendingEvent(pe);
        foreach (var pe in CharacterSpawner.SpawnAll(world, simCfg))   phaseRunner.InjectPendingEvent(pe);
        foreach (var pe in Tier2Spawner.SpawnAll(world, simCfg))       phaseRunner.InjectPendingEvent(pe);

        var simLoop = new SimLoop(world, new CommandQueue(), new StateCache(), phaseRunner,
            new SnapshotBuilder(), simCfg, new EventCache(simCfg.Events.RecentEventCacheSize));
        simLoop.RunSynchronous(Years * simCfg.SimLoop.TicksPerYear);
        phaseRunner.FlushPendingEvents(world);

        return eventStore.CauseCoverage();
    }
}
