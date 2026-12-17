namespace ReapDeep.QueryApi.Ai;

public static class AiCost
{
    public static long MicroUsd(ChatUsage usage, AiProviderOptions options) =>
        (long)Math.Round(
            (usage.InputTokens - usage.CachedInputTokens) * options.InputPricePerMillion
            + usage.CachedInputTokens * options.CachedInputPricePerMillion
            + usage.OutputTokens * options.OutputPricePerMillion,
            MidpointRounding.AwayFromZero);
}
