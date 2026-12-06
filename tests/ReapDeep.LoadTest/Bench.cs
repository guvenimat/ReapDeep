using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ReapDeep.LoadTest;

static class Bench
{
    public const string PerfFlagKey = "perf_checkout";
    public const string PerfExperimentName = "Perf experiment";
    public const string PerfGroupType = "company";
    public const string PerfGroupKey = "c0";

    sealed record Scenario(string Id, string Family, string Name, string Target, string Path, string? Body);

    sealed record CallResult(double Ms, double ServerMs, string Cache, string Sample, string? Error = null);

    public static async Task Run(string api, string key, int runs, string? scenarios)
    {
        runs = Math.Max(1, runs);
        using var http = new HttpClient { BaseAddress = new Uri(api), Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);

        var today = DateTime.UtcNow.Date;
        var range = $"\"date_from\":\"{today.AddDays(-29):yyyy-MM-dd}\",\"date_to\":\"{today:yyyy-MM-dd}\"";
        var person = Seeder.PersonIdFor(42);
        var from30 = Uri.EscapeDataString(today.AddDays(-29).ToString("yyyy-MM-dd"));
        var cohorts = await CohortIds(http);
        var heavy = cohorts.GetValueOrDefault(Cohorts.Heavy);
        var noPurchase = cohorts.GetValueOrDefault(Cohorts.NoPurchase);
        var pro = cohorts.GetValueOrDefault(Cohorts.Pro);
        string InCohort(long id) => $$"""{"scope":"cohort","property":"{{id}}","op":"in"}""";

        var rfm = "\"purchase_event\":\"purchase\",\"amount_property\":\"cart_value\"";
        var weeks = $"\"date_from\":\"{today.AddDays(-27):yyyy-MM-dd}\",\"date_to\":\"{today:yyyy-MM-dd}\"";
        var includeExperiments = ScenarioSelection.Includes(scenarios, "experiments", "x1");
        var includeGroups = ScenarioSelection.Includes(scenarios, "groups", "g1") ||
                            ScenarioSelection.Includes(scenarios, "group-breakdown", "gb1");
        var experimentId = includeExperiments ? await TryExperimentId(http) : null;
        var groupExists = includeGroups && await GroupExists(http);
        var skipped = new List<string>();

        var list = new List<Scenario>
        {
            new("1", "trends", "Trends total, 30 days daily", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"total"}],"interval":"day",{{range}}}"""),
            new("2", "trends", "Trends unique users (colocate join)", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day",{{range}}}"""),
            new("3", "trends", "Unique users + device_type breakdown + filter", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day","breakdown":{"property":"$device_type","limit":5},"filters":[{"property":"utm_source","op":"eq","value":"google"}],{{range}}}"""),
            new("4", "trends", "Trends with person property filter", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day","filters":[{"scope":"person","property":"plan","op":"eq","value":"pro"}],{{range}}}"""),
            new("5a", "trends", "Trends total, deduplicate=false", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"total"}],"interval":"day","deduplicate":false,{{range}}}"""),
            new("5b", "trends", "Trends total, deduplicate=true", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"total"}],"interval":"day","deduplicate":true,{{range}}}"""),
            new("6", "funnels", "Funnel pageview > signup > purchase, 7d window", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,{{range}}}"""),
            new("7", "funnels", "Funnel + device_type breakdown", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"breakdown":{"property":"$device_type","limit":5},{{range}}}"""),
            new("6s", "funnels", "Funnel 3 steps, sampling 10%", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"sampling":0.1,{{range}}}"""),
            new("7s", "funnels", "Funnel + breakdown, sampling 25%", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"breakdown":{"property":"$device_type","limit":5},"sampling":0.25,{{range}}}"""),
            new("8a", "events", "Events of one person, 30 days (bucket pruning)", "-", $"/api/v1/events?person_id={person}&limit=200&date_from={from30}", null),
            new("8b", "events", "Latest 50 events (7 days)", "-", "/api/v1/events?limit=50", null),
            new("9a", "cohorts", "Trends total + cohort filter (vs 1)", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"total"}],"interval":"day","filters":[{{InCohort(heavy)}}],{{range}}}"""),
            new("9b", "cohorts", "Unique users + cohort filter (vs 2)", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day","filters":[{{InCohort(heavy)}}],{{range}}}"""),
            new("9c", "cohorts", "Unique users, breakdown by 2 cohorts", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day","breakdown":{"scope":"cohort","cohort_ids":[{{heavy}},{{pro}}]},{{range}}}"""),
            new("9d", "cohorts", "Funnel 3 steps + cohort filter (vs 6)", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"filters":[{{InCohort(noPurchase)}}],{{range}}}"""),
            new("9e", "cohorts", "Funnel, breakdown by 2 cohorts (vs 7)", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"breakdown":{"scope":"cohort","cohort_ids":[{{heavy}},{{pro}}]},{{range}}}"""),
            new("9f", "cohorts", "Funnel 10% sampling + cohort filter (vs 6s)", "< 3 s", "/api/v1/query/funnels",
                $$"""{"steps":[{"event":"$pageview"},{"event":"signup"},{"event":"purchase"}],"window_seconds":604800,"sampling":0.1,"filters":[{{InCohort(heavy)}}],{{range}}}"""),
            new("10a", "rfm", "RFM, 365-day window (all buyers)", "< 1.5 s", "/api/v1/query/rfm", $$"""{"window_days":365,{{rfm}}}"""),
            new("10b", "rfm", "RFM + person property filter", "< 1.5 s", "/api/v1/query/rfm",
                $$"""{"window_days":365,{{rfm}},"filters":[{"scope":"person","property":"plan","op":"eq","value":"pro"}]}"""),
            new("11a", "lifecycle", "Lifecycle weekly, any event, 90-day look-back", "< 2 s", "/api/v1/query/lifecycle",
                $$"""{"period":"week","lookback_days":90,{{weeks}}}"""),
            new("11b", "lifecycle", "Lifecycle daily, purchase, 365-day look-back", "< 2 s", "/api/v1/query/lifecycle",
                $$"""{"event":"purchase","period":"day","lookback_days":365,{{range}}}"""),
            new("11c", "lifecycle", "Lifecycle weekly, any event + cohort filter", "< 2 s", "/api/v1/query/lifecycle",
                $$"""{"period":"week","lookback_days":90,"filters":[{{InCohort(heavy)}}],{{weeks}}}"""),
            new("r1", "retention", "Retention signup -> pageview, weekly, 8 periods", "< 2 s", "/api/v1/query/retention",
                $$"""{"start_event":"signup","return_event":"$pageview","period":"week","periods":8,{{range}}}"""),
            new("p1", "paths", "Paths from $pageview, depth 5", "< 3 s", "/api/v1/query/paths",
                $$"""{"start_event":"$pageview","depth":5,"window_seconds":86400,{{range}}}"""),
            new("s1", "stickiness", "Stickiness $pageview, daily", "< 2 s", "/api/v1/query/stickiness",
                $$"""{"event":"$pageview","interval":"day",{{range}}}"""),
            new("w1", "web", "Web analytics, 30 days", "< 2 s", "/api/v1/query/web", "{" + range + "}"),
            new("h1", "heatmap", "Heatmap $autocapture, /checkout", "< 2 s", "/api/v1/query/heatmap",
                $$"""{"pathname":"/checkout","event":"$autocapture","viewport":"all",{{range}}}"""),
            new("c1", "rfm-currency", "RFM with base currency, 365-day window", "< 1.5 s", "/api/v1/query/rfm",
                $$"""{"window_days":365,{{rfm}}}"""),
            new("gb1", "group-breakdown", "Trends unique users, group property breakdown", "< 1 s", "/api/v1/query/trends",
                $$"""{"series":[{"event":"$pageview","metric":"unique_users"}],"interval":"day","breakdown":{"scope":"group","group_type":"company","property":"name","limit":10},{{range}}}"""),
        };

        if (experimentId is { } exp)
            list.Add(new("x1", "experiments", "Experiment results, conversion", "< 1.5 s", $"/api/v1/experiments/{exp}/results", null));
        else if (includeExperiments)
            skipped.Add("experiments: skipped, no experiment was found");

        if (groupExists)
            list.Add(new("g1", "groups", "Group detail, company c0, 30 days", "< 1 s", $"/api/v1/groups/detail?type={PerfGroupType}&key={PerfGroupKey}", null));
        else if (includeGroups)
            skipped.Add("groups: skipped, company c0 was not found");

        var selected = list.Where(s => ScenarioSelection.Includes(scenarios, s.Family, s.Id)).ToList();
        var rows = new List<string[]>();
        foreach (var s in selected)
        {
            if ((s.Family == "cohorts" || s.Id == "11c") && cohorts.Count < 3)
            {
                skipped.Add($"{s.Id}: skipped, cohorts are not ready");
                continue;
            }
            var coldResult = await Call(http, s);
            if (coldResult.Error is not null)
            {
                Console.WriteLine($"  {s.Id,-4} {s.Name,-52} ERROR {coldResult.Error}");
                rows.Add([s.Id, s.Name, "-", "-", "-", "-", "-", "-", coldResult.Cache, s.Target, "ERROR", "", coldResult.Error]);
                continue;
            }
            var (cold, coldServer, coldCache, sample) = (coldResult.Ms, coldResult.ServerMs, coldResult.Cache, coldResult.Sample);
            var client = new List<double>();
            var server = new List<double>();
            var caches = new List<string>();
            string? error = null;
            for (var i = 0; i < runs; i++)
            {
                var warm = await Call(http, s);
                caches.Add(warm.Cache);
                if (warm.Error is not null)
                {
                    error = $"warm: {warm.Error}";
                    break;
                }
                client.Add(warm.Ms);
                server.Add(warm.ServerMs);
            }
            var warmMax = client.Count == 0 ? 0 : client.Max();
            var serverMax = server.Count == 0 ? 0 : server.Max();
            var p50 = Stats.Percentile(client.Order().ToArray(), 0.5);
            var serverP50 = Stats.Percentile(server.Order().ToArray(), 0.5);
            var limit = s.Target switch { "< 1 s" => 1000, "< 1.5 s" => 1500, "< 2 s" => 2000, "< 3 s" => 3000, _ => double.MaxValue };
            var cacheText = $"{coldCache}/{string.Join("|", caches.Distinct())}";
            Console.WriteLine($"  {s.Id,-4} {s.Name,-52} cold {cold,8:0} ms  warm p50 {p50,7:0} ms  max {warmMax,7:0} ms  server p50 {serverP50,7:0} ms  max {serverMax,7:0} ms  cache {cacheText}"
                + (error is null ? "" : $"  ERROR {error}"));
            rows.Add([
                s.Id, s.Name, $"{Stats.Ms(cold)} ms", $"{Stats.Ms(coldServer)} ms",
                client.Count == 0 ? "-" : $"{Stats.Ms(p50)} ms", client.Count == 0 ? "-" : $"{Stats.Ms(warmMax)} ms",
                server.Count == 0 ? "-" : $"{Stats.Ms(serverP50)} ms", server.Count == 0 ? "-" : $"{Stats.Ms(serverMax)} ms",
                cacheText, s.Target,
                error is not null ? "ERROR" : limit == double.MaxValue ? "-" : warmMax < limit ? "PASS" : "FAIL", sample, error ?? "",
            ]);
        }

        Report.Heading($"Query benchmark (project 2, 30 days, {runs} warm runs after 1 cold run, scenarios: {(string.IsNullOrWhiteSpace(scenarios) ? "all" : scenarios)})");
        Report.Table(["#", "Scenario", "Cold client", "Cold server", "Warm p50 client", "Warm max client", "Warm p50 server", "Warm max server", "X-Cache", "Target (max)", "Result", "Result sample", "Error"], rows);
        foreach (var skip in skipped)
        {
            Console.WriteLine($"  {skip}");
            Report.Line($"- {skip}");
        }
    }

    static async Task<Dictionary<string, long>> CohortIds(HttpClient http)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/v1/cohorts"));
        return doc.RootElement.GetProperty("cohorts").EnumerateArray()
            .Where(c => c.GetProperty("status").GetString() == "ready")
            .ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("id").GetInt64());
    }

    static async Task<long?> TryExperimentId(HttpClient http)
    {
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/v1/experiments"));
            foreach (var experiment in doc.RootElement.GetProperty("experiments").EnumerateArray())
                if (experiment.GetProperty("name").GetString() == PerfExperimentName)
                    return experiment.GetProperty("id").GetInt64();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }
        return null;
    }

    static async Task<bool> GroupExists(HttpClient http)
    {
        try
        {
            using var resp = await http.GetAsync($"/api/v1/groups/detail?type={PerfGroupType}&key={PerfGroupKey}");
            return resp.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    static async Task<CallResult> Call(HttpClient http, Scenario s)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(s.Body is null ? HttpMethod.Get : HttpMethod.Post, s.Path);
            req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
            if (s.Body is not null) req.Content = new StringContent(s.Body, Encoding.UTF8, "application/json");
            var sw = Stopwatch.StartNew();
            using var resp = await http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            var ms = sw.Elapsed.TotalMilliseconds;
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = resp.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null;
                var wait = RetryAfter.Seconds(retry, DateTime.UtcNow);
                if (attempt >= 10) return new CallResult(ms, 0, "-", "", $"HTTP 429 after {attempt} attempts");
                Console.WriteLine($"  {s.Id}: 429, waiting {wait}s");
                await Task.Delay(TimeSpan.FromSeconds(wait));
                continue;
            }
            var cache = resp.Headers.TryGetValues("X-Cache", out var cacheValues) ? string.Join(",", cacheValues) : "-";
            if (!resp.IsSuccessStatusCode)
                return new CallResult(ms, 0, cache, "", $"HTTP {(int)resp.StatusCode} {Truncate(body)}");
            if (string.Equals(cache, "HIT", StringComparison.OrdinalIgnoreCase))
                return new CallResult(ms, 0, cache, "", "cache returned HIT");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var server = root.TryGetProperty("took_ms", out var t) ? t.GetDouble() : 0;
            return new CallResult(ms, server, cache, Summarize(root));
        }
    }

    static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "...";

    static string Summarize(JsonElement root)
    {
        if (root.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Array) return $"{events.GetArrayLength()} events";
        if (root.TryGetProperty("current", out var current) && current.ValueKind == JsonValueKind.Object)
            return $"current {Stats.N(current.GetProperty("visitors").GetDouble())} visitors, {Stats.N(current.GetProperty("pageviews").GetDouble())} pageviews";
        if (root.TryGetProperty("cohorts", out var retention) && retention.ValueKind == JsonValueKind.Array) return $"{retention.GetArrayLength()} cohorts";
        if (root.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Array) return $"{paths.GetArrayLength()} paths";
        if (root.TryGetProperty("buckets", out var buckets) && root.TryGetProperty("persons", out var persons))
            return $"{buckets.GetArrayLength()} buckets, {Stats.N(persons.GetDouble())} persons";
        if (root.TryGetProperty("points", out var points) && root.TryGetProperty("total_clicks", out var clicks))
            return $"{points.GetArrayLength()} points, {Stats.N(clicks.GetDouble())} clicks";
        if (root.TryGetProperty("member_count", out var members)) return $"{Stats.N(members.GetDouble())} members";
        if (root.TryGetProperty("variants", out var variants) && root.TryGetProperty("metric_kind", out _))
            return $"{variants.GetArrayLength()} variants";
        if (root.TryGetProperty("customers", out var customers))
            return $"{Stats.N(customers.GetDouble())} customers, {Stats.N(root.GetProperty("segments").EnumerateArray().Count(x => x.GetProperty("persons").GetInt64() > 0))} segments";
        if (root.TryGetProperty("periods", out var periods) && periods.ValueKind == JsonValueKind.Array)
        {
            var last = periods[periods.GetArrayLength() - 1];
            return $"{periods.GetArrayLength()} periods, last: new {Stats.N(last.GetProperty("new").GetDouble())}, returning {Stats.N(last.GetProperty("returning").GetDouble())}, dormant {Stats.N(last.GetProperty("dormant").GetDouble())}";
        }
        if (!root.TryGetProperty("results", out var results)) return "ok";
        if (results.GetArrayLength() == 0) return "no results";
        var first = results[0];
        if (first.TryGetProperty("steps", out var steps))
            return string.Join(" > ", steps.EnumerateArray().Select(x => Stats.N(x.GetProperty("count").GetDouble()))) + (results.GetArrayLength() > 1 ? $" ({results.GetArrayLength()} groups)" : "");
        return $"total {Stats.N(first.GetProperty("total").GetDouble())}" + (results.GetArrayLength() > 1 ? $" ({results.GetArrayLength()} groups)" : "");
    }
}
