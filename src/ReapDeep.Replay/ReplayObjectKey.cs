using System.Globalization;

namespace ReapDeep.Replay;

public static class ReplayObjectKey
{
    public static string SessionPrefix(long projectId, string sessionId) => $"replay/{projectId}/{sessionId}/";
    public static string ProjectPrefix(long projectId) => $"replay/{projectId}/";
    public static string Chunk(long projectId, string sessionId, string windowId, int seq) =>
        string.Create(CultureInfo.InvariantCulture, $"replay/{projectId}/{sessionId}/{windowId}/{seq:D8}");
}
