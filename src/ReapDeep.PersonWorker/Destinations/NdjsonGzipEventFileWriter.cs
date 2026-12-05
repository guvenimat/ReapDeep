using System.Buffers;
using System.IO.Compression;
using System.Text.Json;

namespace ReapDeep.PersonWorker.Destinations;

public interface IEventFileWriter
{
    string Extension { get; }
    Task<long> WriteAsync(string path, IAsyncEnumerable<ExportRow> rows, CancellationToken ct);
}

public sealed class NdjsonGzipEventFileWriter : IEventFileWriter
{
    public string Extension => "ndjson.gz";

    public async Task<long> WriteAsync(string path, IAsyncEnumerable<ExportRow> rows, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81_920, useAsync: true);
        await using var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: false);
        var count = 0L;
        await foreach (var row in rows.WithCancellation(ct))
        {
            var buffer = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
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
                if (string.IsNullOrWhiteSpace(row.Properties))
                {
                    writer.WriteNull("properties");
                }
                else
                {
                    writer.WritePropertyName("properties");
                    using var properties = JsonDocument.Parse(row.Properties);
                    properties.RootElement.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            await gzip.WriteAsync(buffer.WrittenMemory, ct);
            await gzip.WriteAsync("\n"u8.ToArray(), ct);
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
