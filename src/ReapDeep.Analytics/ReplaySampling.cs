using System.Text;

namespace ReapDeep.Analytics;

public static class ReplaySampling
{
    public static uint Hash(string sessionId)
    {
        var hash = 2166136261u;
        foreach (var value in Encoding.UTF8.GetBytes(sessionId))
        {
            hash ^= value;
            hash = unchecked(hash * 16777619u);
        }
        return hash;
    }

    public static bool IsSampled(string sessionId, int sampleRate) => sampleRate > 0 && Hash(sessionId) % 100 < (uint)sampleRate;
}
