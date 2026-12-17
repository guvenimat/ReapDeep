using System.Net.Http.Headers;
using ReapDeep.Analytics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReapDeep.QueryApi.Ai;

public sealed class AiUnavailableException(ApiError error) : ApiException(error);

public sealed class AiTransientException(string message, TimeSpan? retryAfter) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed record ChatUsage(long InputTokens, long CachedInputTokens, long OutputTokens);
public sealed record ChatCompletion(string Content, ChatUsage Usage, int Attempts);

public interface IChatModel
{
    Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct);
}

internal static class ChatRetry
{
    public const int Attempts = 3;

    public static bool IsTransient(int status) => status is 408 or 429 || status >= 500;

    public static TimeSpan Backoff(int attempt, TimeSpan? retryAfter) =>
        retryAfter is { } r && r > TimeSpan.Zero ? (r > TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : r) : TimeSpan.FromSeconds(Math.Pow(2, attempt));

    public static async Task<ChatCompletion> RunAsync(Func<int, CancellationToken, Task<ChatCompletion>> send,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await send(attempt, ct);
            }
            catch (AiTransientException e) when (attempt < Attempts)
            {
                await delay(Backoff(attempt, e.RetryAfter), ct);
            }
            catch (HttpRequestException) when (attempt < Attempts)
            {
                await delay(Backoff(attempt, null), ct);
            }
            catch (AiTransientException e)
            {
                throw new AiUnavailableException(AiErrors.ProviderUnavailable(e.Message));
            }
        }
    }

    public static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
}

public sealed class OpenAiCompatibleChatModel(HttpClient http, AiProviderOptions options) : IChatModel
{
    public const int Attempts = ChatRetry.Attempts;

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public static bool IsTransient(int status) => ChatRetry.IsTransient(status);

    public static TimeSpan Backoff(int attempt, TimeSpan? retryAfter) => ChatRetry.Backoff(attempt, retryAfter);

    public Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct) =>
        ChatRetry.RunAsync((attempt, token) => SendOnceAsync(system, user, attempt, token), Delay, ct);

    async Task<ChatCompletion> SendOnceAsync(string system, string user, int attempt, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["temperature"] = 0.2,
            ["max_tokens"] = options.MaxOutputTokens,
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            ["reasoning_effort"] = options.ReasoningEffort,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        if (options.ReasoningEffort is null) body.Remove("reasoning_effort");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{options.Endpoint}/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var error = AiErrors.ProviderStatus((int)res.StatusCode);
            if (IsTransient((int)res.StatusCode)) throw new AiTransientException(error.Message, res.Headers.RetryAfter?.Delta);
            throw new AiUnavailableException(error);
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var choice = root.GetProperty("choices")[0];
            if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() == "length")
                throw new AiUnavailableException(AiErrors.ModelAnswerCutOffOutputLimit);
            var content = choice.GetProperty("message").GetProperty("content").GetString()
                ?? throw new AiUnavailableException(AiErrors.ModelReturnedEmptyAnswer);
            if (content.Length == 0) throw new AiUnavailableException(AiErrors.ModelReturnedEmptyAnswer);
            return new ChatCompletion(content, OpenAiUsage(root), attempt);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new AiUnavailableException(AiErrors.ModelReturnedAnswerCouldReadTry);
        }
    }

    static ChatUsage OpenAiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return new ChatUsage(0, 0, 0);
        var input = ChatRetry.Long(usage, "prompt_tokens");
        var output = ChatRetry.Long(usage, "completion_tokens");
        var cached = usage.TryGetProperty("prompt_cache_hit_tokens", out var deep) && deep.ValueKind == JsonValueKind.Number
            ? ChatRetry.Long(usage, "prompt_cache_hit_tokens")
            : usage.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object
                ? ChatRetry.Long(details, "cached_tokens")
                : 0;
        return new ChatUsage(input, cached, output);
    }
}

public sealed class FakeChatModel : IChatModel
{
    public Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct)
    {
        var content = Render(user);
        return Task.FromResult(new ChatCompletion(content, new ChatUsage(user.Length / 4, 0, content.Length / 4), 1));
    }

    static string Render(string user)
    {
        using var doc = JsonDocument.Parse(user);
        var task = doc.RootElement.GetProperty("task").GetString() ?? "";
        var data = doc.RootElement.GetProperty("data");
        var question = doc.RootElement.TryGetProperty("question", out var q) ? q.GetString() ?? "" : "";
        if (task == AiTasks.Query && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("context", out var context) && context.ValueKind == JsonValueKind.Object)
            return FakeFollowUp(question, data, context);
        return task switch
        {
            AiTasks.Query => FakeQuery(question, data),
            AiTasks.Dashboard => FakeDashboard(question, data),
            AiTasks.Cohort => FakeCohort(question, data),
            AiTasks.ExperimentDesign => FakeExperimentDesign(data),
            AiTasks.SchemaSuggestions => FakeSchemaSuggestions(data),
            AiTasks.Digest => """
                {"summary":"[fake] Weekly summary","findings":["[fake] finding"],"recommendation":"[fake] Test a change on the busiest page",
                 "caveats":["[fake] caveat"],"next_steps":["[fake] next step"],
                 "experiments":[{"name":"[fake] Shorter checkout","hypothesis":"Fewer steps raise purchases","goal_event":"purchase","flag_key":"fake-shorter-checkout"}]}
                """,
            _ => $$"""
                {"summary":"[fake] {{task}} with {{data.EnumerateObject().Count()}} data fields","findings":["[fake] finding"],
                 "recommendation":"[fake] recommendation","caveats":["[fake] caveat"],"next_steps":["[fake] next step"]}
                """,
        };
    }

    static string FakeSchemaSuggestions(JsonElement data)
    {
        var descriptions = new JsonArray();
        if (data.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Array)
            foreach (var item in events.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String))
            {
                var name = item.GetString()!;
                descriptions.Add((JsonNode)new JsonObject
                {
                    ["kind"] = "event", ["name"] = name, ["description"] = "Tracks " + name.Replace('_', ' '),
                });
            }
        if (data.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Array)
            foreach (var item in properties.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String))
            {
                var value = item.GetString()!;
                var split = value.Split(':', 2);
                if (split.Length != 2) continue;
                descriptions.Add((JsonNode)new JsonObject
                {
                    ["kind"] = "property", ["scope"] = split[0], ["name"] = split[1],
                    ["description"] = "Tracks " + split[1].Replace('_', ' '),
                });
            }

        var merges = new JsonArray();
        if (data.TryGetProperty("similar_events", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
            foreach (var item in pairs.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                merges.Add((JsonNode)new JsonObject
                {
                    ["a"] = item.GetProperty("a").GetString(),
                    ["b"] = item.GetProperty("b").GetString(),
                    ["note"] = "Consider tracking one of these",
                });

        var sensitive = new JsonArray();
        if (data.TryGetProperty("properties", out properties) && properties.ValueKind == JsonValueKind.Array)
            foreach (var item in properties.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String))
            {
                var split = item.GetString()!.Split(':', 2);
                if (split.Length != 2 || !LooksSensitive(split[1])) continue;
                sensitive.Add((JsonNode)new JsonObject
                {
                    ["scope"] = split[0], ["name"] = split[1], ["reason"] = "Property name suggests personal data",
                });
            }

        return new JsonObject
        {
            ["descriptions"] = descriptions,
            ["merge_notes"] = merges,
            ["sensitive_names"] = sensitive,
        }.ToJsonString();
    }

    static bool LooksSensitive(string name) =>
        new[] { "email", "mail", "phone", "tc", "tckn", "ssn", "card", "iban", "address" }
            .Any(token => name.Contains(token, StringComparison.OrdinalIgnoreCase));

    static string FakeExperimentDesign(JsonElement data)
    {
        var events = data.TryGetProperty("events", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];
        var entry = events.FirstOrDefault(e => e.Contains("view", StringComparison.OrdinalIgnoreCase)) ?? events.FirstOrDefault() ?? "";
        var goal = events.FirstOrDefault(e => e.Equals("purchase", StringComparison.OrdinalIgnoreCase)) ?? events.LastOrDefault() ?? "";
        if (entry == goal && events.Count > 1) entry = events.First(e => !e.Equals(goal, StringComparison.Ordinal));
        var secondary = events
            .Where(e => !e.Equals(entry, StringComparison.Ordinal) && !e.Equals(goal, StringComparison.Ordinal)
                && (e.Contains("cart", StringComparison.OrdinalIgnoreCase) || e.Contains("checkout", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.Ordinal).Take(2).ToList();
        return new JsonObject
        {
            ["entry_event"] = entry,
            ["goal_event"] = goal,
            ["secondary_events"] = new JsonArray(secondary.Select(e => (JsonNode?)e).ToArray()),
            ["rationale"] = "[fake] " + entry + " to " + goal,
            ["name"] = ("Test " + goal).Trim(),
        }.ToJsonString();
    }

    static string FakeCohort(string sentence, JsonElement data)
    {
        var events = data.TryGetProperty("events", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];
        var mentioned = events.Where(e => Mentions(sentence, e)).OrderBy(e => IndexOf(sentence, e)).ToList();
        var purchase = events.FirstOrDefault(e => e.Equals("purchase", StringComparison.OrdinalIgnoreCase));
        var primary = purchase is not null && Mentions(sentence, purchase) ? purchase : mentioned.FirstOrDefault() ?? events.FirstOrDefault();
        var conditions = new JsonArray();
        if (primary is not null)
        {
            var count = primary.Equals("purchase", StringComparison.OrdinalIgnoreCase) && Mentions(sentence, primary)
                ? CountIn(sentence) ?? 2
                : CountIn(sentence) ?? 1;
            conditions.Add((JsonNode)new JsonObject
            {
                ["type"] = "performed_event", ["event"] = primary, ["count_op"] = "gte", ["count"] = count, ["within_days"] = 30,
            });
        }
        if (sentence.Contains("never", StringComparison.OrdinalIgnoreCase))
        {
            var absent = mentioned.FirstOrDefault(e => !e.Equals(primary, StringComparison.OrdinalIgnoreCase));
            if (absent is not null)
                conditions.Add((JsonNode)new JsonObject { ["type"] = "not_performed_event", ["event"] = absent, ["within_days"] = 30 });
        }
        var label = sentence.Trim();
        if (label.Length > 40) label = label[..40];
        return new JsonObject
        {
            ["name"] = "AI cohort: " + label,
            ["definition"] = new JsonObject { ["groups"] = new JsonArray(new JsonObject { ["conditions"] = conditions }) },
            ["explanation"] = "[fake] cohort",
        }.ToJsonString();
    }

    static bool Mentions(string sentence, string name) =>
        sentence.Contains(name, StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith('$') && sentence.Contains(name[1..], StringComparison.OrdinalIgnoreCase));

    static int IndexOf(string sentence, string name)
    {
        var index = sentence.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        return index >= 0 ? index : name.StartsWith('$') ? sentence.IndexOf(name[1..], StringComparison.OrdinalIgnoreCase) : -1;
    }

    static int? CountIn(string sentence)
    {
        var words = sentence.Split([' ', ',', '.', ';', ':', '?', '!', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            if (!int.TryParse(words[i].Trim('\'', '"'), out var value) || value is < 1 or > 10_000) continue;
            var next = i + 1 < words.Length ? words[i + 1].Trim('\'', '"').ToLowerInvariant() : "";
            if (next.StartsWith("day", StringComparison.Ordinal)) continue;
            return value;
        }
        return null;
    }

    static string FakeDashboard(string request, JsonElement data)
    {
        var events = Strings(data, "events");
        var columns = Strings(data, "event_columns");
        var known = events.ToHashSet(StringComparer.Ordinal);
        var insights = new JsonArray();
        var recent = events.FirstOrDefault();
        var pageview = known.Contains("$pageview") ? "$pageview" : recent;
        if (pageview is not null)
            insights.Add((JsonNode)Insight("Daily visitors", "trends", new JsonObject
            {
                ["series"] = new JsonArray(new JsonObject { ["event"] = pageview, ["metric"] = "unique_users" }),
                ["interval"] = "day",
            }));

        var funnel = new[] { "product_viewed", "add_to_cart", "checkout_started", "purchase" }.Where(known.Contains).ToArray();
        if (funnel.Length >= 2)
            insights.Add((JsonNode)Insight("Purchase funnel", "funnels", new JsonObject
            {
                ["steps"] = new JsonArray(funnel.Select(e => (JsonNode?)new JsonObject { ["event"] = e }).ToArray()),
                ["window_seconds"] = 7 * 24 * 3600,
            }));

        if (known.Contains("purchase") && columns.Contains("$device_type", StringComparer.Ordinal))
            insights.Add((JsonNode)Insight("Purchases by device", "trends", new JsonObject
            {
                ["series"] = new JsonArray(new JsonObject { ["event"] = "purchase", ["metric"] = "total" }),
                ["breakdown"] = new JsonObject { ["scope"] = "event", ["property"] = "$device_type" },
            }));

        var start = new[] { "sign_up", "$identify", "product_viewed" }.FirstOrDefault(known.Contains) ?? recent;
        if (start is not null)
        {
            var back = known.Contains("purchase") ? "purchase" : known.Contains("$pageview") ? "$pageview" : start;
            insights.Add((JsonNode)Insight("Weekly retention", "retention", new JsonObject
            {
                ["start_event"] = start,
                ["return_event"] = back,
                ["period"] = "week",
                ["periods"] = 8,
            }));
        }

        insights.Add((JsonNode)Insight("Missing events", "trends", new JsonObject
        {
            ["series"] = new JsonArray(new JsonObject { ["event"] = "fake_missing_event", ["metric"] = "total" }),
        }));

        var name = "AI draft: " + (request.Length <= 40 ? request : request[..40]);
        return new JsonObject { ["name"] = name, ["insights"] = insights }.ToJsonString();

        static JsonObject Insight(string name, string kind, JsonObject query) =>
            new() { ["name"] = name, ["kind"] = kind, ["query"] = query };
    }

    static List<string> Strings(JsonElement data, string name) =>
        data.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];

    static string FakeQuery(string question, JsonElement data)
    {
        var events = data.GetProperty("events").EnumerateArray().Select(e => e.GetString()!).ToList();
        var mentioned = events.Where(e => question.Contains(e, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => question.IndexOf(e, StringComparison.OrdinalIgnoreCase)).ToList();
        var funnelEvents = mentioned.Count >= 2 ? mentioned : DollarEvents(question).ToList();
        if (funnelEvents.Count >= 2 && question.Contains("funnel", StringComparison.OrdinalIgnoreCase))
            return new JsonObject
            {
                ["kind"] = "funnels",
                ["explanation"] = "[fake] funnel",
                ["query"] = new JsonObject { ["steps"] = new JsonArray(funnelEvents.Select(e => (JsonNode?)new JsonObject { ["event"] = e }).ToArray()) },
            }.ToJsonString();
        return new JsonObject
        {
            ["kind"] = "trends",
            ["explanation"] = "[fake] trend",
            ["query"] = new JsonObject { ["series"] = new JsonArray(new JsonObject { ["event"] = mentioned.FirstOrDefault() ?? "$pageview", ["metric"] = "total" }) },
        }.ToJsonString();
    }

    static IEnumerable<string> DollarEvents(string question) =>
        question.Split([' ', ',', '.', ';', ':', '?', '!'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('"', '\'', '(', ')'))
            .Where(t => t.StartsWith('$'))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    static string FakeFollowUp(string question, JsonElement data, JsonElement context)
    {
        if (!context.TryGetProperty("query", out var raw) || raw.ValueKind != JsonValueKind.Object)
            return new JsonObject { ["kind"] = "trends", ["explanation"] = "No change", ["query"] = new JsonObject() }.ToJsonString();
        var kind = context.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString()! : "trends";
        var query = JsonNode.Parse(raw.GetRawText())!.AsObject();
        var lower = question.ToLowerInvariant();
        var interval = lower.Contains("weekly") ? "week" : lower.Contains("daily") ? "day" : null;
        var compare = lower.Contains("compare") || lower.Contains("last month");
        if (kind == "funnels" && (interval is not null || compare))
        {
            var series = new JsonArray();
            if (query["steps"] is JsonArray steps)
                foreach (var step in steps.OfType<JsonObject>())
                {
                    if (step["action"] is JsonValue action && action.TryGetValue<string>(out var actionName))
                        series.Add((JsonNode)new JsonObject { ["action"] = actionName });
                    else if (step["event"] is JsonValue ev && ev.TryGetValue<string>(out var eventName))
                        series.Add((JsonNode)new JsonObject { ["event"] = eventName });
                }
            if (series.Count == 0) return Answer("funnels", query, "No change");
            var next = new JsonObject { ["series"] = series };
            foreach (var field in new[] { "date_from", "date_to", "filters", "breakdown", "deduplicate" })
                if (query[field] is { } value) next[field] = value.DeepClone();
            query = next;
            kind = "trends";
        }
        var changed = false;
        if (kind == "trends" && interval is not null)
        {
            query["interval"] = interval;
            changed = true;
        }
        if (kind == "trends" && compare)
        {
            query["compare"] = true;
            changed = true;
        }
        if (FindBreakdown(lower, data) is { } breakdown)
        {
            query["breakdown"] = breakdown;
            changed = true;
        }
        return Answer(kind, query, changed ? "Changed the previous query." : "No change");
    }

    static string Answer(string kind, JsonObject query, string explanation) =>
        new JsonObject { ["kind"] = kind, ["explanation"] = explanation, ["query"] = query.DeepClone() }.ToJsonString();

    static JsonObject? FindBreakdown(string question, JsonElement data)
    {
        foreach (var (list, scope) in new[] { ("event_columns", "event"), ("event_properties", "event"), ("person_properties", "person") })
        {
            if (!data.TryGetProperty(list, out var values) || values.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in values.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var name = item.GetString()!;
                var alias = name.TrimStart('$').ToLowerInvariant();
                if (question.Contains("by " + name.ToLowerInvariant(), StringComparison.Ordinal)
                    || question.Contains("by " + alias, StringComparison.Ordinal))
                    return new JsonObject { ["scope"] = scope, ["property"] = name };
            }
        }
        return null;
    }
}
