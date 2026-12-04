using Dapper;
using Npgsql;

namespace ReapDeep.Ingestion.Projects;

public sealed class ProjectKeyRepository(NpgsqlDataSource db)
{
    public sealed record ProjectKeyRecord(string PublicKey, long Id, bool AnonymizeIp, int? IngestEventsPerSecond);
    public sealed record ServerKeyRecord(string KeyHash, long Id, bool AnonymizeIp, int? IngestEventsPerSecond);

    public async Task<(List<ProjectKeyRecord> Projects, List<ServerKeyRecord> ServerKeys)> LoadAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var projects = await conn.QueryAsync<ProjectKeyRecord>("SELECT public_key, id, anonymize_ip, ingest_events_per_second FROM projects");
        var serverKeys = await conn.QueryAsync<ServerKeyRecord>("""
            SELECT k.key_hash, p.id, p.anonymize_ip, p.ingest_events_per_second
            FROM api_keys k JOIN projects p ON p.id = k.project_id
            WHERE k.scope = 'server' AND k.revoked_at IS NULL
            """);
        return (projects.AsList(), serverKeys.AsList());
    }
}
