using WorldEngine.Sim.Config;

namespace WorldEngine.Sim.Entities.Characters;

// MAP: Table of goals pursued by stepping toward GoalData.TargetTile; add new journey types here.
/// <summary>How a journey goal turns into movement.</summary>
/// <param name="Goal">Goal whose <see cref="GoalData.TargetTile"/> is the destination.</param>
/// <param name="Action">Action the step is scored as.</param>
/// <param name="CrossesShallowOcean">Whether the traveller may step onto shallow ocean.</param>
/// <param name="Drive">The character trait that weights the step.</param>
internal sealed record TravelGoal(
    GoalType Goal, ActionType Action, bool CrossesShallowOcean, Func<Tier1Character, float> Drive)
{
    /// <summary>Journey goals, in the order their candidate actions are scored.</summary>
    internal static readonly TravelGoal[] All =
    [
        new(GoalType.SeaVoyage,      ActionType.SeaVoyage,      true,  c => c.Personality.Ambition),
        new(GoalType.Pilgrimage,     ActionType.Pilgrimage,     false, c => c.Skills.Piety),
        new(GoalType.LandExpedition, ActionType.LandExpedition, false, c => c.Personality.Ambition),
    ];
}
