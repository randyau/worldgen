using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace WorldEngine.Sim.Persistence;

// MAP: yearly_metrics DDL, insert and column migration, all derived from YearlyMetricsRow.
/// <summary>
/// The <c>yearly_metrics</c> table mirrors <see cref="YearlyMetricsRow"/>: one column per property,
/// snake_case. Adding a metric means adding a property and filling it in MetricsCollector.
/// </summary>
internal static class YearlyMetricsSchema
{
    private sealed record Column(string Name, string Property, string Type, string Default);

    private static readonly Column[] Columns = typeof(YearlyMetricsRow)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(ToColumn)
        .ToArray();

    /// <summary>Creates the table if it does not exist.</summary>
    public static readonly string Create =
        "CREATE TABLE IF NOT EXISTS yearly_metrics (" +
        string.Join(", ", Columns.Select(c => c.Name == "year"
            ? "year INTEGER PRIMARY KEY"
            : $"{c.Name} {c.Type} NOT NULL DEFAULT {c.Default}")) +
        ");";

    /// <summary>Writes one row, replacing any row for the same year.</summary>
    public static readonly string Insert =
        $"INSERT OR REPLACE INTO yearly_metrics ({string.Join(", ", Columns.Select(c => c.Name))}) " +
        $"VALUES ({string.Join(", ", Columns.Select(c => "@" + c.Property))});";

    /// <summary>Adds columns that a database written by an older version lacks.</summary>
    public static void AddMissingColumns(SqliteConnection conn)
    {
        var existing = conn.Query<string>("SELECT name FROM pragma_table_info('yearly_metrics');")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var c in Columns.Where(c => !existing.Contains(c.Name)))
            conn.Execute($"ALTER TABLE yearly_metrics ADD COLUMN {c.Name} {c.Type} NOT NULL DEFAULT {c.Default};");
    }

    private static Column ToColumn(PropertyInfo p)
    {
        string name = Regex.Replace(p.Name, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant();
        bool real = p.PropertyType == typeof(float);
        object value = p.GetValue(new YearlyMetricsRow())!;
        string fallback = real
            ? ((float)value).ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture)
            : value.ToString()!;
        return new Column(name, p.Name, real ? "REAL" : "INTEGER", fallback);
    }
}
