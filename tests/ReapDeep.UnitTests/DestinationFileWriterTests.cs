using System.IO.Compression;
using System.Text.Json;
using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationFileWriterTests
{
    static readonly ExportRow Row = new("purchase", "e1", new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc), "d1", "p1", null, null,
        "js", "2.1", "item-1", """{"amount":10}""");

    static async IAsyncEnumerable<ExportRow> Rows()
    {
        yield return Row;
        yield return Row with { EventId = "e2", Person = "p2" };
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Ndjson_gzip_round_trip_preserves_rows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reapdeep-dest-{Guid.CreateVersion7():N}.ndjson.gz");
        try
        {
            var count = await new NdjsonGzipEventFileWriter().WriteAsync(path, Rows(), CancellationToken.None);
            Assert.Equal(2, count);
            await using var file = File.OpenRead(path);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            var lines = (await reader.ReadToEndAsync()).Trim().Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"event\":\"purchase\"", lines[0]);
            Assert.Contains("\"person\":\"p2\"", lines[1]);
            Assert.Contains("\"amount\":10", lines[1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Warehouse_writer_keeps_properties_as_a_json_string()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reapdeep-warehouse-{Guid.CreateVersion7():N}.ndjson");
        try
        {
            var count = await WarehouseEventFileWriter.WriteAsync(path, 7, Rows(), gzip: false, CancellationToken.None);
            Assert.Equal(2, count);
            var lines = (await File.ReadAllLinesAsync(path)).Where(l => l.Length > 0).ToArray();
            Assert.Contains("\"project_id\":7", lines[0]);
            using var document = JsonDocument.Parse(lines[0]);
            Assert.Equal("{\"amount\":10}", document.RootElement.GetProperty("properties").GetString());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
