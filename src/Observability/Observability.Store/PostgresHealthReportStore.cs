using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Observability.Core.Health;

namespace Observability.Store;

/// <summary>
/// Scan reports in the control plane's database (the table is created with the rest of the schema). Reports older
/// than <see cref="Retention"/> are dropped when a newer one arrives.
/// </summary>
/// <param name="data">Data source.</param>
/// <param name="schema">Schema name (a lower-case identifier).</param>
public sealed class PostgresHealthReportStore(NpgsqlDataSource data, string schema) : IHealthReportStore
{
    /// <summary>How long reports are kept.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _s = Schema.Validate(schema);

    /// <inheritdoc />
    public async Task SaveAsync(StoredHealthReport report, CancellationToken cancellationToken)
    {
        await using var connection = await data.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection)
        {
            BatchCommands =
            {
                new NpgsqlBatchCommand($"INSERT INTO {_s}.health_reports (id, source, generated_at, received_at, reported_by, body) VALUES ($1, $2, $3, $4, $5, $6)")
                {
                    Parameters =
                    {
                        new() { Value = report.Id },
                        new() { Value = report.Report.Source },
                        new() { Value = report.Report.GeneratedAt.ToUniversalTime() },
                        new() { Value = report.ReceivedAt.ToUniversalTime() },
                        new() { Value = report.ReportedBy },
                        new() { Value = JsonSerializer.Serialize(report.Report, Json), NpgsqlDbType = NpgsqlDbType.Jsonb },
                    },
                },
                new NpgsqlBatchCommand($"DELETE FROM {_s}.health_reports WHERE received_at < $1")
                {
                    Parameters = { new() { Value = (report.ReceivedAt - Retention).ToUniversalTime() } },
                },
            },
        };
        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredHealthReport>> LatestAsync(CancellationToken cancellationToken)
    {
        await using var command = data.CreateCommand($"""
            SELECT DISTINCT ON (source) id, received_at, reported_by, body::text
            FROM {_s}.health_reports ORDER BY source, generated_at DESC
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var reports = new List<StoredHealthReport>();
        while (await reader.ReadAsync(cancellationToken))
        {
            reports.Add(new StoredHealthReport(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2),
                JsonSerializer.Deserialize<HealthReport>(reader.GetString(3), Json)!));
        }

        return reports;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthHistoryPoint>> HistoryAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var command = data.CreateCommand($"SELECT body::text FROM {_s}.health_reports WHERE generated_at >= $1 ORDER BY generated_at LIMIT 1000");
        command.Parameters.Add(new() { Value = since.ToUniversalTime() });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var points = new List<HealthHistoryPoint>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var report = JsonSerializer.Deserialize<HealthReport>(reader.GetString(0), Json)!;
            points.Add(new HealthHistoryPoint(report.Source, report.GeneratedAt,
                report.Components.Aggregate(SeverityCounts.None, (sum, c) => sum + c.Counts),
                report.Components.Aggregate(SeverityCounts.None, (sum, c) => sum + c.Fixable)));
        }

        return points;
    }
}
