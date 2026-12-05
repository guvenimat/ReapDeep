using ReapDeep.Ingestion.Capture;

namespace ReapDeep.UnitTests;

public class AutocaptureIngestionTests
{
    static CaptureEvent Event(string name) => new(name, "person-1", null, null, null);

    [Fact]
    public void Disabled_autocapture_drops_only_autocapture_and_rageclick()
    {
        Assert.True(CaptureEndpoint.DropsAutocapture(Event("$autocapture"), enabled: false));
        Assert.True(CaptureEndpoint.DropsAutocapture(Event("$rageclick"), enabled: false));
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("$pageview"), enabled: false));
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("purchase"), enabled: false));
    }

    [Fact]
    public void Enabled_autocapture_keeps_autocapture_and_rageclick()
    {
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("$autocapture"), enabled: true));
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("$rageclick"), enabled: true));
    }

    [Fact]
    public void Only_the_exact_autocapture_event_names_are_dropped()
    {
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("autocapture"), enabled: false));
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("$autocapture_click"), enabled: false));
        Assert.False(CaptureEndpoint.DropsAutocapture(Event("$rage_click"), enabled: false));
    }
}
