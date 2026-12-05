using MySqlConnector;
using ReapDeep.Analytics.Sql;
using ReapDeep.PersonWorker.Infrastructure;

namespace ReapDeep.PersonWorker.Destinations;

public sealed record ExportRow(
    string Event,
    string EventId,
    DateTime Timestamp,
    string DistinctId,
    string Person,
    string? SessionId,
    string? Ip,
    string? Lib,
    string? LibVersion,
    string? ItemId,
    string? Properties);

public sealed class DestinationExportRepository(StarRocksStore? store)
{
    public async Task<List<ExportRow>> ReadPageAsync(long projectId, DateTime from, DateTime to, DateTime afterTimestamp, string afterEventId,
        int limit, CancellationToken ct)
    {
        if (store is null) throw new InvalidOperationException("StarRocks is not configured");
        var builder = new SqlBuilder(projectId, from, to);
        var query = ExportSql.EventsForDay(builder, afterTimestamp, afterEventId, limit);
        return await store.QueryAsync(query, Read, ct);
    }

    static ExportRow Read(MySqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetDateTime(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetString(10));
}
