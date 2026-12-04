using Dapper;
using Npgsql;

namespace ReapDeep.Recommender.Projects;

public sealed class ProjectKeyRepository(NpgsqlDataSource db)
{
    public sealed record ProjectKeyRecord(string PublicKey, long Id, string? RecommendationSecret);
    public sealed record ServerKeyRecord(string KeyHash, long ProjectId);

    public async Task<(List<ProjectKeyRecord> Projects, List<ServerKeyRecord> ServerKeys)> LoadAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var projects = await conn.QueryAsync<ProjectKeyRecord>("SELECT public_key, id, recommendation_secret FROM projects");
        var serverKeys = await conn.QueryAsync<ServerKeyRecord>("SELECT key_hash, project_id FROM api_keys WHERE scope = 'server' AND revoked_at IS NULL");
        return (projects.AsList(), serverKeys.AsList());
    }
}
