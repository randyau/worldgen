using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;

namespace WorldEngine.Sim.Civilizations;

/// <summary>What kind of hardship a ledger entry records.</summary>
public enum CauseCategory { Famine, WarLoss, Plague, RulerDeath, Disaster, ReligiousStrife }

/// <summary>One notable hardship: the event behind it, its category, and when it happened.</summary>
public readonly record struct CauseEntry(EventId Event, CauseCategory Category, float Weight, int Year);

// MAP: Per-civ bounded list of recent notable hardships that diffuse events cite as their cause.
/// <summary>
/// A civ's recent hardships, newest and strongest first in effect. Weights fade by age, so the
/// "top" entry is whatever is currently weighing on the civ most. Diffuse events (a war born of
/// pressure, a character's mood spiral) cite <see cref="Top"/> rather than guessing a single
/// cause after the fact. Plain data; saved with the civ.
/// </summary>
public sealed class CauseLedger
{
    private readonly List<CauseEntry> _entries = [];

    /// <summary>The stored entries, for saving and inspection.</summary>
    public IReadOnlyList<CauseEntry> Entries => _entries;

    /// <summary>Restores a saved entry without trimming.</summary>
    public void Restore(CauseEntry entry) => _entries.Add(entry);

    /// <summary>Records a hardship. Ignored when the event id is empty. Drops the weakest entry when over the limit.</summary>
    public void Push(EventId evt, CauseCategory category, int year, CauseLedgerConfig cfg)
    {
        if (evt.Value <= 0) return;
        _entries.Add(new CauseEntry(evt, category, cfg.BaseWeight, year));
        while (_entries.Count > cfg.MaxEntries)
        {
            int weakest = 0;
            for (int i = 1; i < _entries.Count; i++)
                if (Effective(_entries[i], year, cfg) < Effective(_entries[weakest], year, cfg)) weakest = i;
            _entries.RemoveAt(weakest);
        }
    }

    /// <summary>
    /// The event currently weighing most on the civ among <paramref name="categories"/> (any when none given),
    /// or the default id when nothing in range has faded in. Ties go to the more recent entry.
    /// </summary>
    public EventId Top(int year, CauseLedgerConfig cfg, params CauseCategory[] categories)
    {
        CauseEntry? best = null;
        float bestWeight = cfg.MinWeight;
        foreach (var e in _entries)
        {
            if (categories.Length > 0 && Array.IndexOf(categories, e.Category) < 0) continue;
            float w = Effective(e, year, cfg);
            if (w < bestWeight) continue;
            if (best is null || w > bestWeight || e.Year >= best.Value.Year) { best = e; bestWeight = w; }
        }
        return best?.Event ?? default;
    }

    private static float Effective(CauseEntry e, int year, CauseLedgerConfig cfg) =>
        e.Weight * MathF.Pow(cfg.YearlyFade, Math.Max(0, year - e.Year));
}
