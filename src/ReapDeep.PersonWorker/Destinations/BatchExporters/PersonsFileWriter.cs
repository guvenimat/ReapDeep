using System.Buffers;
using System.IO.Compression;
using System.Text.Json;

namespace ReapDeep.PersonWorker.Destinations;

public static class PersonsFileWriter
{
    public static async Task<long> WriteAsync(string path, long projectId, IAsyncEnumerable<WarehousePersonRecord> rows, bool gzip, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81_920, useAsync: true);
        if (!gzip) return await WriteRowsAsync(file, projectId, rows, ct);
        await using var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
        var count = await WriteRowsAsync(compressed, projectId, rows, ct);
        await compressed.FlushAsync(ct);
        return count;
    }

    static async Task<long> WriteRowsAsync(Stream output, long projectId, IAsyncEnumerable<WarehousePersonRecord> rows, CancellationToken ct)
    {
        var count = 0L;
        await foreach (var row in rows.WithCancellation(ct))
        {
            var buffer = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("project_id", projectId);
                writer.WriteString("person_id", row.Id.ToString());
                writer.WriteBoolean("is_identified", row.IsIdentified);
                writer.WriteString("properties", row.Properties);
                writer.WriteString("created_at", row.CreatedAt.ToString("o"));
                writer.WriteString("updated_at", row.UpdatedAt.ToString("o"));
                writer.WriteStartArray("distinct_ids");
                foreach (var distinctId in row.DistinctIds) writer.WriteStringValue(distinctId);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            await output.WriteAsync(buffer.WrittenMemory, ct);
            await output.WriteAsync("\n"u8.ToArray(), ct);
            count++;
        }
        return count;
    }
}
