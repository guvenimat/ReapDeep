using System.Text.Json;
using ReapDeep.QueryApi.Replay;

namespace ReapDeep.UnitTests;

public class ReplayContractTests
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public void The_session_list_uses_the_dashboard_contract_names()
    {
        var response = new ReplaySessionsResponse([new ReplaySessionRow("session-1", "distinct-1", DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(30), 3, 100, 30)], null);
        Assert.Equal("""{"recordings":[{"session_id":"session-1","distinct_id":"distinct-1","started_at":"1970-01-01T00:00:00Z","ended_at":"1970-01-01T00:00:30Z","chunk_count":3,"size_bytes":100,"duration_seconds":30}],"next_cursor":null}""", JsonSerializer.Serialize(response, Json));
    }

    [Fact]
    public void The_chunk_batch_contract_uses_base64_data_and_next_seq()
    {
        var response = new ReplayChunksResponse([new ReplayChunkData(0, "gzip", 1, 2, "AA==")], 1);
        Assert.Equal("""{"chunks":[{"seq":0,"encoding":"gzip","first_timestamp":1,"last_timestamp":2,"data":"AA=="}],"next_seq":1}""", JsonSerializer.Serialize(response, Json));
    }
}
