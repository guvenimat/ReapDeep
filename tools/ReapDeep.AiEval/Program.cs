using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReapDeep.AiEval;

internal sealed record EvalArgs(string BaseUrl, long ProjectId, string? Dataset, string? Report);

internal sealed record UsageTotals(long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, decimal CostUsd)
{
    public static UsageTotals From(JsonElement json) => new(
        Long(json, "calls"), Long(json, "failed_calls"), Long(json, "cache_hits"), Long(json, "input_tokens"),
        Long(json, "cached_input_tokens"), Long(json, "output_tokens"), Decimal(json, "cost_usd"));

    public UsageTotals Minus(UsageTotals before) => new(
        Calls - before.Calls, FailedCalls - before.FailedCalls, CacheHits - before.CacheHits, InputTokens - before.InputTokens,
        CachedInputTokens - before.CachedInputTokens, OutputTokens - before.OutputTokens, CostUsd - before.CostUsd);

    static long Long(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    static decimal Decimal(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : 0m;
}

internal sealed record CaseRun(EvalCase Case, int Status, EvalResult Result, long LatencyMs, string Returned, string? Error);

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options = ParseArgs(args);
            var email = Environment.GetEnvironmentVariable("AIEVAL_EMAIL");
            var password = Environment.GetEnvironmentVariable("AIEVAL_PASSWORD");
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("AIEVAL_EMAIL and AIEVAL_PASSWORD environment variables are required");
            var datasetPath = options.Dataset ?? Path.Combine(AppContext.BaseDirectory, "query-eval.json");
            var cases = EvalDataset.Load(datasetPath);

            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(180) };
            var baseUrl = options.BaseUrl.TrimEnd('/');
            await LoginAsync(http, baseUrl, email, password);
            var before = await ReadUsageAsync(http, baseUrl, options.ProjectId);
            var (provider, model) = await ReadProviderAsync(http, baseUrl, options.ProjectId);

            var results = new List<CaseRun>();
            foreach (var evalCase in cases)
                results.Add(await RunCaseAsync(http, baseUrl, options.ProjectId, evalCase));

            var after = await ReadUsageAsync(http, baseUrl, options.ProjectId);
            var report = BuildReport(datasetPath, provider, model, results, after.Minus(before));
            if (!string.IsNullOrWhiteSpace(options.Report))
            {
                var full = Path.GetFullPath(options.Report);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, report, new UTF8Encoding(false));
            }
            Console.WriteLine(report);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"AI eval failed: {ex.Message}");
            return 1;
        }
    }

    static EvalArgs ParseArgs(string[] args)
    {
        string? baseUrl = null;
        long? projectId = null;
        string? dataset = null;
        string? report = null;
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (i + 1 >= args.Length) throw new InvalidOperationException($"Missing value for {key}");
            var value = args[++i];
            switch (key)
            {
                case "--base-url":
                    baseUrl = value;
                    break;
                case "--project-id":
                    projectId = long.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "--dataset":
                    dataset = value;
                    break;
                case "--report":
                    report = value;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown argument: {key}");
            }
        }
        if (string.IsNullOrWhiteSpace(baseUrl) || projectId is null)
            throw new InvalidOperationException("--base-url and --project-id are required");
        return new EvalArgs(baseUrl, projectId.Value, dataset, report);
    }

    static async Task LoginAsync(HttpClient http, string baseUrl, string email, string password)
    {
        var body = new JsonObject { ["email"] = email, ["password"] = password };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/auth/login")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Login failed with HTTP {(int)response.StatusCode}");
    }

    static HttpRequestMessage Request(HttpMethod method, string url, long projectId, JsonNode? body)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("X-Project-Id", projectId.ToString(CultureInfo.InvariantCulture));
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    static async Task<UsageTotals> ReadUsageAsync(HttpClient http, string baseUrl, long projectId)
    {
        using var request = Request(HttpMethod.Get, $"{baseUrl}/organization/ai/usage?days=1", projectId, null);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Usage request failed with HTTP {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("totals", out var totals))
            throw new InvalidOperationException("Usage response has no totals");
        return UsageTotals.From(totals);
    }

    static async Task<(string Provider, string Model)> ReadProviderAsync(HttpClient http, string baseUrl, long projectId)
    {
        using var request = Request(HttpMethod.Get, $"{baseUrl}/organization/ai", projectId, null);
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode) return ("", "");
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var provider = root.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            return (provider, model);
        }
        catch (JsonException)
        {
            return ("", "");
        }
    }

    static async Task<CaseRun> RunCaseAsync(HttpClient http, string baseUrl, long projectId, EvalCase evalCase)
    {
        var body = new JsonObject { ["question"] = evalCase.Question };
        if (evalCase.Context is { } context && context.ValueKind != JsonValueKind.Null)
            body["context"] = JsonNode.Parse(context.GetRawText());
        var stopwatch = new Stopwatch();
        int status;
        string text;
        for (var attempt = 1; ; attempt++)
        {
            stopwatch.Restart();
            using var request = Request(HttpMethod.Post, $"{baseUrl}/ai/query", projectId, body);
            using var response = await http.SendAsync(request);
            status = (int)response.StatusCode;
            text = await response.Content.ReadAsStringAsync();
            if (status == 429 && attempt <= 5)
            {
                var delay = RetryDelay(response);
                stopwatch.Stop();
                await Task.Delay(delay);
                continue;
            }
            stopwatch.Stop();
            break;
        }
        JsonElement parsed;
        try
        {
            using var doc = JsonDocument.Parse(text);
            parsed = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            parsed = JsonSerializer.SerializeToElement(text);
        }
        var scored = QueryEvalScorer.Score(evalCase, status == 200 ? parsed : Envelope(status, parsed));
        return new CaseRun(evalCase, status, scored, stopwatch.ElapsedMilliseconds, text, null);
    }

    static TimeSpan RetryDelay(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero) return delta;
        if (response.Headers.TryGetValues("Retry-After", out var values)
            && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
            return TimeSpan.FromSeconds(Math.Min(seconds, 60));
        return TimeSpan.FromSeconds(1);
    }

    static JsonElement Envelope(int status, JsonElement body)
    {
        var envelope = new JsonObject { ["http_status"] = status };
        if (body.ValueKind != JsonValueKind.Undefined)
            envelope["body"] = JsonNode.Parse(body.GetRawText());
        return JsonSerializer.SerializeToElement(envelope);
    }

    static string BuildReport(string datasetPath, string provider, string model, List<CaseRun> results, UsageTotals usage)
    {
        var passed = results.Count(r => r.Result.Passed);
        var passRate = results.Count == 0 ? 0 : (double)passed / results.Count * 100;
        var averageLatency = results.Count == 0 ? 0 : results.Average(r => r.LatencyMs);
        var builder = new StringBuilder();
        builder.AppendLine("# AI query evaluation report").AppendLine();
        builder.AppendLine($"- Date: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        builder.AppendLine($"- Dataset: `{datasetPath}`");
        builder.AppendLine($"- Provider: `{(provider.Length == 0 ? "unknown" : provider)}` · Model: `{(model.Length == 0 ? "unknown" : model)}`");
        builder.AppendLine($"- Cases: {results.Count}");
        builder.AppendLine($"- Passed: {passed}/{results.Count} ({passRate.ToString("0.0", CultureInfo.InvariantCulture)}%)");
        builder.AppendLine($"- Average latency: {averageLatency.ToString("0", CultureInfo.InvariantCulture)} ms");
        builder.AppendLine($"- Usage delta: calls={usage.Calls}, failed_calls={usage.FailedCalls}, cache_hits={usage.CacheHits}, " +
            $"input_tokens={usage.InputTokens}, cached_input_tokens={usage.CachedInputTokens}, output_tokens={usage.OutputTokens}, " +
            $"cost_usd=${usage.CostUsd.ToString("0.0000", CultureInfo.InvariantCulture)}");
        builder.AppendLine().AppendLine("## Field accuracy").AppendLine();
        builder.AppendLine("| Field | Matched | Expected |").AppendLine("| --- | --- | --- |");
        var fieldOrder = new[] { "kind", "events", "interval", "breakdown", "filters", "compare", "metric", "date_range_days", "http_status" };
        var allFields = results.SelectMany(r => r.Result.Fields).ToList();
        foreach (var name in fieldOrder.Concat(allFields.Select(f => f.Field).Distinct().Except(fieldOrder)))
        {
            var fields = allFields.Where(f => f.Field == name).ToList();
            if (fields.Count == 0) continue;
            builder.AppendLine($"| {name} | {fields.Count(f => f.Passed)}/{fields.Count} | {fields.Count} |");
        }
        var failures = results.Where(r => !r.Result.Passed).ToList();
        builder.AppendLine().AppendLine("## Failures").AppendLine();
        if (failures.Count == 0) builder.AppendLine("None.");
        foreach (var failure in failures)
        {
            builder.AppendLine($"### {failure.Case.Id}").AppendLine();
            builder.AppendLine($"- Question: {failure.Case.Question}");
            builder.AppendLine($"- HTTP status: {failure.Status}");
            builder.AppendLine("- Failed fields: " + string.Join(", ", failure.Result.Fields.Where(f => !f.Passed)
                .Select(f => $"{f.Field} (expected `{f.Expected}`, got `{f.Actual}`)")));
            builder.AppendLine().AppendLine("Returned:").AppendLine("```json");
            var returned = failure.Returned.Length > 6000 ? failure.Returned[..6000] + "..." : failure.Returned;
            builder.AppendLine(returned.Trim());
            builder.AppendLine("```").AppendLine();
        }
        return builder.ToString();
    }
}
