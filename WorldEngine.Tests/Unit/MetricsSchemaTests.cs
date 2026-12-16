using Microsoft.Data.Sqlite;
using WorldEngine.Sim.Persistence;

namespace WorldEngine.Tests.Unit;

public class MetricsSchemaTests
{
    [Fact]
    public void OlderMetricsTable_GainsMissingColumns_AndKeepsItsRows()
    {
        var dir = Directory.CreateTempSubdirectory("metrics-schema");
        try
        {
            string path = Path.Combine(dir.FullName, "world.db");
            using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    "CREATE TABLE yearly_metrics (year INTEGER PRIMARY KEY, world_population INTEGER NOT NULL DEFAULT 0);" +
                    "INSERT INTO yearly_metrics VALUES (1, 500);";
                cmd.ExecuteNonQuery();
            }

            using var store = new EventStore(path);
            store.WriteMetricsRow(new YearlyMetricsRow { Year = 2, SecessionsYtd = 3 });

            var rows = store.GetAllMetricsRows();
            rows.Select(r => r.WorldPopulation).Should().Equal(500, 0);
            rows[0].MeanFoodRatio.Should().Be(1f);
            rows[1].SecessionsYtd.Should().Be(3);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
