using System.Text.Json;
using ReapDeep.QueryApi.Organization;

namespace ReapDeep.UnitTests;

public class ReplaySettingsTests
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public void The_replay_setting_contract_uses_enabled_sample_rate_and_retention()
    {
        Assert.Equal("""{"enabled":true,"sample_rate":50,"retention_days":30}""", JsonSerializer.Serialize(new ReplaySettings(true, 50, 30), Json));
        Assert.Equal("""{"enabled":true,"sample_rate":50}""", JsonSerializer.Serialize(new ReplaySettingsRequest(true, 50), Json));
    }

    [Fact]
    public void The_request_can_distinguish_missing_values()
    {
        var request = JsonSerializer.Deserialize<ReplaySettingsRequest>("""{}""", Json)!;
        Assert.Null(request.Enabled);
        Assert.Null(request.SampleRate);
    }
}
