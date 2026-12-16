using WorldEngine.Sim.Entities.Characters;
using WorldEngine.Sim.World;
using WorldEngine.Tests.Helpers;

namespace WorldEngine.Tests.Unit;

public class GoalPriorityTests
{
    [Fact]
    public void PartlyFinishedGoal_KeepsTheSamePriority_FromTickToTick()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 13);
        var tile  = WorldGenTestHelpers.FindLandTile(world);
        var character = WorldGenTestHelpers.SpawnAt(world, tile, 1L);
        character.Goals.Clear();
        var goal = new GoalData { Type = GoalType.Create, Priority = 0.8f, Progress = 0.5f };
        character.Goals.Add(goal);

        var pending = new List<PendingEvent>();
        for (int tick = 1; tick <= 3; tick++)
            GoalManager.UpdateGoals(character, world, tick, world.SimConfig.Character, pending);

        goal.Priority.Should().BeApproximately(0.4f, 0.0001f);
    }
}
