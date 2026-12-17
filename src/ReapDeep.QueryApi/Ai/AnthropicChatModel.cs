using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReapDeep.QueryApi.Ai;

public sealed class AnthropicChatModel(HttpClient http, AiProviderOptions options) : IChatModel
{
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct) =>
        ChatRetry.RunAsync((attempt, token) => SendOnceAsync(system, user, attempt, token), Delay, ct);

    async Task<ChatCompletion> SendOnceAsync(string system, string user, int attempt, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = options.MaxOutputTokens,
            ["system"] = system,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = user }),
            ["fallbacks"] = "default",
        };
        if (options.ReasoningEffort is { } effort)
            body["output_config"] = new JsonObject { ["effort"] = effort };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{options.Endpoint}/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            req.Headers.TryAddWithoutValidation("x-api-key", options.ApiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        req.Headers.TryAddWithoutValidation("anthropic-beta", "server-side-fallback-2026-07-01");
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var error = AiErrors.ProviderStatus((int)res.StatusCode);
            if (ChatRetry.IsTransient((int)res.StatusCode)) throw new AiTransientException(error.Message, res.Headers.RetryAfter?.Delta);
            throw new AiUnavailableException(error);
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String)
            {
                var reason = stop.GetString();
                if (reason == "max_tokens") throw new AiUnavailableException(AiErrors.ModelAnswerCutOffOutputLimit);
                if (reason == "refusal") throw new AiUnavailableException(AiErrors.ModelRefused);
            }
            var content = new StringBuilder();
            if (root.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
                foreach (var block in blocks.EnumerateArray())
                    if (block.ValueKind == JsonValueKind.Object
                        && block.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "text"
                        && block.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                        content.Append(value.GetString());
            if (content.Length == 0) throw new AiUnavailableException(AiErrors.ModelReturnedEmptyAnswer);
            return new ChatCompletion(content.ToString(), AnthropicUsage(root), attempt);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new AiUnavailableException(AiErrors.ModelReturnedAnswerCouldReadTry);
        }
    }

    static ChatUsage AnthropicUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return new ChatUsage(0, 0, 0);
        var input = ChatRetry.Long(usage, "input_tokens");
        var cacheRead = ChatRetry.Long(usage, "cache_read_input_tokens");
        var cacheCreation = ChatRetry.Long(usage, "cache_creation_input_tokens");
        var output = ChatRetry.Long(usage, "output_tokens");
        return new ChatUsage(input + cacheRead + cacheCreation, cacheRead, output);
    }
}
