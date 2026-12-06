using Npgsql;
using NpgsqlTypes;

namespace ReapDeep.Ingestion.Privacy;

public sealed class SensitiveDataRepository(NpgsqlDataSource db)
{
    const int MaxTitle = 200;
    const int MaxBody = 500;

    public async Task WriteAsync(List<SensitiveFinding> findings, CancellationToken ct)
    {
        if (findings.Count == 0) return;
        var now = DateTime.UtcNow;
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var finding in findings)
        {
            await using var upsert = new NpgsqlCommand("""
                INSERT INTO sensitive_data_findings (project_id, scope, property, kind, example_event, hits, first_seen_at, last_seen_at)
                VALUES ($1, $2, $3, $4, $5, 1, $6, $6)
                ON CONFLICT (project_id, scope, property, kind) DO UPDATE SET
                    hits = sensitive_data_findings.hits + 1,
                    last_seen_at = GREATEST(sensitive_data_findings.last_seen_at, EXCLUDED.last_seen_at)
                RETURNING (xmax = 0)
                """, conn, tx);
            upsert.Parameters.Add(new NpgsqlParameter<long> { TypedValue = finding.ProjectId });
            upsert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = finding.Scope });
            upsert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = finding.Property });
            upsert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = finding.Kind });
            upsert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = finding.Event });
            upsert.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = now, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            if ((bool)(await upsert.ExecuteScalarAsync(ct))!) await NotifyAsync(conn, tx, finding, ct);
        }
        await tx.CommitAsync(ct);
    }

    static async Task NotifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, SensitiveFinding finding, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO notifications (project_id, kind, title, body, link) VALUES ($1, $2, $3, $4, $5)
            """, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = finding.ProjectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ReapDeep.Analytics.Privacy.SensitiveDataRules.NotificationKind });
        cmd.Parameters.Add(new NpgsqlParameter<string>
        {
            TypedValue = Cut($"Possible personal data in {finding.Scope} property {finding.Property}", MaxTitle),
        });
        cmd.Parameters.Add(new NpgsqlParameter<string>
        {
            TypedValue = Cut($"{finding.Kind} values were detected. Remove them at the source or turn off the check in Settings.", MaxBody),
        });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = "#/events" });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
