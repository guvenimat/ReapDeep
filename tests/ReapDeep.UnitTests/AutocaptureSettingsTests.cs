using System.Text.Json;
using ReapDeep.QueryApi.Organization;

namespace ReapDeep.UnitTests;

public class AutocaptureSettingsTests
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void The_autocapture_setting_contract_uses_the_enabled_field()
    {
        Assert.Equal("""{"enabled":true}""", JsonSerializer.Serialize(new AutocaptureSettings(true), Json));
        Assert.Equal("""{"enabled":false}""", JsonSerializer.Serialize(new AutocaptureSettingsRequest(false), Json));
    }

    [Fact]
    public void The_request_can_distinguish_a_missing_value()
    {
        Assert.Null(JsonSerializer.Deserialize<AutocaptureSettingsRequest>("""{}""", Json)!.Enabled);
    }
}
