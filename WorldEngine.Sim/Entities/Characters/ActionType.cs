namespace WorldEngine.Sim.Entities.Characters;

/// <summary>
/// The kinds of action <see cref="UtilityScorer"/> ranks. The <c>[utility_affinity]</c> config
/// tables name these in snake_case (HuntBeast is "hunt_beast").
/// </summary>
internal enum ActionType
{
    Rest, Travel, Establish, Ally, Negotiate, Rivalry, War, Raid, Create, Flee,
    BuildImprovement, FoundCity, HuntBeast, SeaVoyage, Marry, GrantAid, ForgiveDebt, Placate, Defect,
    ContributeToTreasury, WithdrawFromTreasury,
    Pilgrimage,
    LandExpedition
}
