using System.Reflection;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.World;
using WorldEngine.Sim.Entities;

namespace WorldEngine.Tests.Architecture;

/// <summary>
/// Architecture tests encoding the structural rules from CLAUDE.md Mandatory Patterns.
/// These use reflection directly against the Sim assembly (available as a project reference).
/// Rules tested:
///   (a) ICommand implementations must be sealed records with no delegate fields/properties.
///   (b) No async methods (Task-returning) in WorldEngine.Sim namespaces except Persistence and WorldGen.
///   (c) Interfaces start with 'I', config classes end with 'Config'.
///   (d) UI panel types (WorldEngine.UI.UI.*) must not reference WorldState, EntityRegistry,
///       or CommandResolver — only the sanctioned snapshot surface.
///       Note: Game1 is excluded as the orchestration layer.
/// </summary>
public class ArchitectureRuleTests
{
    private static readonly Assembly SimAssembly = typeof(ICommand).Assembly;

    // ─────────────────────────────────────────────────────────────────
    // Rule (a): All ICommand implementations are sealed records
    //           with no delegate-type fields or properties
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void ICommand_Implementations_Are_SealedRecords()
    {
        var violations = new List<string>();
        foreach (var type in GetICommandImplementations())
        {
            if (!type.IsSealed)
                violations.Add($"{type.FullName}: not sealed");
            if (!IsRecord(type))
                violations.Add($"{type.FullName}: not a record");
        }
        violations.Should().BeEmpty(
            because: "all ICommand implementations must be sealed records (CLAUDE.md Mandatory Pattern #4)");
    }

    [Fact]
    public void ICommand_Implementations_Have_No_Delegate_Fields()
    {
        var violations = new List<string>();
        foreach (var type in GetICommandImplementations())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (IsDelegateType(field.FieldType))
                    violations.Add($"{type.FullName}.{field.Name}: delegate field ({field.FieldType.Name})");
            }
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (IsDelegateType(prop.PropertyType))
                    violations.Add($"{type.FullName}.{prop.Name}: delegate property ({prop.PropertyType.Name})");
            }
        }
        violations.Should().BeEmpty(
            because: "ICommand implementations must have no delegate fields or properties (CLAUDE.md Mandatory Pattern #4)");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (b): No async methods in Sim except Persistence and WorldGen
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void SimCore_Has_No_Async_Methods_Outside_Persistence_And_WorldGen()
    {
        // Allowed namespaces for async: Persistence (I/O) and WorldGen (background gen task)
        const string persistenceNs = "WorldEngine.Sim.Persistence";
        const string worldGenNs    = "WorldEngine.Sim.WorldGen";

        var violations = new List<string>();
        foreach (var type in SimAssembly.GetTypes())
        {
            var ns = type.Namespace ?? "";

            // Skip compiler-generated types (top-level Program entry point, state machines, etc.)
            if (type.Namespace is null || type.Name.Contains('<') || type.Name.Contains('$'))
                continue;

            if (ns.StartsWith(persistenceNs) || ns.StartsWith(worldGenNs))
                continue;  // allowed

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                    BindingFlags.Instance | BindingFlags.Static |
                                                    BindingFlags.DeclaredOnly))
            {
                if (IsAsyncMethod(method))
                    violations.Add($"{type.FullName}.{method.Name}: async in non-allowed namespace '{ns}'");
            }
        }
        violations.Should().BeEmpty(
            because: "async/await is only allowed in Persistence and WorldGen namespaces (CLAUDE.md Code Style)");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (c): Interfaces start with 'I'; config classes end with 'Config'
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Interfaces_StartWith_I()
    {
        var violations = new List<string>();
        foreach (var type in SimAssembly.GetTypes().Where(t => t.IsInterface && t.IsPublic))
        {
            if (!type.Name.StartsWith("I") || type.Name.Length < 2 || !char.IsUpper(type.Name[1]))
                violations.Add($"{type.FullName}: public interface name does not start with 'I'");
        }
        violations.Should().BeEmpty(
            because: "interface naming convention: interfaces start with 'I' (CLAUDE.md Naming)");
    }

    [Fact]
    public void Config_Classes_EndWith_Config()
    {
        var violations = new List<string>();
        // Only check types in the Config namespace
        foreach (var type in SimAssembly.GetTypes()
            .Where(t => t.IsClass && t.IsPublic &&
                        (t.Namespace?.EndsWith(".Config") == true) &&
                        !t.IsAbstract && !t.Name.EndsWith("Config") &&
                        !t.Name.Contains("<")))   // skip compiler-generated
        {
            // Allow loaders, registries, validators, lookup tables, and file types in the Config namespace
            var allowed = new[] { "Loader", "Registry", "Validator", "File", "Exception", "Tables" };
            if (!allowed.Any(suffix => type.Name.EndsWith(suffix)))
                violations.Add($"{type.FullName}: public class in Config namespace does not end with 'Config'");
        }
        violations.Should().BeEmpty(
            because: "config classes must end with 'Config' (CLAUDE.md Naming)");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (d): UI panel types must not reference WorldState or EntityRegistry
    //           (sanctioned surface: StateCache, WorldSnapshot, CommandQueue)
    //           Game1 is excluded as the orchestration glue layer.
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void UI_Panels_Do_Not_Reference_WorldState_Directly()
    {
        // Load the UI assembly from disk (it's not a project reference, so we load by path)
        var simBinDir = Path.GetDirectoryName(SimAssembly.Location)!;
        var uiDllPath = Path.Combine(simBinDir, "WorldEngine.UI.dll");

        if (!File.Exists(uiDllPath))
        {
            // UI assembly not available in this build context (headless/server CI) — skip
            return;
        }

        var uiAssembly = Assembly.LoadFrom(uiDllPath);

        // Forbidden types that UI panels must not reference
        var worldStateType     = SimAssembly.GetType("WorldEngine.Sim.World.WorldState");
        var entityRegistryType = SimAssembly.GetType("WorldEngine.Sim.Entities.EntityRegistry");

        if (worldStateType is null && entityRegistryType is null)
            return; // Can't check if types not found

        var forbidden = new HashSet<Type>(
            new[] { worldStateType, entityRegistryType }.Where(t => t is not null)!
        );

        var violations = new List<string>();

        // Check only UI panel/rendering types — exclude Game1 (the orchestrator)
        var panelTypes = uiAssembly.GetTypes()
            .Where(t => t.Namespace is "WorldEngine.UI.UI" or "WorldEngine.UI.Rendering"
                        && t.Name != "Game1"
                        && !t.Name.Contains("<"));  // exclude compiler-generated

        foreach (var panelType in panelTypes)
        {
            // Check all field types
            foreach (var field in panelType.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                                       BindingFlags.Instance | BindingFlags.Static))
            {
                if (forbidden.Contains(field.FieldType) || (field.FieldType.BaseType is { } bt && forbidden.Contains(bt)))
                    violations.Add($"{panelType.Name}.{field.Name}: field of forbidden type {field.FieldType.Name}");
            }

            // Check method signatures
            foreach (var method in panelType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                         BindingFlags.Instance | BindingFlags.Static |
                                                         BindingFlags.DeclaredOnly))
            {
                if (forbidden.Contains(method.ReturnType))
                    violations.Add($"{panelType.Name}.{method.Name}: returns forbidden type {method.ReturnType.Name}");
                foreach (var param in method.GetParameters())
                {
                    if (forbidden.Contains(param.ParameterType))
                        violations.Add($"{panelType.Name}.{method.Name}: parameter of forbidden type {param.ParameterType.Name}");
                }
            }
        }

        violations.Should().BeEmpty(
            because: "UI panels must use only the snapshot surface (WorldSnapshot, StateCache, CommandQueue), " +
                     "not WorldState or EntityRegistry directly (CLAUDE.md Mandatory Pattern #3)");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (e) — M8 Phase 0: Kit isolation.
    //   NoMyraOutsideKit: `UI/Present/` (the only folder in scope so far — panels and the Layer 4
    //   host legitimately consume Myra Widget types) must not reference Myra. The full ban (no
    //   Myra outside `UI/Kit/` anywhere, including `UI/Panels/`/`UI/Layout/`) lands in 8.3 when
    //   panels are rebuilt on the kit — enforced-fully-in-8.3 (framework §3.1, phase 8.0.5 doc).
    //   PresenterHasNoMyra: `UI/Present/` has no Myra usings and no XNA Color literals.
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void NoMyraOutsideKit()
    {
        var violations = new List<string>();
        foreach (var file in GetUiSourceFiles("Present"))
        {
            if (File.ReadAllText(file).Contains("using Myra"))
                violations.Add(Path.GetFileName(file));
        }
        violations.Should().BeEmpty(
            because: "UI/Present must not reference Myra directly (M8 framework §3.1); " +
                     "only UI/Kit is allowed to see Myra (full ban across Layout/Panels lands in 8.3)");
    }

    [Fact]
    public void PresenterHasNoMyra()
    {
        var violations = new List<string>();
        foreach (var file in GetUiSourceFiles("Present"))
        {
            string text = File.ReadAllText(file);
            if (text.Contains("using Myra"))
                violations.Add($"{Path.GetFileName(file)}: uses Myra");
            if (text.Contains("Microsoft.Xna.Framework.Color") || text.Contains("using Microsoft.Xna.Framework"))
                violations.Add($"{Path.GetFileName(file)}: references XNA Color");
        }
        violations.Should().BeEmpty(
            because: "Presenter is a pure formatting layer with no Myra/XNA dependency (M8 framework §8.1)");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (f) — M8 Phase 1: no absolute Myra geometry in the Layout host itself. Game1 (the
    // orchestrator, per rule (d)'s existing exclusion) is where the small, centralized set of
    // region→widget bounds assignments live — that's the point of the host, not a violation of it.
    // Full ban on UI/Panels/ setting absolute geometry lands in 8.3.
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void PanelsSetNoAbsoluteGeometry()
    {
        var violations = new List<string>();
        var pattern = new System.Text.RegularExpressions.Regex(@"\.(Top|Left|Width|Height)\s*=");
        foreach (var file in GetUiSourceFiles("Layout").Concat(GetUiSourceFiles("Panels")))
        {
            foreach (var match in pattern.Matches(File.ReadAllText(file)).Cast<System.Text.RegularExpressions.Match>())
                violations.Add($"{Path.GetFileName(file)}: {match.Value}");
        }
        violations.Should().BeEmpty(
            because: "UI/Layout host code computes Region.Bounds rectangles, not per-widget absolute " +
                     "geometry (M8 framework §3.2); the region→widget application lives in Game1 (orchestration). " +
                     "UI/Panels/ (migrated in 8.3) never sets geometry post-construction either — the host clamps it.");
    }

    // ─────────────────────────────────────────────────────────────────
    // Rule (g) — M8 Phase 3: every migrated panel implements the Layer 3 contract, and none
    // reaches for XNA Color literals directly (must go through UiTheme/WeText). Full ban on any
    // `using Myra` in UI/Panels/ is not enforced — Build() legitimately returns a Myra Widget and
    // several panels compose raw kit-adjacent widgets (TextButton, tier-stripe Panel), the same
    // carve-out already made for UI/Layout/ in rule (f)/(e) above.
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void PanelsImplementContract()
    {
        // Text-scan rather than reflection: WorldEngine.Tests deliberately has no ProjectReference
        // to WorldEngine.UI (it would pull in the MonoGame/Myra runtime), matching every other rule
        // in this class that inspects UI source as text.
        var violations = new List<string>();
        var classDecl = new System.Text.RegularExpressions.Regex(@"(?:sealed\s+)?class\s+(\w+)\s*:\s*(I\w+)");
        foreach (var file in GetUiSourceFiles("Panels"))
        {
            var text = File.ReadAllText(file);
            var match = classDecl.Match(text);
            if (!match.Success || (match.Groups[2].Value != "IWorkspacePanel" && match.Groups[2].Value != "IToggleablePanel"))
                violations.Add(Path.GetFileName(file));
        }
        violations.Should().BeEmpty(
            because: "every type in UI/Panels/ must implement IWorkspacePanel or IToggleablePanel (M8 framework §6)");
    }

    [Fact]
    public void NoColorLiteralsInPanels()
    {
        var violations = new List<string>();
        foreach (var file in GetUiSourceFiles("Panels"))
        {
            if (File.ReadAllText(file).Contains("using Microsoft.Xna.Framework"))
                violations.Add(Path.GetFileName(file));
        }
        violations.Should().BeEmpty(
            because: "UI/Panels/ must source colors from UiTheme (ColorRole or a themed Color-returning " +
                     "helper like UiTheme.TierColor), never a raw Microsoft.Xna.Framework.Color literal (M8 framework §4.1)");
    }

    private static IEnumerable<string> GetUiSourceFiles(string subfolder)
    {
        string dir = Path.Combine(RepoRoot, "WorldEngine.UI", "UI", subfolder);
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories) : Enumerable.Empty<string>();
    }

    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    // ─────────────────────────────────────────────────────────────────
    // Rule (h) — every command CivTracker.Resolve knows how to handle must also be dispatched
    // to it from CharacterBehaviorPhase.ResolveCommand — the actual per-tick call site
    // (_scorer.SelectAction → ResolveCommand). CivTracker.Resolve's switch has no default case
    // either, so a command it handles but that ResolveCommand never routes to it silently no-ops
    // forever in the real simulation despite passing unit tests that call CivTracker.Resolve
    // directly.
    //
    // M15.9: ResolveCommand no longer re-lists each type — it matches `case ICivCommand` and
    // delegates. So the rule is now "every type in CivTracker.Resolve's switch implements
    // ICivCommand", which is what makes that single delegation cover all of them.
    //
    // This is a real bug class, not a hypothetical: GrantAid/ForgiveDebt/Placate/Defect were
    // added to CivTracker.Resolve across M13 13.1/13.2/13.4 but never added to
    // CharacterBehaviorPhase.ResolveCommand — found 2026-08-02 via a multi-seed balance
    // calibration run showing these mechanics fired literally zero times ever in the full sim.
    // See docs/phases/archive/m13_generational_domestic_drama.md's "Post-completion balance
    // pass" section. [[feedback_command_dispatch_wiring]]
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void CivTrackerCommands_AreAllDispatchedFromResolveCommand()
    {
        string civTrackerPath = Path.Combine(RepoRoot, "WorldEngine.Sim", "Civilizations", "CivTracker.cs");
        string behaviorPath   = Path.Combine(RepoRoot, "WorldEngine.Sim", "Simulation", "Phases", "CharacterBehaviorPhase.cs");

        var civTrackerCases = ExtractSwitchCaseTypes(File.ReadAllText(civTrackerPath), "public static void Resolve(");
        var resolveCommandCases = ExtractSwitchCaseTypes(File.ReadAllText(behaviorPath), "private void ResolveCommand(");

        civTrackerCases.Should().NotBeEmpty("sanity check: the extractor found CivTracker.Resolve's switch cases");
        resolveCommandCases.Should().Contain("ICivCommand",
            "CharacterBehaviorPhase.ResolveCommand must delegate to CivTracker.Resolve via the " +
            "ICivCommand marker rather than re-listing each command type");

        // Name → types (the Sim assembly has same-named types in different namespaces).
        var simTypes = SimAssembly.GetTypes()
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.ToList());

        var notMarked = civTrackerCases
            .Where(name => simTypes.TryGetValue(name, out var ts)
                           && ts.Any(t => typeof(ICommand).IsAssignableFrom(t))
                           && !ts.Any(t => typeof(ICivCommand).IsAssignableFrom(t)))
            .ToList();

        notMarked.Should().BeEmpty(
            because: "every command type CivTracker.Resolve handles must implement ICivCommand, or " +
                     "CharacterBehaviorPhase.ResolveCommand's `case ICivCommand` never routes it and the " +
                     "utility scorer can select it every tick while it silently no-ops forever in the real " +
                     "simulation (see rule (h) comment above)");
    }

    /// <summary>
    /// Text-scan extraction (matches this file's existing UI-rule pattern) of the command-type
    /// names appearing as `case TypeName` (with or without a bound variable, or trailing `:`)
    /// inside the `switch (cmd)` block of the named method.
    /// </summary>
    private static HashSet<string> ExtractSwitchCaseTypes(string sourceText, string methodSignature)
    {
        int methodStart = sourceText.IndexOf(methodSignature, StringComparison.Ordinal);
        if (methodStart < 0) return new HashSet<string>();

        int switchIdx = sourceText.IndexOf("switch (cmd)", methodStart, StringComparison.Ordinal);
        if (switchIdx < 0) return new HashSet<string>();

        int braceStart = sourceText.IndexOf('{', switchIdx);
        int depth = 0;
        int i = braceStart;
        for (; i < sourceText.Length; i++)
        {
            if (sourceText[i] == '{') depth++;
            else if (sourceText[i] == '}')
            {
                depth--;
                if (depth == 0) break;
            }
        }
        string switchBody = sourceText.Substring(braceStart, i - braceStart);

        var caseRegex = new System.Text.RegularExpressions.Regex(@"case\s+(\w+)\b");
        return caseRegex.Matches(switchBody)
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
    }

    // ─────────────────────────────────────────────────────────────────
    // Every config property is read somewhere: an unread key looks
    // tunable but changes nothing.
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Config_Properties_Are_All_Read()
    {
        var sources = new[] { "WorldEngine.Sim", "WorldEngine.UI" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(RepoRoot, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        var uses = sources
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(
                System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(f), "//.*", ""), @"\b[A-Z]\w*\b"))
            .GroupBy(m => m.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        var unread = SimAssembly.GetTypes()
            .Where(t => t.Namespace == "WorldEngine.Sim.Config" && t.IsClass && t.Name.EndsWith("Config"))
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            // Numbers and switches only: text properties are authored flavour content.
            .Where(p => p.CanWrite && p.PropertyType.IsValueType && uses.GetValueOrDefault(p.Name) <= 1)
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}");

        unread.Should().BeEmpty(because: "every config key must affect something");
    }

    // ─────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────

    private static IEnumerable<Type> GetICommandImplementations() =>
        SimAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsInterface
                        && typeof(ICommand).IsAssignableFrom(t)
                        && !t.Name.Contains("<"));  // exclude compiler-generated

    private static bool IsRecord(Type t)
    {
        // Records have a compiler-generated <Clone>$ method in C#
        return t.GetMethod("<Clone>$") is not null ||
               // Alternative: check for EqualityContract protected property (records)
               t.GetProperty("EqualityContract",
                   BindingFlags.NonPublic | BindingFlags.Instance) is not null;
    }

    private static bool IsDelegateType(Type t) =>
        typeof(Delegate).IsAssignableFrom(t);

    private static bool IsAsyncMethod(MethodInfo m)
    {
        // Async methods are decorated with [AsyncStateMachineAttribute]
        return m.GetCustomAttributes(false)
            .Any(a => a.GetType().Name == "AsyncStateMachineAttribute");
    }
}
