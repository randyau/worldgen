namespace WorldEngine.Sim.Config;

public sealed class ExpeditionConfig
{
    /// <summary>Master toggle. When false, no LandExpedition goals are ever seeded or scored.</summary>
    public bool LandExpeditionsEnabled { get; set; } = true;

    /// <summary>Max land tiles a BFS from the settlement may search (beyond the local frontier
    /// radius) to find a distant unclaimed, fertile tile on the same landmass.</summary>
    public int MaxExpeditionTiles { get; set; } = 60;

    /// <summary>Probability per tick, while a LandExpedition is in transit, that the character is
    /// lost (killed) rather than taking their next step.</summary>
    public float LostChancePerTick { get; set; } = 0.01f;
}
