namespace WorldEngine.Sim.Config;

/// <summary>M17.5 — the per-civ cause ledger: a short, fading list of notable hardships that
/// diffuse events (a war from pressure, a mood spiral, an outbreak in hard times) cite as their cause.</summary>
public class CauseLedgerConfig
{
    public int   MaxEntries { get; set; } = 8;     // entries kept per civ; the weakest is dropped when full
    public float YearlyFade { get; set; } = 0.85f; // weight multiplier per year of age
    public float MinWeight  { get; set; } = 0.15f; // an entry weaker than this has faded out and is never cited
    public float BaseWeight { get; set; } = 1.0f;  // weight of a freshly pushed entry
}
