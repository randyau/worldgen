namespace WorldEngine.Sim.Simulation;

/// <summary>
/// Central registry of RNG salt constants used by WorldRng.Next() calls throughout the sim.
/// Salts are partitioned by phase so they can never collide across phases.
/// When adding a new salt: pick the next unused integer in the block assigned to your phase.
///
/// Block layout:
///   100–199  EntityBehaviorPhase
///   300–399  EntityBehaviorPhase (beast reproduction)
///   800–809  CharacterBehaviorPhase (combat)
///   810–819  PopulationDynamicsPhase (disease)
///   820–829  PopulationDynamicsPhase (wildlife)
///   830–839  PopulationDynamicsPhase (crystallisation)
///   900–909  Tier2BehaviorPhase (general/artisan)
///   910–919  Tier2BehaviorPhase (scholar)
///   920–929  Tier2BehaviorPhase (merchant)
///   930–939  Tier2BehaviorPhase (physician / notable/exceptional rolls)
///  1000–1099 CharacterBehaviorPhase (civ-birth, grief)
///  1100–1199 CharacterBehaviorPhase (disease)
///  3000–3099 CharacterBehaviorPhase (artwork)
///  4000–4099 ArtifactNameGenerator (name epithets/nouns — see ArtifactNameGenerator.cs)
///  5000–5099 Artifact lifecycle — battle forge, heroic-death forge, death inheritance
///  6000–6099 CharacterBehaviorPhase (M13 family — childbirth)
///   940–949  Tier2BehaviorPhase (M14 14.2 — caravan interception/disaster/piracy rolls;
///            943 reserved for M14 14.4 guild formation)
///  7000–7099 CharacterBehaviorPhase (M15 religion — founding naming, conversion, schism)
/// </summary>
internal static class SimRngSalts
{
    // EntityBehaviorPhase — reproduction & emergence
    public const int BeastReproduction = 300;
    public const int BeastEmergeTile   = 301;

    // CharacterBehaviorPhase — combat / beast encounter
    public const int CharBeastEncounter  = 800;

    // PopulationDynamicsPhase — disease
    public const int PopDiseaseOutbreak  = 810;
    public const int PopDiseaseSpread    = 811;
    public const int PopDiseaseRecovery  = 812;

    // PopulationDynamicsPhase — wildlife
    public const int PopWildlife         = 820;

    // PopulationDynamicsPhase — Tier2 crystallisation
    public const int PopCrystallise      = 830;
    public const int PopCrystalliseName  = 832;

    // PopulationDynamicsPhase — ruin weathering decay
    public const int PopRuinDecay        = 831;

    // Tier2BehaviorPhase
    public const int T2General      = 900;  // crystallization + artisan notable roll
    public const int T2ArtisanExcep = 901;  // artisan exceptional (masterwork) roll
    public const int T2Scholar      = 910;
    public const int T2ScholarExcep = 911;  // scholar exceptional roll
    public const int T2Merchant     = 920;
    public const int T2MerchantExcep = 921; // merchant exceptional roll
    public const int T2Physician    = 930;  // physician notable roll
    public const int T2PhysicianExcep = 931; // physician exceptional roll

    // Tier2BehaviorPhase — M14 14.2 caravan in-transit risk rolls, each rolled once at arrival
    // resolution (see EconomyConfig.CaravanInterceptionChance/CaravanDisasterChance/CaravanPiracyChance).
    public const int CaravanInterception = 940;
    public const int CaravanDisaster     = 941;
    public const int CaravanPiracy       = 942;

    // CharacterBehaviorPhase — civ-born, grief
    public const int CharCivBirth        = 1000;

    // CharacterBehaviorPhase — disease exposure / recovery
    public const int CharDiseaseExposure = 1100;
    public const int CharDiseaseRecovery = 1101;

    // CharacterBehaviorPhase — artwork
    public const int CharArtType         = 3001;

    // Artifact lifecycle — battle/heroic-death forge; death-inheritance roll
    // 4000–4099 reserved for ArtifactNameGenerator (defined inline in that class)
    public const int ArtifactBattleForge      = 5000; // decisive battle victory forge roll
    public const int ArtifactHeroicDeath      = 5001; // legendary character combat-death forge roll
    public const int ArtifactDeathInheritance = 5002; // per-artifact roll: Lost vs inherited
    public const int ArtifactDecay            = 5003; // per-artifact annual decay (lost-to-history) roll
    public const int ArtifactCategoryPick     = 5004; // CreatedGoodTaxonomy.PickCategory weighted roll (masterwork)
    public const int ArtifactBattleCategory   = 5005; // battle-forged weighted category roll (G-2)
    public const int ArtifactHeroicCategory   = 5006; // heroic-death weighted category roll (G-2)

    // CharacterBehaviorPhase — M13 family: annual childbirth roll for married couples
    public const int CharFamilyBirth          = 6000;

    // Tier2BehaviorPhase — M14 14.4 guild formation (currently deterministic Wealth-threshold
    // trigger, not RNG-gated, but a salt is reserved here per CLAUDE.md's named-salt convention in
    // case a probabilistic component is added during 14.5 calibration).
    public const int T2GuildFormation    = 943;

    // CharacterBehaviorPhase — M15 religion founding: archetype deity-name + name-template roll
    public const int ReligionDeityName     = 7000;
    public const int ReligionNameTemplate  = 7001;

    // CharacterBehaviorPhase — M15 15.1 religion conversion: per-character-per-year roll
    public const int ReligionConversionRoll = 7002;

    // CharacterBehaviorPhase — M15 15.2 religion schism: per-org-per-year roll
    public const int ReligionSchismRoll = 7003;

    // CharacterBehaviorPhase — M15 15.3 heresy/persecution: per-heretic-per-year rolls
    public const int PersecutionHitRoll    = 7004;
    public const int PersecutionOutcomeRoll = 7005;

    // CharacterBehaviorPhase — M17 17.0 land expeditions: per-character-per-tick lost roll
    public const int LandExpeditionLostRoll = 7006;

    // CharacterBehaviorPhase — M17 17.2 ruin artifact discovery: per-character-per-tick roll
    public const int RuinDiscoveryRoll = 7007;
}
