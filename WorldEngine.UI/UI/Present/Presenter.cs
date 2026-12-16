using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Artifacts;
using WorldEngine.Sim.Entities.Characters;
using WorldEngine.UI.UI.Selection;

namespace WorldEngine.UI.UI.Present;

// MAP: The single formatting authority — sim data/enums to display strings, no Myra reference.
/// <summary>
/// Converts sim data to display strings for every panel and the event log (framework §8.1,
/// P7). No panel formats sim internals itself; unit thresholds and enum→prose mappings live
/// here so they can be retuned in one place. Instance-based (not static) as a localization seam.
/// </summary>
// MOD SEAM: localizable via Presenter — swap the instance for a localized one later.
public sealed class Presenter
{
    // ── Names ────────────────────────────────────────────────────────────────

    /// <summary>Roman numeral for a name ordinal (e.g. "Robert III"). Falls back to Arabic past XX.</summary>
    public string ToRoman(int n)
    {
        if (n <= 0 || n > 20) return n.ToString();
        string[] ones = { "", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX" };
        string[] tens = { "", "X", "XX" };
        return tens[n / 10] + ones[n % 10];
    }

    // ── Enum names ───────────────────────────────────────────────────────────

    /// <summary>A PascalCase identifier as words: "RaiseMorale" becomes "Raise morale".</summary>
    public static string Words(string identifier) => string.Concat(identifier.Select((ch, i) =>
        char.IsUpper(ch) && i > 0 ? " " + char.ToLowerInvariant(ch) : ch.ToString()));

    // ── Ages ─────────────────────────────────────────────────────────────────

    /// <summary>Sim ticks in one year; set from config when a world starts.</summary>
    public static int TicksPerYear { get; set; } = new Sim.Config.SimLoopConfig().TicksPerYear;

    /// <summary>An age held in sim ticks, as years.</summary>
    public static string Age(long ticks) => $"{ticks / TicksPerYear} yrs";

    // ── Units (moved from TileInspectorPanel) ───────────────────────────────

    /// <summary>Raw 0–255 temperature byte to Celsius.</summary>
    public float TempC(byte raw) => raw * (100f / 255f) - 50f;

    /// <summary>Raw 0–255 temperature byte to Fahrenheit.</summary>
    public float TempF(byte raw) => TempC(raw) * 9f / 5f + 32f;

    /// <summary>Float-precision variant of <see cref="TempC(byte)"/> (same 0–255 scale, e.g. <c>EffectiveTemperature</c>).</summary>
    public float TempC(float raw) => raw * (100f / 255f) - 50f;

    /// <summary>Float-precision variant of <see cref="TempF(byte)"/>.</summary>
    public float TempF(float raw) => TempC(raw) * 9f / 5f + 32f;

    /// <summary>Raw signed temperature delta byte to Celsius delta.</summary>
    public float TempDeltaC(float rawDelta) => rawDelta * (100f / 255f);

    /// <summary>Raw 0–255 elevation byte to a relative label.</summary>
    public string Elevation(byte raw) => raw switch
    {
        < 40  => "Deep",
        < 90  => "Low",
        < 160 => "Mid",
        < 210 => "High",
        _     => "Peak"
    };

    /// <summary>Raw 0–255 moisture byte to a human label.</summary>
    public string Moisture(byte raw) => raw switch
    {
        < 60  => "Arid",
        < 130 => "Moderate",
        < 190 => "Humid",
        _     => "Saturated"
    };

    /// <summary>Raw 0–255 fertility byte to a human label.</summary>
    public string Fertility(byte raw) => raw switch
    {
        < 60  => "Poor",
        < 130 => "Fair",
        < 190 => "Good",
        _     => "Rich"
    };

    /// <summary>Raw 0–255 magic intensity byte to a human label.</summary>
    public string MagicIntensity(byte raw) => raw switch
    {
        < 20  => "None",
        < 80  => "Faint",
        < 160 => "Present",
        _     => "Strong"
    };

    // ── Qualitative labels (moved from TileInspectorPanel / CharacterWatchPanel) ─────────────

    /// <summary>Settlement health 0–100 to Good/Struggling/Critical.</summary>
    public string Health(int health) => health switch
    {
        >= 70 => "Good",
        >= 40 => "Struggling",
        _     => "Critical"
    };

    /// <summary>Character wellbeing -1..1 to Flourishing…Spiraling.</summary>
    public string Wellbeing(float wellbeing) => wellbeing switch
    {
        >= 0.7f  => "Flourishing",
        >= 0.3f  => "Content",
        >= -0.3f => "Neutral",
        >= -0.7f => "Distressed",
        _        => "Spiraling"
    };

    /// <summary>Settlement resource store amount to well-stocked/adequate/bare (food/water) or abundant/moderate/scarce (other).</summary>
    public string Store(string resource, float amount) => resource is "food" or "water"
        ? (amount >= 2f ? "well-stocked" : amount >= 0.5f ? "adequate" : "bare")
        : (amount >= 10f ? "abundant" : amount >= 2f ? "moderate" : "scarce");

    // ── Enums → prose ────────────────────────────────────────────────────────

    /// <summary>Short verb phrase for an event type, e.g. "declared war" (moved from EventLogPanel.ShortEventDesc).</summary>
    public string EventVerbPhrase(EventType type) => type switch
    {
        EventType.CharacterBorn            => "born",
        EventType.CharacterDied            => "died",
        EventType.CharacterMarried         => "married",
        EventType.CharacterExiled          => "exiled",
        EventType.CharacterGrieved         => "grieving",
        EventType.CharacterFlourishing     => "flourishing",
        EventType.CharacterSpiraling       => "spiraling",
        EventType.WarDeclared              => "declared war",
        EventType.WarEnded                 => "war ended",
        EventType.AllianceFormed           => "alliance formed",
        EventType.AllianceBroken           => "alliance broken",
        EventType.RivalryFormed            => "rivalry formed",
        EventType.BattleOccurred           => "battle",
        EventType.SettlementFounded        => "settlement founded",
        EventType.SettlementConquered      => "settlement conquered",
        EventType.SettlementDestroyed      => "settlement destroyed",
        EventType.SettlementAbandoned      => "settlement abandoned",
        EventType.SettlementStraining      => "settlement straining",
        EventType.SettlementGrew           => "settlement grew",
        EventType.SettlementShrank         => "settlement shrank",
        EventType.CivilizationFounded      => "civilization founded",
        EventType.CivilizationCollapsed    => "civilization collapsed",
        EventType.CivSplintered            => "civilization splintered",
        EventType.CivTraitAcquired         => "cultural trait acquired",
        EventType.TerritoryExpanded        => "territory expanded",
        EventType.TerritoryLost            => "territory lost",
        EventType.ImprovementBuilt         => "improvement built",
        EventType.GoalFormed               => "goal set",
        EventType.GoalResolved             => "goal achieved",
        EventType.ArtworkCreated           => "artwork created",
        EventType.ArtisanCrafted           => "crafted",
        EventType.ScholarDiscovery         => "discovery made",
        EventType.MerchantTradeCompleted   => "trade completed",
        EventType.TradePaid                => "paid for goods",
        EventType.TradeRouteFormed         => "trade route formed",
        EventType.TradeRouteSevered        => "trade route severed",
        EventType.CaravanRaided            => "caravan lost in transit",
        EventType.ArtifactPurchased        => "artifact purchased",
        EventType.GuildFormed              => "guild formed",
        EventType.TreasuryContribution     => "contributed to treasury",
        EventType.TreasuryWithdrawal       => "withdrew from treasury",
        EventType.TreasuryInsolvent        => "treasury insolvent",
        EventType.WarReparationsPaid       => "war reparations paid",
        EventType.GuildLeadershipTransferred => "guild leadership transferred",
        EventType.ReligiousLeadershipTransferred => "religious leadership transferred",
        EventType.CharacterConvertedReligion => "converted religion",
        EventType.ReligionSchism          => "religion schism",
        EventType.PersecutionOccurred     => "persecuted for heresy",
        EventType.PilgrimageEmbarked      => "embarked on pilgrimage",
        EventType.PilgrimageCompleted     => "completed pilgrimage",
        EventType.PhysicianHealed          => "healed",
        EventType.CharacterCrystallized    => "crystallized",
        EventType.DiseaseOutbreak          => "disease outbreak",
        EventType.DiseaseRecovered         => "disease cleared",
        EventType.DroughtBegan             => "drought began",
        EventType.DroughtEnded             => "drought ended",
        EventType.WildlifeRaid             => "wildlife raid",
        EventType.SuccessionOccurred       => "succession",
        EventType.SuccessionCrisis         => "succession crisis",
        EventType.AppointedToRole          => "appointed",
        EventType.DismissedFromRole        => "dismissed",
        EventType.ArtifactCreated          => "artifact created",
        EventType.ArtifactDestroyed        => "artifact destroyed",
        EventType.ArtifactTransferred      => "artifact transferred",
        EventType.ReligionFounded          => "religion founded",
        EventType.ReligionExtinct          => "religion went extinct",
        EventType.EmissaryDispatched       => "emissary dispatched",
        EventType.EmissaryLost             => "emissary lost",
        EventType.ReligiousEmissaryArrived => "religious emissary arrived",
        EventType.CivIntelGathered         => "intelligence gathered",
        EventType.VolcanicEruption         => "volcanic eruption",
        EventType.EarthquakeOccurred       => "earthquake",
        EventType.WildfireOccurred         => "wildfire",
        EventType.FloodOccurred            => "flood",
        EventType.SeaLevelChanged          => "sea level changed",
        EventType.BiomeChanged             => "biome changed",
        EventType.ClimateShifted           => "climate shifted",
        EventType.ResourceRecovered        => "resource recovered",
        EventType.ImprovementDestroyed       => "improvement destroyed",
        EventType.SettlementDamagedByDisaster => "damaged by disaster",
        EventType.BlightBegan                 => "struck by blight",
        EventType.HarshWinterBegan            => "harsh winter began",
        EventType.BeastSpawned             => "beast spawned",
        EventType.BeastAwakened            => "beast awakened",
        EventType.BeastDied                => "beast died",
        EventType.BeastSlain               => "beast slain",
        EventType.BeastReproduced          => "beast reproduced",
        EventType.BeastEncountered         => "beast encountered",
        EventType.BeastAttackedChar        => "attacked by beast",
        EventType.GodModeArtifactPlaced    => "✦ artifact placed",
        EventType.GodModeDisasterTriggered => "✦ disaster triggered",
        EventType.GodModeEntitySpawned     => "✦ entity spawned",
        EventType.GodModeCharacterCreated  => "✦ character created",
        EventType.GodModeCharacterNudged   => "✦ character nudged",
        EventType.GodModeCivilizationForced => "✦ civilization forced",
        EventType.SeaVoyageEmbarked        => "set sail",
        EventType.SeaVoyageCompleted       => "made landfall",
        EventType.LandExpeditionEmbarked   => "set out on an expedition",
        EventType.LandExpeditionCompleted  => "reached distant land",
        EventType.LandExpeditionLost       => "lost on expedition",
        EventType.AncestryFirstContact     => "first contact",
        EventType.SpeciesFirstEncountered  => "first sighting",
        EventType.RivalsReconciled         => "rivals reconciled",
        EventType.CharacterEstranged       => "estranged",
        EventType.OathBroken               => "oath broken",
        EventType.RivalryEscalatedToFeud   => "rivalry became a feud",
        EventType.RivalryPlacated          => "rivalry placated",
        EventType.CharacterDefected        => "defected",
        EventType.DebtIncurred             => "incurred a debt",
        EventType.DebtForgiven             => "debt forgiven",
        EventType.ArtifactDiscovered       => "discovered in the ruins",
        _                                   => Words(type.ToString()).ToLowerInvariant()
    };

    /// <summary>Sentence-case label for an event in a character's life, e.g. "Declared war".</summary>
    public string LifeEventLabel(EventType type) => type switch
    {
        EventType.CharacterBorn           => "Born",
        EventType.CharacterDied           => "Died",
        EventType.CharacterMarried        => "Married",
        EventType.CharacterExiled         => "Exiled",
        EventType.CharacterGrieved        => "Grieved a loss",
        EventType.CharacterFlourishing    => "Flourishing",
        EventType.CharacterSpiraling      => "Spiraling",
        EventType.WarDeclared             => "Declared war",
        EventType.WarEnded                => "War ended",
        EventType.BattleOccurred          => "Fought in battle",
        EventType.AllianceFormed          => "Formed alliance",
        EventType.AllianceBroken          => "Alliance broken",
        EventType.RivalryFormed           => "Formed rivalry",
        EventType.Negotiated              => "Negotiated",
        EventType.GoalFormed              => "Formed important goal",
        EventType.GoalResolved            => "Goal resolved",
        EventType.ArtworkCreated          => "Created artwork",
        EventType.SettlementFounded       => "Founded settlement",
        EventType.SuccessionOccurred      => "Succession / took throne",
        EventType.CivilizationFounded     => "Founded civilization",
        EventType.SettlementConquered     => "Settlement conquered",
        EventType.SuccessionCrisis        => "Succession crisis",
        EventType.AppointedToRole         => "Appointed to role",
        EventType.DismissedFromRole       => "Dismissed from role",
        EventType.MerchantTradeCompleted  => "Completed trade",
        EventType.TradePaid               => "Paid for goods",
        EventType.TradeRouteFormed        => "Trade route formed",
        EventType.CaravanRaided           => "Caravan lost in transit",
        EventType.ArtifactPurchased       => "Purchased artifact",
        EventType.GuildFormed             => "Formed a guild",
        EventType.TreasuryContribution    => "Contributed to treasury",
        EventType.TreasuryWithdrawal      => "Withdrew from treasury",
        EventType.TreasuryInsolvent       => "Treasury went insolvent",
        EventType.WarReparationsPaid      => "War reparations paid",
        EventType.GuildLeadershipTransferred => "Guild leadership passed",
        EventType.ReligiousLeadershipTransferred => "Religious leadership passed",
        EventType.CharacterConvertedReligion => "Converted religion",
        EventType.ReligionFounded         => "Founded a religion",
        EventType.ReligionExtinct         => "Religion went extinct",
        EventType.ReligionSchism          => "Led a schism",
        EventType.PersecutionOccurred     => "Persecuted for heresy",
        EventType.PilgrimageEmbarked      => "Embarked on pilgrimage",
        EventType.PilgrimageCompleted     => "Completed pilgrimage",
        EventType.ScholarDiscovery        => "Made discovery",
        EventType.PhysicianHealed         => "Healed someone",
        EventType.BeastSlain              => "Slew a beast",
        EventType.BeastAttackedChar       => "Attacked by beast",
        EventType.LandExpeditionEmbarked  => "Set out on an expedition",
        EventType.LandExpeditionCompleted => "Reached distant land",
        EventType.LandExpeditionLost      => "Lost on expedition",
        EventType.SpeciesFirstEncountered => "First sighted a beast species",
        EventType.ArtifactDiscovered      => "Discovered an artifact in a ruin",
        _                                 => Words(type.ToString())
    };

    /// <summary>Name for a disaster type, e.g. "volcanic ashfall".</summary>
    public string DisasterName(DisasterType type) => type switch
    {
        DisasterType.Wildfire      => "wildfire",
        DisasterType.Flood         => "flood",
        DisasterType.VolcanicAsh   => "volcanic ashfall",
        DisasterType.SeismicDamage => "seismic damage",
        _                          => type.ToString()
    };

    // ── Names ────────────────────────────────────────────────────────────────

    /// <summary>Formats a character's name with an optional epithet, e.g. "Aria the Bold".</summary>
    public string CharacterName(string name, string? epithet) =>
        string.IsNullOrEmpty(epithet) ? name : $"{name} the {epithet}";
}
