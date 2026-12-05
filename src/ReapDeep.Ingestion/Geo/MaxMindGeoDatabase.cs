using System.Net;
using MaxMind.Db;

namespace ReapDeep.Ingestion.Geo;

public sealed class MaxMindGeoDatabase : IGeoDatabase
{
    readonly Reader _reader;

    public MaxMindGeoDatabase(string path) => _reader = new Reader(path, FileAccessMode.Memory);

    public string? Country(IPAddress ip)
    {
        try
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return _reader.Find<CountryRecord>(ip)?.Country?.IsoCode;
        }
        catch (InvalidDatabaseException)
        {
            return null;
        }
    }

    public void Dispose() => _reader.Dispose();
}

public sealed class CountryRecord
{
    [MapKey("country")]
    public CountryData? Country { get; init; }
}

public sealed class CountryData
{
    [MapKey("iso_code")]
    public string? IsoCode { get; init; }
}
