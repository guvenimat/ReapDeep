using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Ingestion.Capture;
using ReapDeep.Ingestion.Geo;

namespace ReapDeep.UnitTests;

public class GeoIpTests
{
    static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value);

    static CaptureEvent Event(Dictionary<string, JsonElement>? properties = null) =>
        new("geo_test", "visitor-1", "event-1", null, properties);

    [Fact]
    public void A_client_country_wins_and_no_lookup_is_made()
    {
        var fake = new FakeLookup("US");
        var e = Event(new() { [CountryCodes.Property] = Json("DE") });

        var country = CountryCodes.FromProperties(e.Properties) ?? fake.Country(IPAddress.Parse("8.8.8.8"));
        var enriched = CaptureEndpoint.EnrichCountry(e, country);

        Assert.Equal("DE", enriched.Properties![CountryCodes.Property].GetString());
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public void The_lookup_uses_the_raw_ip_while_the_stored_ip_is_anonymized()
    {
        var fake = new FakeLookup("US");
        var raw = IPAddress.Parse("8.8.8.8");
        var e = Event();

        var country = CountryCodes.FromProperties(e.Properties) ?? fake.Country(raw);
        var enriched = CaptureEndpoint.EnrichCountry(e, country);

        Assert.Equal(raw, fake.LastAddress);
        Assert.Equal("US", enriched.Properties![CountryCodes.Property].GetString());
        Assert.Equal("8.8.8.0", IpAnonymizer.Format(raw, anonymize: true));
    }

    [Fact]
    public void A_null_lookup_writes_no_country_and_removes_an_invalid_client_value()
    {
        var without = CaptureEndpoint.EnrichCountry(Event(), null);
        var invalid = CaptureEndpoint.EnrichCountry(Event(new() { [CountryCodes.Property] = Json("USA") }), null);

        Assert.Null(without.Properties);
        Assert.False(invalid.Properties!.ContainsKey(CountryCodes.Property));
    }

    [Theory]
    [InlineData("ZZ", null)]
    [InlineData("zz", null)]
    [InlineData("USA", null)]
    [InlineData("1A", null)]
    [InlineData("de", "DE")]
    [InlineData("TR", "TR")]
    public void Only_two_letter_country_codes_other_than_zz_are_kept(string input, string? expected) =>
        Assert.Equal(expected, CountryCodes.Normalize(input));

    [Fact]
    public void Batch_uses_the_ip_property_and_anonymizes_only_the_stored_value()
    {
        var fake = new FakeLookup("US");
        var properties = new Dictionary<string, JsonElement> { ["$ip"] = Json("8.8.8.8") };

        var (address, stored) = CaptureEndpoint.TakeIp(properties, anonymize: true);
        var country = CountryCodes.FromProperties(properties) ?? (address is null ? null : CountryCodes.Normalize(fake.Country(address)));
        var enriched = CaptureEndpoint.EnrichCountry(Event(properties), country);

        Assert.Equal("8.8.8.8", address!.ToString());
        Assert.Equal("8.8.8.0", stored);
        Assert.False(properties.ContainsKey("$ip"));
        Assert.Equal("US", enriched.Properties![CountryCodes.Property].GetString());
        Assert.Equal(IPAddress.Parse("8.8.8.8"), fake.LastAddress);
    }

    [Fact]
    public void A_private_ip_without_a_database_result_adds_nothing()
    {
        var enriched = CaptureEndpoint.EnrichCountry(Event(), new FakeLookup(null).Country(IPAddress.Parse("10.0.0.1")));

        Assert.Null(enriched.Properties);
    }

    [Fact]
    public void The_database_is_reloaded_when_the_file_changes_and_the_old_reader_is_disposed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reapdeep-geo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "dbip-country-lite.mmdb");
        File.WriteAllText(file, "fixture");
        var options = new GeoIpOptions { DatabasePath = file, ReloadSeconds = 10 };
        var first = new FakeDatabase("US");
        var second = new FakeDatabase("DE");
        var opened = 0;
        using var lookup = GeoLookup.Create(options, NullLogger<GeoLookup>.Instance, _ => opened++ == 0 ? first : second);
        try
        {
            Assert.Equal("US", lookup.Country(IPAddress.Parse("8.8.8.8")));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
            lookup.ReloadIfChanged();
            Assert.Equal("DE", lookup.Country(IPAddress.Parse("8.8.8.8")));
            Assert.True(first.Disposed);
            Assert.False(second.Disposed);
        }
        finally
        {
            lookup.Dispose();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_missing_or_empty_database_returns_no_country()
    {
        var options = new GeoIpOptions { DatabasePath = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".mmdb"), ReloadSeconds = 10 };
        using var lookup = GeoLookup.Create(options, NullLogger<GeoLookup>.Instance, _ => throw new InvalidOperationException("must not open"));
        Assert.Null(lookup.Country(IPAddress.Parse("8.8.8.8")));

        var disabled = new GeoIpOptions { DatabasePath = "", ReloadSeconds = 10 };
        using var none = GeoLookup.Create(disabled, NullLogger<GeoLookup>.Instance, _ => throw new InvalidOperationException("must not open"));
        Assert.Null(none.Country(IPAddress.Parse("8.8.8.8")));
    }

    sealed class FakeLookup(string? country) : IGeoLookup
    {
        public int Calls { get; private set; }
        public IPAddress? LastAddress { get; private set; }

        public string? Country(IPAddress ip)
        {
            Calls++;
            LastAddress = ip;
            return country;
        }
    }

    sealed class FakeDatabase(string? country) : IGeoDatabase
    {
        public bool Disposed { get; private set; }

        public string? Country(IPAddress ip) => country;

        public void Dispose() => Disposed = true;
    }
}
