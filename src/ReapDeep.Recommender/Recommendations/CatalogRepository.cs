using Dapper;
using Npgsql;

namespace ReapDeep.Recommender.Recommendations;

public sealed class CatalogRepository(NpgsqlDataSource db)
{
    public sealed record VersionRecord(long ProjectId, long Items, DateTime? ItemsUpdated, DateTime? Calculated);
    public sealed record ItemRecord(string ItemId, string Title, string Category, decimal? Price, string Currency, bool InStock, string Url, string ImageUrl);
    public sealed record ListRecord(string Model, string SourceItemId, string RecommendedItems);

    public async Task<List<VersionRecord>> VersionsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<VersionRecord>("""
            SELECT p.id AS project_id,
                   (SELECT count(*) FROM items i WHERE i.project_id = p.id) AS items,
                   (SELECT max(i.updated_at) FROM items i WHERE i.project_id = p.id) AS items_updated,
                   (SELECT max(r.calculated_at) FROM recommendation_runs r WHERE r.project_id = p.id) AS calculated
            FROM projects p
            """)).AsList();
    }

    public async Task<List<ItemRecord>> ItemsAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ItemRecord>(
            "SELECT item_id, title, category, price, currency, in_stock, url, image_url FROM items WHERE project_id = @ProjectId",
            new { ProjectId = projectId })).AsList();
    }

    public async Task<List<ListRecord>> ListsAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ListRecord>(
            "SELECT model, source_item_id, recommended_items::text AS recommended_items FROM item_recommendations WHERE project_id = @ProjectId",
            new { ProjectId = projectId })).AsList();
    }
}
