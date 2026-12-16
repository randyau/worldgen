using FluentAssertions;
using WorldEngine.Sim.Civilizations;
using WorldEngine.Sim.Commands;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.Events;
using WorldEngine.Sim.Simulation.Phases;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;
using Xunit;

namespace WorldEngine.Tests.Unit;

public class DeathAndGoalCompletionTests
{
    [Fact]
    public void DeathOutsideTheLifecycleChecks_IsStillMourned()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 11);
        var tile  = WorldGenTestHelpers.FindLandTile(world);
        var mourner = WorldGenTestHelpers.SpawnAt(world, tile, 1L);
        var victim  = WorldGenTestHelpers.SpawnAt(world, tile, 2L);
        mourner.Goals.Add(new GoalData { Type = GoalType.Bond, Object = GoalObject.Person, TargetEntityId = victim.Id });
        var phase = new CharacterBehaviorPhase(world.SimConfig);

        // As a beast encounter or lost expedition does: killed before the phase's own death checks.
        phase.KillCharacter(victim, world, "killed by a beast", new List<PendingEvent>());
        var pending = phase.Execute(world, tick: 1, isAnnualTick: false);

        pending.Should().Contain(e => e.Type == EventType.CharacterGrieved);
    }

    [Fact]
    public void FoundingACity_CompletesTheGoal()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 12);
        var tile  = WorldGenTestHelpers.FindLandTile(world);
        var founder = WorldGenTestHelpers.SpawnAt(world, tile, 1L);
        var goal = new GoalData { Type = GoalType.FoundCity, Priority = 0.9f };
        founder.Goals.Add(goal);

        CivTracker.Resolve(new EstablishSettlement(founder.Id, tile), world, new List<PendingEvent>());

        goal.IsComplete.Should().BeTrue();
    }
}
