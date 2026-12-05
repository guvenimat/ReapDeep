using System.Net;

namespace ReapDeep.Ingestion.Geo;

public interface IGeoLookup
{
    string? Country(IPAddress ip);
}

public interface IGeoDatabase : IDisposable
{
    string? Country(IPAddress ip);
}
