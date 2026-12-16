using WorldEngine.Sim.Commands;
using WorldEngine.Sim.Config;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Persistence;
using WorldEngine.Sim.Tiles.LocalScale;
using WorldEngine.Sim.World;

namespace WorldEngine.Sim.Simulation;

/// <summary>
/// Background simulation thread. Ticks WorldState, builds snapshots, commits to StateCache.
/// Only the background thread touches WorldState. UI thread only reads StateCache.
/// </summary>
public sealed class SimLoop
{
    private readonly WorldState _world;
    private readonly CommandQueue _cmdQueue;
    private readonly StateCache _stateCache;
    private readonly PhaseRunner _phaseRunner;
    private readonly SnapshotBuilder _snapshotBuilder;
    private readonly EventCache _eventCache;
    private readonly SimLoopConfig _cfg;

    private Thread? _thread;
    private volatile bool _running;
    private Task? _saveTask;
    private volatile int _savesCompleted;
    private volatile string? _saveError;
    private int _committedSaves;

    public Exception? LastException { get; private set; }

    private SimSpeed _currentSpeed = SimSpeed.Normal;
    private bool _paused;
    private bool _stepOneTick;

    private OverlayType _overlay = OverlayType.Biome;

    public SimLoop(
        WorldState world,
        CommandQueue cmdQueue,
        StateCache stateCache,
        PhaseRunner phaseRunner,
        SnapshotBuilder snapshotBuilder,
        SimConfig config,
        EventCache eventCache)
    {
        _world           = world;
        _cmdQueue        = cmdQueue;
        _stateCache      = stateCache;
        _phaseRunner     = phaseRunner;
        _snapshotBuilder = snapshotBuilder;
        _eventCache      = eventCache;
        _cfg             = config.SimLoop;
    }

    public void Start()
    {
        _running = true;
        _thread  = new Thread(Run) { IsBackground = true, Name = "SimLoop" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(millisecondsTimeout: 2000);
        // A save still being written must finish before the caller exits or replaces the world.
        _saveTask?.Wait(TimeSpan.FromSeconds(30));
        // Flush any pending events to ensure they're written before shutdown
        _phaseRunner.FlushPendingEvents(_world);
    }

    /// <summary>
    /// Runs exactly <paramref name="ticks"/> simulation ticks synchronously on the calling thread.
    /// No threading, no throttle, no snapshot commits — intended for headless batch runs.
    /// Caller is responsible for flushing events after the loop via <see cref="PhaseRunner.FlushPendingEvents"/>.
    /// </summary>
    /// <param name="ticks">Number of ticks to run.</param>
    /// <param name="progress">
    /// Optional callback invoked once per simulated year with (ticks completed, total ticks) —
    /// long headless runs (10k+ years) are otherwise silent for the entire run, which makes a
    /// hung or slow run indistinguishable from a healthy one. Reported once/year, not once/tick,
    /// to keep overhead negligible at any run length.
    /// </param>
    public void RunSynchronous(int ticks, IProgress<(int TicksDone, int TotalTicks)>? progress = null)
    {
        int ticksPerYear = _cfg.TicksPerYear;
        for (int i = 0; i < ticks; i++)
        {
            _phaseRunner.RunTick(_world);
            AdvanceTime();
            if (progress is not null && ticksPerYear > 0 && (i + 1) % ticksPerYear == 0)
                progress.Report((i + 1, ticks));
        }
    }

    private void Run()
    {
        try
        {
            while (_running)
            {
                // 1. Drain and apply commands; track whether any were processed
                int cmdCount = 0;
                foreach (var cmd in _cmdQueue.DrainAll())
                {
                    ApplyCommand(cmd);
                    cmdCount++;
                }

                // 2. Paused idle — still rebuild snapshot when commands changed state
                if (_paused && !_stepOneTick)
                {
                    // A save finishing in the background also changes what the UI should show.
                    if (cmdCount > 0 || _savesCompleted != _committedSaves) CommitSnapshot();
                    Thread.Sleep(16);
                    continue;
                }

                // 3. Run tick
                _phaseRunner.RunTick(_world);

                // 4. Advance time
                AdvanceTime();

                // 5. Auto-save check — fire-and-forget background task every N ticks
                if (_cfg.AutoSaveIntervalTicks > 0
                    && _world.CurrentTick > 0
                    && _world.CurrentTick % _cfg.AutoSaveIntervalTicks == 0
                    && !_world.IsSaving)
                {
                    TriggerSave(_cfg.AutoSaveDir);
                }

                // 6. Build snapshot (skip in Ultrafast except every N ticks)
                bool buildSnapshot = _currentSpeed != SimSpeed.Ultrafast
                    || (_world.CurrentTick % _cfg.UltrafastSnapshotIntervalTicks == 0);

                if (buildSnapshot) CommitSnapshot();

                // 7. Clear StepOneTick after one step
                if (_stepOneTick) _stepOneTick = false;

                // 8. Throttle
                int sleepMs = ThrottleSleepMs();
                if (sleepMs > 0) Thread.Sleep(sleepMs);
            }
        }
        catch (Exception ex)
        {
            LastException = ex;
            _running = false;
        }
    }

    private void CommitSnapshot()
    {
        _committedSaves = _savesCompleted;
        var recentEvents = _eventCache.GetRecent(_world.SimConfig.Events.RecentEventCacheSize);
        var snapshot = _snapshotBuilder.Build(
            _world, _overlay,
            _currentSpeed, _paused,
            ticksPerSecond: (long)TicksPerSecond(),
            recentEvents: recentEvents) with { SavesCompleted = _committedSaves, SaveError = _saveError };
        _stateCache.Commit(snapshot);
    }

    internal void ApplyCommand(ICommand cmd)
    {
        switch (cmd)
        {
            case SetSimSpeed s:
                _currentSpeed = s.Speed;
                _paused = s.Speed == SimSpeed.Paused;
                break;
            case PauseToggle:
                _paused = !_paused;
                break;
            case StepOneTick:
                _stepOneTick = true;
                break;
            case SetInspectedTile t:
                _world.InspectedTile = t.Coord;
                break;
            case SetActiveOverlay o:
                _overlay = o.Overlay;
                break;
            case WatchEntity w:
                // EntityId with Value 0 clears the watch target
                if (w.Id.Value == 0)
                {
                    _world.WatchedEntityId = null;
                }
                else
                {
                    _world.WatchedEntityId = w.Id;
                    _world.WatchedEntityKind = _world.Entities.All.TryGetValue(w.Id, out var entity)
                        ? entity.Kind
                        : EntityKind.Tier1Character; // entity not found (e.g. already died) — harmless default, SnapshotBuilder no-ops when the id can't be resolved
                }
                break;
            case AuthorPlaceArtifact or AuthorTriggerDisaster or AuthorSpawnCharacter or AuthorNudgeCharacter:
                AuthoringResolver.Resolve(cmd, _world, _phaseRunner);
                break;
            case SaveWorld sv:
                TriggerSave(sv.SaveDir);
                break;
            case ModifyLocalTile mlt:
                _phaseRunner.WriteLocalTileDelta(new LocalTileDelta(mlt.Chunk, mlt.Local, mlt.ChangeType, mlt.PayloadJson));
                break;
            case EnterSpotlight es:
                _world.SpotlightCharacterId = es.CharacterId;
                _world.SpotlightIntent      = new SpotlightIntent();
                // Also set the watch target so the Watch panel shows the spotlighted character
                _world.WatchedEntityId      = es.CharacterId;
                _world.WatchedEntityKind    = _world.Entities.All.TryGetValue(es.CharacterId, out var spotlightEntity)
                    ? spotlightEntity.Kind
                    : EntityKind.Tier1Character;
                break;
            case ExitSpotlight:
                _world.SpotlightIntent?.Clear();
                _world.SpotlightCharacterId = null;
                _world.SpotlightIntent      = null;
                break;
            case SetSpotlightMoveIntent mi:
                if (_world.SpotlightIntent is not null)
                    _world.SpotlightIntent.MoveTarget = mi.Target;
                break;
            case SetSpotlightGoalIntent gi:
                if (_world.SpotlightIntent is not null)
                    _world.SpotlightIntent.GoalIntent = gi.Goal;
                break;
            case SetSpotlightSocialIntent si:
                if (_world.SpotlightIntent is not null)
                    _world.SpotlightIntent.SocialTarget = si.TargetCharacterId;
                break;
            default:
                throw new InvalidOperationException($"SimLoop has no handler for command {cmd.GetType().Name}.");
        }
    }

    /// <summary>
    /// Fires a background save task. Sets IsSaving before the task starts and clears it on completion.
    /// Never throws — exceptions are logged but never propagate to the sim thread.
    /// </summary>
    private void TriggerSave(string saveDir)
    {
        if (_world.IsSaving) return;   // don't stack saves
        _world.IsSaving = true;
        // History must be on disk up to the save point, or loading would roll back past it.
        _phaseRunner.FlushPendingEvents(_world);
        var saveTick = _world.CurrentTick;
        // Captured here with saveTick, not read inside the background task: the sim thread keeps
        // ticking (and keeps writing CurrentYear) while the task runs, so reading it there both
        // races the writer and can stamp meta.json with a different year than the state.bin DTO
        // captured a moment earlier.
        var saveYear = _world.CurrentYear;
        // Capture a DTO snapshot on the sim thread before handing off to avoid data races
        WorldStateDto dto;
        try { dto = WorldStateMapper.ToDto(_world); }
        catch (Exception ex)
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "save_error.log");
            try { File.AppendAllText(logPath, $"\n{DateTime.Now:u} [Save] DTO error: {ex}\n"); } catch { }
            FinishSave(ex.Message);
            return;
        }

        _saveTask = Task.Run(() =>
        {
            string? error = null;
            try
            {
                var meta = new MetaDto(WorldStateSaver.FormatVersion, _world.Config.Seed,
                    _world.Config.WidthKm, _world.Config.HeightKm, _world.Config.TileWidthKm,
                    saveYear, saveTick);
                WorldStateSaver.Write(meta, dto, saveDir);
                _world.LastSaveTick = saveTick;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                var logPath = Path.Combine(AppContext.BaseDirectory, "save_error.log");
                try { File.AppendAllText(logPath, $"\n{DateTime.Now:u} [Save] Write error: {ex}\n"); } catch { }
            }
            finally
            {
                FinishSave(error);
            }
        });
    }

    private void FinishSave(string? error)
    {
        _saveError = error;
        _world.IsSaving = false;
        _savesCompleted++;
    }

    private void AdvanceTime()
    {
        // Season changes every TicksPerSeasonalChange ticks
        if (_world.CurrentTick % _cfg.TicksPerSeasonalChange == 0 && _world.CurrentTick > 0)
        {
            var nextSeason = (Season)(((int)_world.CurrentSeason + 1) % 4);
            // Year advances when wrapping from Winter back to Spring
            if (nextSeason == Season.Spring)
                _world.CurrentYear++;
            _world.CurrentSeason = nextSeason;
        }
    }

    private float TicksPerSecond() => _currentSpeed switch
    {
        SimSpeed.Slow      => _cfg.SlowTicksPerSecond,
        SimSpeed.Normal    => _cfg.NormalTicksPerSecond,
        SimSpeed.Fast      => _cfg.FastTicksPerSecond,
        SimSpeed.Ultrafast => _cfg.UltrafastTicksPerSecond,
        _                  => 0f
    };

    private int ThrottleSleepMs()
    {
        float tps = TicksPerSecond();
        if (tps <= 0f || float.IsInfinity(tps) || float.IsNaN(tps)) return 0;
        return (int)(1000f / tps);
    }
}
