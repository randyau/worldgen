using Dapper;
using Microsoft.Data.Sqlite;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Tiles.LocalScale;
using WorldEngine.Sim.World;

namespace WorldEngine.Sim.Persistence;

/// <summary>
/// SQLite-backed event store. Holds a single persistent connection (required so that
/// an in-memory database survives between calls). Implements <see cref="IHistoryGraphReadOnly"/>.
/// </summary>
public sealed class EventStore : IHistoryGraphReadOnly, IDisposable
{
    private readonly SqliteConnection _conn;     // writer: sim thread
    private readonly string _dbPath;
    private SqliteConnection? _reader;           // UI thread, file databases only
    private int _summaryVersion;                 // bumped whenever summary tables change

    static EventStore()
    {
        // Enable snake_case → PascalCase column mapping globally for Dapper.
        // This maps DB columns like "world_population" to C# properties like "WorldPopulation".
        DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public EventStore(string dbPath = ":memory:")
    {
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = dbPath == ":memory:" ? SqliteOpenMode.Memory : SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        }.ToString();

        _dbPath = dbPath;
        _conn = new SqliteConnection(connString);
        _conn.Open();
        InitializeSchema();
    }

    /// <summary>
    /// Drops all tables and recreates schema. Used by the UI "new world" reset so we avoid
    /// closing and re-opening the file, which can race with Windows SQLite WAL locks.
    /// </summary>
    public void Reset()
    {
        _conn.Execute("PRAGMA foreign_keys=OFF;");
        _conn.Execute("DROP TABLE IF EXISTS yearly_metrics;");
        _conn.Execute("DROP TABLE IF EXISTS CivTraits;");
        _conn.Execute("DROP TABLE IF EXISTS Dynasties;");
        _conn.Execute("DROP TABLE IF EXISTS SuccessionChain;");
        _conn.Execute("DROP TABLE IF EXISTS Eras;");
        _conn.Execute("DROP TABLE IF EXISTS CivSummaries;");
        _conn.Execute("DROP TABLE IF EXISTS CharacterSummaries;");
        _conn.Execute("DROP TABLE IF EXISTS EventEntities;");
        _conn.Execute("DROP TABLE IF EXISTS CausalEdges;");
        _conn.Execute("DROP TABLE IF EXISTS Events;");
        _conn.Execute("DROP TABLE IF EXISTS LocalTileDeltas;");
        _conn.Execute("DROP VIEW  IF EXISTS EventsReadable;");
        InitializeSchema();
        _summaryVersion++;
    }

    /// <summary>
    /// Removes history recorded after a save point, so a loaded world and its history agree.
    /// <paramref name="savedTick"/> is the save's <c>CurrentTick</c>, i.e. the first tick not yet run.
    /// </summary>
    public void TruncateAfter(long savedTick, int savedYear)
    {
        using var tx = _conn.BeginTransaction();
        var args = new { savedTick, savedYear };
        const string later = "SELECT Id FROM Events WHERE Tick >= @savedTick";
        _conn.Execute($"DELETE FROM CausalEdges WHERE PredecessorId IN ({later}) OR SuccessorId IN ({later});", args, tx);
        _conn.Execute($"DELETE FROM EventEntities WHERE EventId IN ({later});", args, tx);
        _conn.Execute("DELETE FROM Events WHERE Tick >= @savedTick;", args, tx);
        _conn.Execute("DELETE FROM yearly_metrics WHERE year > @savedYear;", args, tx);
        _conn.Execute("DELETE FROM CivTraits WHERE YearSet > @savedYear;", args, tx);
        tx.Commit();
        BuildSummaries();
    }

    /// <summary>
    /// Creates tables, indexes, views, and sets pragmas. Idempotent — safe to call repeatedly.
    /// </summary>
    public void InitializeSchema()
    {
        _conn.Execute("PRAGMA journal_mode=WAL;");
        _conn.Execute("PRAGMA synchronous=NORMAL;");
        _conn.Execute("PRAGMA foreign_keys=ON;");
        _conn.Execute("PRAGMA cache_size=-65536;");
        _conn.Execute("PRAGMA mmap_size=67108864;");
        _conn.Execute("PRAGMA temp_store=memory;");
        _conn.Execute("PRAGMA wal_autocheckpoint=1000;");

        _conn.Execute(DatabaseSchema.CreateEvents);
        _conn.Execute(DatabaseSchema.CreateCausalEdges);
        _conn.Execute(DatabaseSchema.CreateEventEntities);
        _conn.Execute(DatabaseSchema.CreateCharacterSummaries);
        _conn.Execute(DatabaseSchema.CreateCivSummaries);
        _conn.Execute(DatabaseSchema.CreateEras);
        _conn.Execute(DatabaseSchema.CreateSuccessionChain);
        _conn.Execute(DatabaseSchema.CreateDynasties);
        _conn.Execute(DatabaseSchema.CreateCivTraits);
        _conn.Execute(DatabaseSchema.CreateYearlyMetrics);
        _conn.Execute(DatabaseSchema.CreateLocalTileDeltas);
        _conn.Execute(DatabaseSchema.CreateViewReadable);
        _conn.Execute(DatabaseSchema.CreateIndexYear);
        _conn.Execute(DatabaseSchema.CreateIndexType);
        _conn.Execute(DatabaseSchema.CreateIndexTier);
        _conn.Execute(DatabaseSchema.CreateIndexLocation);
        _conn.Execute(DatabaseSchema.CreateIndexCivId);
        _conn.Execute(DatabaseSchema.CreateIndexActorId);
        _conn.Execute(DatabaseSchema.CreateIndexEventEntities);

        // Migration: add SignificanceScore column to existing databases that predate Phase 3.2.
        // SQLite does not support ALTER TABLE ADD COLUMN IF NOT EXISTS, so we catch the error.
        try { _conn.Execute(DatabaseSchema.MigrateEventsAddSignificanceScore); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }

        // Migration: add per-civ city count columns to yearly_metrics (S1 growth overhaul).
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddCityColumns); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddMeanCities); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }

        // Migration: add unrest/secession columns to yearly_metrics (S2 splinter mechanic).
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddSecessions); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddMeanUnrest); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddBorderPairs); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }

        // Migration: add artifact telemetry columns to yearly_metrics (M5 W4).
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddArtifactsCreatedYtd); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddArtifactsDestroyedYtd); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddArtifactsTransferredYtd); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddLivingArtifacts); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddLostArtifacts); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
        try { _conn.Execute(DatabaseSchema.MigrateYearlyMetricsAddArtifactsPerSettlement); }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* column already exists */ }
    }

    /// <summary>
    /// Writes the entire classified event batch (events + causal edges + entity cross-refs)
    /// in a single SQLite transaction. Returns copies of the events with DB-assigned Ids.
    /// </summary>
    public IReadOnlyList<SimEvent> BatchWriteAll(IReadOnlyList<(PendingEvent Pe, SimEvent Ev)> batch)
    {
        if (batch.Count == 0) return Array.Empty<SimEvent>();

        var result = new List<SimEvent>(batch.Count);
        using var tx = _conn.BeginTransaction();

        foreach (var (_, ev) in batch)
        {
            long id = _conn.ExecuteScalar<long>(_insertEventSql, new
            {
                Type             = (int)ev.Type,
                ev.TypeName,
                ev.Domain,
                ev.Year,
                Season           = (int)ev.Season,
                ev.Tick,
                LocationX        = ev.Location?.X,
                LocationY        = ev.Location?.Y,
                TierInvolvement  = (int)ev.TierInvolvement,
                VerbClass        = (int)ev.VerbClass,
                PopulationImpact = (int)ev.PopulationImpact,
                IsFirstOfKind    = ev.IsFirstOfKind ? 1 : 0,
                IsGodMode        = ev.IsGodMode ? 1 : 0,
                ActorId          = ev.ActorId == 0 ? (long?)null : ev.ActorId,
                ev.ActorName,
                CivId             = ev.CivId == 0 ? (long?)null : ev.CivId,
                ev.SettlementName,
                ev.PayloadJson,
                ev.SignificanceScore
            }, tx);
            result.Add(ev with { Id = new EventId(id) });
        }

        for (int i = 0; i < batch.Count; i++)
        {
            var pe    = batch[i].Pe;
            long evId = result[i].Id.Value;
            if (pe.CauseEventId is { } causeId && causeId.Value > 0)
                _conn.Execute(_insertEdgeSql,
                    new { PredecessorId = causeId.Value, SuccessorId = evId }, tx);
        }

        for (int i = 0; i < batch.Count; i++)
        {
            var pe    = batch[i].Pe;
            long evId = result[i].Id.Value;

            if (pe.PrimaryEntityIds is { Count: > 0 } primary)
                foreach (long eid in primary)
                    _conn.Execute(_insertEntitySql,
                        new { EventId = evId, EntityId = eid, Role = "Primary" }, tx);

            if (pe.SecondaryEntityIds is { Count: > 0 } secondary)
                foreach (long eid in secondary)
                    _conn.Execute(_insertEntitySql,
                        new { EventId = evId, EntityId = eid, Role = "Secondary" }, tx);
        }

        tx.Commit();
        return result;
    }

    /// <summary>
    /// Inserts events in a single transaction. Returns copies with DB-assigned Ids.
    /// Prefer <see cref="BatchWriteAll"/> when causal edges and entity refs are also needed.
    /// </summary>
    public IReadOnlyList<SimEvent> BatchInsert(IEnumerable<SimEvent> events)
    {
        var result = new List<SimEvent>();
        using var tx = _conn.BeginTransaction();

        foreach (var ev in events)
        {
            long id = _conn.ExecuteScalar<long>(_insertEventSql, new
            {
                Type             = (int)ev.Type,
                ev.TypeName,
                ev.Domain,
                ev.Year,
                Season           = (int)ev.Season,
                ev.Tick,
                LocationX        = ev.Location?.X,
                LocationY        = ev.Location?.Y,
                TierInvolvement  = (int)ev.TierInvolvement,
                VerbClass        = (int)ev.VerbClass,
                PopulationImpact = (int)ev.PopulationImpact,
                IsFirstOfKind    = ev.IsFirstOfKind ? 1 : 0,
                IsGodMode        = ev.IsGodMode ? 1 : 0,
                ActorId          = ev.ActorId == 0 ? (long?)null : ev.ActorId,
                ev.ActorName,
                CivId             = ev.CivId == 0 ? (long?)null : ev.CivId,
                ev.SettlementName,
                ev.PayloadJson,
                ev.SignificanceScore
            }, tx);
            result.Add(ev with { Id = new EventId(id) });
        }

        tx.Commit();
        return result;
    }

    private const string _insertEventSql = """
        INSERT INTO Events
            (Type, TypeName, Domain, Year, Season, Tick, LocationX, LocationY,
             TierInvolvement, VerbClass, PopulationImpact, IsFirstOfKind, IsGodMode,
             ActorId, ActorName, CivId, SettlementName, PayloadJson, SignificanceScore)
        VALUES
            (@Type, @TypeName, @Domain, @Year, @Season, @Tick, @LocationX, @LocationY,
             @TierInvolvement, @VerbClass, @PopulationImpact, @IsFirstOfKind, @IsGodMode,
             @ActorId, @ActorName, @CivId, @SettlementName, @PayloadJson, @SignificanceScore);
        SELECT last_insert_rowid();
        """;

    private const string _insertEdgeSql = """
        INSERT OR IGNORE INTO CausalEdges (PredecessorId, SuccessorId)
        SELECT @PredecessorId, @SuccessorId
        WHERE EXISTS (SELECT 1 FROM Events WHERE Id = @PredecessorId);
        """;

    private const string _insertEntitySql = """
        INSERT OR IGNORE INTO EventEntities (EventId, EntityId, Role)
        VALUES (@EventId, @EntityId, @Role);
        """;

    public void InsertCausalEdges(IEnumerable<(long PredecessorId, long SuccessorId)> edges)
    {
        using var tx = _conn.BeginTransaction();
        foreach (var (pred, succ) in edges)
            _conn.Execute(_insertEdgeSql, new { PredecessorId = pred, SuccessorId = succ }, tx);
        tx.Commit();
    }

    public void InsertEventEntities(IEnumerable<(long EventId, long EntityId)> pairs)
    {
        using var tx = _conn.BeginTransaction();
        foreach (var (evId, entId) in pairs)
            _conn.Execute(_insertEntitySql, new { EventId = evId, EntityId = entId, Role = "Primary" }, tx);
        tx.Commit();
    }

    /// <summary>
    /// Builds all pre-aggregated summary tables (CharacterSummaries, CivSummaries, Eras,
    /// SuccessionChain, Dynasties) and populates inferred CausalEdges from event patterns.
    /// Also runs the retroactive significance rescore pass.
    /// Call once at end of sim or on demand.
    /// </summary>
    public void BuildSummaries()
    {
        SummaryBuilder.BuildCharacterSummaries(_conn);
        SummaryBuilder.BuildCivSummaries(_conn);
        SummaryBuilder.BuildSuccessionChain(_conn);
        SummaryBuilder.BuildDynasties(_conn);
        SummaryBuilder.BuildEras(_conn);
        CausalEdgeBuilder.BuildCausalEdges(_conn);
        SignificanceRescoringPass.Run(_conn);
        Interlocked.Increment(ref _summaryVersion);
    }

    /// <summary>
    /// Writes a cultural trait assignment for a civilization into the CivTraits table.
    /// Called by CivTracker when a new trait is assigned so the DB stays in sync.
    /// </summary>
    public void WriteCivTrait(long civId, string trait, int year)
    {
        _conn.Execute("""
            INSERT OR IGNORE INTO CivTraits (CivId, Trait, YearSet)
            VALUES (@CivId, @Trait, @Year);
            """, new { CivId = civId, Trait = trait, Year = year });
    }

    /// <summary>
    /// Writes (or overwrites, if one already exists for this cell) one sparse local-tile delta
    /// (M11 11.5). INSERT OR REPLACE on the (WorldTile, Chunk, Local) primary key means the delta
    /// overlay stores at most one row per modified cell, never a growing log.
    /// </summary>
    public void WriteLocalTileDelta(LocalTileDelta delta)
    {
        _conn.Execute("""
            INSERT OR REPLACE INTO LocalTileDeltas (
                WorldTileX, WorldTileY, ChunkX, ChunkY, LocalX, LocalY, ChangeType, PayloadJson
            ) VALUES (
                @WorldTileX, @WorldTileY, @ChunkX, @ChunkY, @LocalX, @LocalY, @ChangeType, @PayloadJson
            );
            """, new
        {
            WorldTileX = delta.Chunk.WorldTile.X,
            WorldTileY = delta.Chunk.WorldTile.Y,
            delta.Chunk.ChunkX,
            delta.Chunk.ChunkY,
            LocalX = delta.Local.X,
            LocalY = delta.Local.Y,
            ChangeType = (int)delta.ChangeType,
            delta.PayloadJson,
        });
    }

    /// <summary>
    /// Reads every persisted delta for one chunk, for <see cref="WorldEngine.Sim.WorldGen.LocalTileDeltaApplier"/>
    /// to apply on top of a freshly-regenerated <see cref="LocalChunk"/>. Empty for a chunk that
    /// was never modified — the common case, since deltas are sparse.
    /// </summary>
    public IReadOnlyList<LocalTileDelta> LoadLocalTileDeltas(ChunkCoord chunk)
    {
        return Reader.Query<LocalTileDeltaRow>("""
            SELECT LocalX, LocalY, ChangeType, PayloadJson FROM LocalTileDeltas
            WHERE WorldTileX = @WorldTileX AND WorldTileY = @WorldTileY
              AND ChunkX = @ChunkX AND ChunkY = @ChunkY;
            """, new
        {
            WorldTileX = chunk.WorldTile.X,
            WorldTileY = chunk.WorldTile.Y,
            chunk.ChunkX,
            chunk.ChunkY,
        })
        .Select(r => new LocalTileDelta(
            chunk, new LocalTileCoord((byte)r.LocalX, (byte)r.LocalY), (LocalChangeType)r.ChangeType, r.PayloadJson))
        .ToList();
    }

    /// <summary>
    /// Writes one row to the <c>yearly_metrics</c> table. Called once per in-game year by
    /// <see cref="WorldEngine.Sim.Simulation.MetricsCollector"/>. Uses INSERT OR REPLACE so
    /// re-running metrics on the same year (e.g. after a load) is idempotent.
    /// </summary>
    public void WriteMetricsRow(YearlyMetricsRow row)
    {
        _conn.Execute("""
            INSERT OR REPLACE INTO yearly_metrics (
                year, world_population, active_civs, collapsed_civs,
                settlements_total, settlements_founded_ytd, settlements_abandoned_ytd,
                settlements_conquered_ytd, deaths_starvation, deaths_disease,
                deaths_war, deaths_other, mean_food_ratio, min_food_ratio,
                settlements_in_shortage, settlements_in_crisis, active_diseases,
                wars_active, wars_declared_ytd, wars_ended_truce_ytd,
                wars_ended_conquest_ytd, tier1_count, tier2_count,
                goals_formed_ytd, goals_resolved_ytd, mean_wellbeing,
                max_cities_per_civ_actual, mean_cities_per_civ,
                secessions_ytd, mean_unrest, civ_border_pairs,
                artifacts_created_ytd, artifacts_destroyed_ytd, artifacts_transferred_ytd,
                living_artifacts, lost_artifacts, artifacts_per_settlement
            ) VALUES (
                @Year, @WorldPopulation, @ActiveCivs, @CollapsedCivs,
                @SettlementsTotal, @SettlementsFoundedYtd, @SettlementsAbandonedYtd,
                @SettlementsConqueredYtd, @DeathsStarvation, @DeathsDisease,
                @DeathsWar, @DeathsOther, @MeanFoodRatio, @MinFoodRatio,
                @SettlementsInShortage, @SettlementsInCrisis, @ActiveDiseases,
                @WarsActive, @WarsDeclaredYtd, @WarsEndedTruceYtd,
                @WarsEndedConquestYtd, @Tier1Count, @Tier2Count,
                @GoalsFormedYtd, @GoalsResolvedYtd, @MeanWellbeing,
                @MaxCitiesPerCivActual, @MeanCitiesPerCiv,
                @SecessionsYtd, @MeanUnrest, @CivBorderPairs,
                @ArtifactsCreatedYtd, @ArtifactsDestroyedYtd, @ArtifactsTransferredYtd,
                @LivingArtifacts, @LostArtifacts, @ArtifactsPerSettlement
            );
            """, row);
    }

    /// <summary>
    /// Returns the final row in <c>yearly_metrics</c> (highest year), or null if no rows exist.
    /// Used by the headless runner summary to read final-year metrics.
    /// </summary>
    public YearlyMetricsRow? GetLastMetricsRow()
    {
        return _conn.QuerySingleOrDefault<YearlyMetricsRow>(
            "SELECT * FROM yearly_metrics ORDER BY year DESC LIMIT 1;");
    }

    /// <summary>
    /// Returns the number of rows in <c>yearly_metrics</c>. Used by tests.
    /// </summary>
    public int GetMetricsRowCount() =>
        _conn.ExecuteScalar<int>("SELECT COUNT(*) FROM yearly_metrics;");

    /// <summary>
    /// Returns all rows in <c>yearly_metrics</c> ordered by year ascending.
    /// Used by tests and the balance regression harness.
    /// </summary>
    public IReadOnlyList<YearlyMetricsRow> GetAllMetricsRows() =>
        _conn.Query<YearlyMetricsRow>("SELECT * FROM yearly_metrics ORDER BY year;").ToList();

    /// <summary>
    /// Returns the metrics row for the given year, or null if not present.
    /// Used by the balance regression harness to check specific checkpoint years.
    /// </summary>
    public YearlyMetricsRow? GetMetricsRowForYear(int year) =>
        _conn.QuerySingleOrDefault<YearlyMetricsRow>(
            "SELECT * FROM yearly_metrics WHERE year=@year;", new { year });

    /// <summary>
    /// Returns the number of events with the given TypeName string. Used by tests.
    /// </summary>
    public int CountEventsOfType(string typeName) =>
        _conn.ExecuteScalar<int>("SELECT COUNT(*) FROM Events WHERE TypeName=@typeName;",
            new { typeName });

    /// <summary>
    /// Connection for queries made off the sim thread. A SqliteConnection is not thread-safe, so
    /// the UI reads through its own; WAL mode lets it read while the sim writes. An in-memory
    /// database exists only on the writer connection, so tests share that one.
    /// </summary>
    private SqliteConnection Reader
    {
        get
        {
            if (_dbPath == ":memory:") return _conn;
            if (_reader is null)
            {
                _reader = new SqliteConnection(_conn.ConnectionString);
                _reader.Open();
            }
            return _reader;
        }
    }

    /// <summary>Distinct event types already recorded.</summary>
    public IReadOnlyList<EventType> GetRecordedTypes() =>
        _conn.Query<int>("SELECT DISTINCT Type FROM Events;").Select(t => (EventType)t).ToList();

    /// <summary>
    /// Returns a <see cref="IHistoryQuery"/> backed by the current database connection.
    /// Call <see cref="BuildSummaries"/> before using the returned service to ensure
    /// summary tables are populated.
    /// </summary>
    public IHistoryQuery GetHistoryQuery() => new HistoryQueryService(Reader, () => Volatile.Read(ref _summaryVersion));

    // ---- IHistoryGraphReadOnly ----

    public SimEvent? GetEvent(EventId id)
    {
        var row = _conn.QuerySingleOrDefault<EventRow>(
            $"{SelectColumns} WHERE Id = @Id;", new { Id = id.Value });
        return row is null ? null : MapRow(row);
    }

    public IEnumerable<SimEvent> GetEventsByYear(int year) =>
        Query($"{SelectColumns} WHERE Year = @year ORDER BY Id;", new { year });

    public IEnumerable<SimEvent> GetEventsByYearRange(int fromYear, int toYear) =>
        Query($"{SelectColumns} WHERE Year >= @fromYear AND Year <= @toYear ORDER BY Id;", new { fromYear, toYear });

    public IEnumerable<SimEvent> GetHeadlineEvents(int fromYear, int toYear) =>
        Query($"{SelectColumns} WHERE TierInvolvement = @tier AND Year >= @fromYear AND Year <= @toYear ORDER BY Id;",
            new { tier = (int)EventTier.Headline, fromYear, toYear });

    public IEnumerable<SimEvent> GetEventsByLocation(TileCoord coord, int radiusWorldTiles = 0)
    {
        return Query(
            $"{SelectColumns} WHERE LocationX IS NOT NULL " +
            "AND LocationX >= @minX AND LocationX <= @maxX " +
            "AND LocationY >= @minY AND LocationY <= @maxY ORDER BY Id;",
            new
            {
                minX = coord.X - radiusWorldTiles, maxX = coord.X + radiusWorldTiles,
                minY = coord.Y - radiusWorldTiles, maxY = coord.Y + radiusWorldTiles
            });
    }

    public IEnumerable<SimEvent> GetCausalPredecessors(EventId eventId) =>
        Query($"{SelectColumns} WHERE Id IN (SELECT PredecessorId FROM CausalEdges WHERE SuccessorId = @id) ORDER BY Id;",
            new { id = eventId.Value });

    public IEnumerable<SimEvent> GetCausalSuccessors(EventId eventId) =>
        Query($"{SelectColumns} WHERE Id IN (SELECT SuccessorId FROM CausalEdges WHERE PredecessorId = @id) ORDER BY Id;",
            new { id = eventId.Value });

    public IEnumerable<SimEvent> GetCausalChain(EventId eventId, int maxDepth = 10)
    {
        var visited  = new HashSet<long>();
        var ordered  = new List<SimEvent>();
        var frontier = new Queue<(long id, int depth)>();
        frontier.Enqueue((eventId.Value, 0));

        while (frontier.Count > 0)
        {
            var (id, depth) = frontier.Dequeue();
            if (!visited.Add(id)) continue;

            var ev = GetEvent(new EventId(id));
            if (ev is not null) ordered.Add(ev);

            if (depth >= maxDepth) continue;

            var successorIds = _conn.Query<long>(
                "SELECT SuccessorId FROM CausalEdges WHERE PredecessorId = @id ORDER BY SuccessorId;",
                new { id });
            foreach (var s in successorIds)
                if (!visited.Contains(s))
                    frontier.Enqueue((s, depth + 1));
        }

        return ordered;
    }

    public IEnumerable<SimEvent> GetEventsByType(EventType type, int fromYear = 0, int toYear = int.MaxValue) =>
        Query($"{SelectColumns} WHERE Type = @type AND Year >= @fromYear AND Year <= @toYear ORDER BY Id;",
            new { type = (int)type, fromYear, toYear });

    public IEnumerable<SimEvent> GetEventsByTier(EventTier tier, int fromYear = 0, int toYear = int.MaxValue) =>
        Query($"{SelectColumns} WHERE TierInvolvement = @tier AND Year >= @fromYear AND Year <= @toYear ORDER BY Id;",
            new { tier = (int)tier, fromYear, toYear });

    public IEnumerable<SimEvent> GetEventsByVerbClass(VerbClass verbClass, int fromYear = 0, int toYear = int.MaxValue) =>
        Query($"{SelectColumns} WHERE VerbClass = @verbClass AND Year >= @fromYear AND Year <= @toYear ORDER BY Id;",
            new { verbClass = (int)verbClass, fromYear, toYear });

    public IEnumerable<SimEvent> GetFirstOfKindEvents(int fromYear = 0, int toYear = int.MaxValue) =>
        Query($"{SelectColumns} WHERE IsFirstOfKind = 1 AND Year >= @fromYear AND Year <= @toYear ORDER BY Id;",
            new { fromYear, toYear });

    /// <summary>
    /// Removes all events and causal edges while keeping the schema intact.
    /// </summary>
    public void Truncate()
    {
        _conn.Execute("DELETE FROM EventEntities;");
        _conn.Execute("DELETE FROM CausalEdges;");
        _conn.Execute("DELETE FROM Events;");
        _conn.Execute("DELETE FROM CharacterSummaries;");
        _conn.Execute("DELETE FROM CivSummaries;");
        _conn.Execute("DELETE FROM Eras;");
        _conn.Execute("DELETE FROM SuccessionChain;");
        _conn.Execute("DELETE FROM Dynasties;");
        _conn.Execute("DELETE FROM CivTraits;");
        _conn.Execute("DELETE FROM LocalTileDeltas;");
        _conn.Execute("PRAGMA wal_checkpoint(TRUNCATE);");
    }

    public void Dispose()
    {
        _reader?.Dispose();
        _conn.Dispose();
    }

    // ---- helpers ----

    private const string SelectColumns =
        "SELECT Id, Type, TypeName, Domain, Year, Season, Tick, LocationX, LocationY, " +
        "TierInvolvement, VerbClass, PopulationImpact, IsFirstOfKind, IsGodMode, " +
        "ActorId, ActorName, CivId, SettlementName, PayloadJson, SignificanceScore FROM Events";

    private IEnumerable<SimEvent> Query(string sql, object param) =>
        _conn.Query<EventRow>(sql, param).Select(MapRow).ToList();

    private static SimEvent MapRow(EventRow r) => new()
    {
        Id               = new EventId(r.Id),
        Type             = (EventType)r.Type,
        TypeName         = r.TypeName,
        Domain           = r.Domain,
        Year             = r.Year,
        Season           = (Season)r.Season,
        Tick             = r.Tick,
        Location         = r.LocationX.HasValue && r.LocationY.HasValue
                               ? new TileCoord(r.LocationX.Value, r.LocationY.Value)
                               : null,
        TierInvolvement  = (EventTier)r.TierInvolvement,
        VerbClass        = (VerbClass)r.VerbClass,
        PopulationImpact = (PopulationImpact)r.PopulationImpact,
        IsFirstOfKind    = r.IsFirstOfKind != 0,
        IsGodMode        = r.IsGodMode != 0,
        ActorId          = r.ActorId ?? 0,
        ActorName        = r.ActorName,
        CivId            = r.CivId ?? 0,
        SettlementName   = r.SettlementName,
        PayloadJson      = r.PayloadJson,
        SignificanceScore = r.SignificanceScore
    };

    private sealed class EventRow
    {
        public long Id { get; init; }
        public int Type { get; init; }
        public string TypeName { get; init; } = "";
        public string Domain { get; init; } = "";
        public int Year { get; init; }
        public int Season { get; init; }
        public long Tick { get; init; }
        public int? LocationX { get; init; }
        public int? LocationY { get; init; }
        public int TierInvolvement { get; init; }
        public int VerbClass { get; init; }
        public int PopulationImpact { get; init; }
        public int IsFirstOfKind { get; init; }
        public int IsGodMode { get; init; }
        public long? ActorId { get; init; }
        public string? ActorName { get; init; }
        public long? CivId { get; init; }
        public string? SettlementName { get; init; }
        public string PayloadJson { get; init; } = "{}";
        public float SignificanceScore { get; init; }
    }

    private sealed class LocalTileDeltaRow
    {
        public int LocalX { get; init; }
        public int LocalY { get; init; }
        public int ChangeType { get; init; }
        public string PayloadJson { get; init; } = "{}";
    }
}
