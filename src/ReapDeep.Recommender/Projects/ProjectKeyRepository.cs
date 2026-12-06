using Dapper;
using Npgsql;

namespace ReapDeep.Recommender.Projects;

public sealed class ProjectKeyRepository(NpgsqlDataSource db)
{
    public sealed record ProjectKeyRecord(string PublicKey, long Id, string? RecommendationSecret, string DataRegion);
    public sealed record ServerKeyRecord(string KeyHash, long ProjectId, string DataRegion);

    public async Task<(List<ProjectKeyRecord> Projects, List<ServerKeyRecord> ServerKeys)> LoadAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var projects = await conn.QueryAsync<ProjectKeyRecord>("SELECT public_key, id, recommendation_secret, data_region FROM projects");
        var serverKeys = await conn.QueryAsync<ServerKeyRecord>("""
            SELECT k.key_hash, k.project_id, p.data_region FROM api_keys k JOIN projects p ON p.id = k.project_id
            WHERE k.scope = 'server' AND k.revoked_at IS NULL
            """);
        return (projects.AsList(), serverKeys.AsList());
    }
}
