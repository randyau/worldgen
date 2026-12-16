namespace WorldEngine.Sim.Persistence;

/// <summary>
/// One row of the <c>yearly_metrics</c> table. Mutable class with settable properties
/// so Dapper can materialize it from SQLite query results (SQLite returns INTEGER as Int64
/// and REAL as Double; Dapper requires a matching default constructor for property-based
/// deserialization).
/// Written by <see cref="WorldEngine.Sim.Simulation.MetricsCollector"/> once per in-game year.
/// </summary>
public sealed class YearlyMetricsRow
{
    // Each property is a yearly_metrics column (see YearlyMetricsSchema). Initial values
    // are what rows written before a column existed read back as.
    public int   Year                    { get; set; }
    public int   WorldPopulation         { get; set; }
    public int   ActiveCivs              { get; set; }
    public int   CollapsedCivs           { get; set; }
    public int   SettlementsTotal        { get; set; }
    public int   SettlementsFoundedYtd   { get; set; }
    public int   SettlementsAbandonedYtd { get; set; }
    public int   SettlementsConqueredYtd { get; set; }
    public int   DeathsStarvation        { get; set; }
    public int   DeathsDisease           { get; set; }
    public int   DeathsWar               { get; set; }
    public int   DeathsOther             { get; set; }
    public float MeanFoodRatio           { get; set; } = 1f;
    public float MinFoodRatio            { get; set; } = 1f;
    public int   SettlementsInShortage   { get; set; }
    public int   SettlementsInCrisis     { get; set; }
    public int   ActiveDiseases          { get; set; }
    public int   WarsActive              { get; set; }
    public int   WarsDeclaredYtd         { get; set; }
    public int   WarsEndedTruceYtd       { get; set; }
    public int   WarsEndedConquestYtd    { get; set; }
    public int   Tier1Count              { get; set; }
    public int   Tier2Count              { get; set; }
    public int   GoalsFormedYtd          { get; set; }
    public int   GoalsResolvedYtd        { get; set; }
    public float MeanWellbeing           { get; set; }
    /// <summary>Maximum number of cities (settlements + colonies) owned by any single active civ this year.</summary>
    public int   MaxCitiesPerCivActual   { get; set; }
    /// <summary>Mean cities per active civ this year (settlements_total / active_civs).</summary>
    public float MeanCitiesPerCiv        { get; set; }
    /// <summary>Number of secession events this year (new civs splintered from parent).</summary>
    public int   SecessionsYtd           { get; set; }
    /// <summary>Mean unrest across all settlements this year (0=content, 1=fully rebellious).</summary>
    public float MeanUnrest              { get; set; }
    /// <summary>Distinct civ pairs whose territory tiles share an edge this year (territorial contact).</summary>
    public int   CivBorderPairs          { get; set; }

    // ── Artifact metrics ──────────────────────────────────────────────────────
    /// <summary>ArtifactCreated events this year (all origins: masterwork, battle, heroic_death).</summary>
    public int   ArtifactsCreatedYtd     { get; set; }
    /// <summary>ArtifactDestroyed events this year.</summary>
    public int   ArtifactsDestroyedYtd   { get; set; }
    /// <summary>ArtifactTransferred events this year (inheritance + conquest + claim).</summary>
    public int   ArtifactsTransferredYtd { get; set; }
    /// <summary>Living (non-destroyed) artifact count sampled at year-end. Key overflow indicator.</summary>
    public int   LivingArtifacts         { get; set; }
    /// <summary>Ownerless (Lost) non-destroyed artifact count sampled at year-end.</summary>
    public int   LostArtifacts           { get; set; }
    /// <summary>Living artifacts divided by settlement count. Headline overflow metric; calibrate after first sweep.</summary>
    public float ArtifactsPerSettlement  { get; set; }
}
