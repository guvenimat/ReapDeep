using System.Buffers;
using System.IO.Compression;
using System.Text.Json;

namespace ReapDeep.PersonWorker.Destinations;

public static class WarehouseEventFileWriter
{
    public static async Task<long> WriteAsync(string path, long projectId, IAsyncEnumerable<ExportRow> rows, bool gzip, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81_920, useAsync: true);
        if (!gzip) return await WriteRowsAsync(file, projectId, rows, ct);
        await using var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
        var count = await WriteRowsAsync(compressed, projectId, rows, ct);
        await compressed.FlushAsync(ct);
        return count;
    }

    static async Task<long> WriteRowsAsync(Stream output, long projectId, IAsyncEnumerable<ExportRow> rows, CancellationToken ct)
    {
        var count = 0L;
        await foreach (var row in rows.WithCancellation(ct))
        {
            var buffer = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("project_id", projectId);
                writer.WriteString("event", row.Event);
                writer.WriteString("event_id", row.EventId);
                writer.WriteString("timestamp", row.Timestamp.ToString("o"));
                writer.WriteString("distinct_id", row.DistinctId);
                writer.WriteString("person", row.Person);
                WriteNullable(writer, "session_id", row.SessionId);
                WriteNullable(writer, "ip", row.Ip);
                WriteNullable(writer, "lib", row.Lib);
                WriteNullable(writer, "lib_version", row.LibVersion);
                WriteNullable(writer, "item_id", row.ItemId);
                WriteNullable(writer, "properties", row.Properties);
                writer.WriteEndObject();
            }
            await output.WriteAsync(buffer.WrittenMemory, ct);
            await output.WriteAsync("\n"u8.ToArray(), ct);
            count++;
        }
        return count;
    }

    static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }
}
