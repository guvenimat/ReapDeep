using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ReapDeep.QueryApi.Ai;

public static class AiMetrics
{
    static readonly Meter Meter = new("ReapDeep");
    public static readonly Counter<long> Calls = Meter.CreateCounter<long>("reapdeep.ai.calls", "{call}", "AI provider calls by outcome");
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("reapdeep.ai.tokens", "{token}", "AI tokens by type");
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("reapdeep.ai.duration", "s", "AI request duration");

    public static void Call(string provider, string model, string task, string outcome, double seconds)
    {
        var tags = new TagList
        {
            { "provider", provider },
            { "model", model },
            { "task", task },
            { "outcome", outcome },
        };
        Calls.Add(1, tags);
        Duration.Record(seconds, tags);
    }

    public static void RecordTokens(string provider, string model, string task, ChatUsage usage)
    {
        Tokens.Add(usage.InputTokens, Tags(provider, model, task, "input"));
        Tokens.Add(usage.CachedInputTokens, Tags(provider, model, task, "cached_input"));
        Tokens.Add(usage.OutputTokens, Tags(provider, model, task, "output"));
    }

    static TagList Tags(string provider, string model, string task, string type) => new()
    {
        { "provider", provider },
        { "model", model },
        { "task", task },
        { "type", type },
    };
}
