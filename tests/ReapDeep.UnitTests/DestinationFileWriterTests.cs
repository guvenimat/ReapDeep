using System.IO.Compression;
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
}
