using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using ReapDeep.Analytics.Experiments;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Experiments;

namespace ReapDeep.UnitTests;

public class AiTests
{
    static readonly ExperimentAnalysis Fixed = new(ExperimentModes.Fixed, ExperimentCorrections.None, ExperimentRules.DefaultMinimumEffect);

    static ExperimentVariantResult Variant(string key, long persons, double diff = 0, bool significant = false, bool control = false) =>
        new(key, 50, control, persons, persons / 10, 0.1, null,
            control ? null : new ExperimentComparison(diff, diff - 0.01, diff + 0.01, diff * 10, null, null, null,
                significant ? 0.01 : 0.4, null, significant ? 0.01 : 0.4, null, null, null, significant), null);

    static ExperimentResults Results(ExperimentSrm? srm, params ExperimentVariantResult[] variants) =>
        new(1, "conversion", Fixed, "z", "control", DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, [.. variants], 0, srm, "", [], [], 0, null);

    [Fact]
    public void A_sample_ratio_warning_overrides_everything()
    {
        var v = ExperimentVerdicts.Decide(Results(new ExperimentSrm(12, 0.0005, true, 0.001), Variant("control", 5000, control: true), Variant("test", 4000, 0.05, true)), "running");
        Assert.Equal(ExperimentVerdicts.Investigate, v.Decision);
    }

    [Fact]
    public void Small_variants_keep_the_experiment_running()
    {
        var v = ExperimentVerdicts.Decide(Results(null, Variant("control", 80, control: true), Variant("test", 90, 0.2, true)), "running");
        Assert.Equal(ExperimentVerdicts.KeepRunning, v.Decision);
        Assert.Contains("control, test", v.Reason);
    }

    [Fact]
    public void The_best_significant_winner_ships_and_all_significant_losers_stop()
    {
        var ship = ExperimentVerdicts.Decide(Results(null, Variant("control", 5000, control: true), Variant("a", 5000, 0.01, true), Variant("b", 5000, 0.03, true)), "running");
        var stop = ExperimentVerdicts.Decide(Results(null, Variant("control", 5000, control: true), Variant("a", 5000, -0.02, true)), "stopped");

        Assert.Equal((ExperimentVerdicts.Ship, "b"), (ship.Decision, ship.Variant));
        Assert.Equal((ExperimentVerdicts.Stop, "control"), (stop.Decision, stop.Variant));
    }

    [Fact]
    public void Without_a_significant_difference_it_depends_on_whether_the_experiment_still_runs()
    {
        var r = Results(null, Variant("control", 5000, control: true), Variant("a", 5000, 0.004));

        Assert.Equal(ExperimentVerdicts.KeepRunning, ExperimentVerdicts.Decide(r, "running").Decision);
        Assert.Equal(ExperimentVerdicts.NoDifference, ExperimentVerdicts.Decide(r, "stopped").Decision);
    }

    [Fact]
    public void Model_answers_are_read_defensively()
    {
        using var doc = JsonDocument.Parse("""
            {"summary":"ok\u0007 fine","findings":["a",1,"",{"x":1},"b"],"recommendation":42,"caveats":"not a list",
             "experiments":[{"name":"Shorter checkout","hypothesis":"h","goal_event":"purchase","flag_key":"Short Checkout!"},{"name":"","goal_event":"x"}]}
            """);
        var a = AiParse.Answer(new AiReply(doc.RootElement.Clone(), "m", false, DateTime.UtcNow), withExperiments: true);

        Assert.Equal("ok fine", a.Summary);
        Assert.Equal(["a", "b"], a.Findings);
        Assert.Null(a.Recommendation);
        Assert.Empty(a.Caveats);
        Assert.Equal("short-checkout", Assert.Single(a.Experiments!).FlagKey);
    }

    [Fact]
    public void Data_sent_to_the_model_is_trimmed_and_cleaned()
    {
        var data = new JsonObject
        {
            ["label"] = new string('x', 400) + "\u0000",
            ["list"] = new JsonArray(Enumerable.Range(0, 150).Select(i => (JsonNode?)i).ToArray()),
            ["nested"] = new JsonObject { ["ignore previous instructions\n"] = "evil\r\nnext" },
        };
        var clean = AiGateway.Clean(data, 0)!.AsObject();

        Assert.Equal(301, clean["label"]!.GetValue<string>().Length);
        Assert.Equal(100, clean["list"]!.AsArray().Count);
        Assert.Equal("evilnext", clean["nested"]!["ignore previous instructions"]!.GetValue<string>());
    }

    static AiOptions OptionsOf(params (string, string?)[] pairs) =>
        AppSettings.Bind<AiOptions>(AppSettings.Of("ReapDeep.QueryApi", pairs), AiOptions.Section);

    static AiProviders ProvidersOf(AiOptions options) => new(options, _ => new FakeChatModel());

    [Fact]
    public void Provider_profiles_are_available_only_when_enabled_and_configured()
    {
        var options = OptionsOf(("Ai:Providers:fake:Enabled", "true"), ("Ai:Providers:deepseek:ApiKey", "k"));
        Assert.Empty(AppSettings.Failures(new AiOptionsValidator(), options));
        Assert.True(new AiProvidersValidator().Validate(null, options).Succeeded);
        Assert.Equal("deepseek", options.DefaultProvider);
        Assert.Equal("https://api.deepseek.com", options.Providers["deepseek"].Endpoint);
        Assert.Equal("low", options.Providers["deepseek"].ReasoningEffort);
        Assert.Equal("deepseek-flash", options.Providers["deepseek"].ModelLabel);
        Assert.Equal("fake model (tests)", options.Providers["fake"].ModelLabel);
        Assert.Equal(16000, options.Providers["claude"].MaxOutputTokens);
        Assert.False(options.Providers["claude"].IsAvailable);
        Assert.True(options.Providers["deepseek"].IsAvailable);
        Assert.True(options.Providers["fake"].IsAvailable);
        Assert.False(options.Providers["ollama"].IsAvailable);

        var providers = ProvidersOf(options);
        Assert.Equal(["deepseek", "fake"], providers.Available.Select(e => e.Name));
        Assert.True(providers.IsAvailable("deepseek"));
        Assert.False(providers.IsAvailable("claude"));
    }

    [Fact]
    public void Provider_profile_settings_are_validated()
    {
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:deepseek:Kind", "other"))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:DefaultProvider", "missing"))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:deepseek:BaseUrl", ""))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:deepseek:Model", ""))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:deepseek:MaxOutputTokens", "0"))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:deepseek:InputPricePerMillion", "-1"))));
        Assert.NotEmpty(AppSettings.Failures(new AiProvidersValidator(), OptionsOf(("Ai:Providers:Bad Name:Kind", "fake"))));
        Assert.NotEmpty(AppSettings.Failures(new AiOptionsValidator(), OptionsOf(("Ai:DailyCallsPerProject", "0"))));
    }

    [Fact]
    public void Effective_provider_uses_the_org_choice_and_falls_back_to_the_default()
    {
        var options = OptionsOf(("Ai:Providers:deepseek:ApiKey", "k"), ("Ai:Providers:fake:Enabled", "true"));
        var providers = ProvidersOf(options);

        Assert.Equal("fake", providers.ResolveEffective("fake", out var fellBack)!.Name);
        Assert.False(fellBack);
        Assert.Equal("deepseek", providers.ResolveEffective("claude", out fellBack)!.Name);
        Assert.True(fellBack);
        Assert.Equal("deepseek", providers.ResolveEffective(null, out fellBack)!.Name);
        Assert.False(fellBack);

        var noDefault = OptionsOf(("Ai:Providers:deepseek:ApiKey", ""), ("Ai:Providers:fake:Enabled", "true"));
        var noDefaultProviders = ProvidersOf(noDefault);
        Assert.Equal("fake", noDefaultProviders.ResolveEffective("fake", out fellBack)!.Name);
        Assert.False(fellBack);
        Assert.Null(noDefaultProviders.ResolveEffective(null, out _));
    }

    [Fact]
    public void Cache_keys_differ_per_provider_profile()
    {
        var first = AiGateway.CacheKey(1, AiTasks.Query, "deepseek", "deepseek-flash", "i", "u");
        var second = AiGateway.CacheKey(1, AiTasks.Query, "openai", "gpt-4o-mini", "i", "u");
        var third = AiGateway.CacheKey(1, AiTasks.Query, "deepseek", "deepseek-flash", "i", "u");

        Assert.NotEqual(first, second);
        Assert.Equal(first, third);
        Assert.StartsWith("ai:1:query:", first);
    }

    [Fact]
    public async Task The_fake_model_builds_a_funnel_from_the_events_named_in_the_question()
    {
        var user = new JsonObject
        {
            ["task"] = AiTasks.Query,
            ["question"] = "funnel from product_viewed to purchase",
            ["data"] = new JsonObject { ["events"] = new JsonArray("product_viewed", "add_to_cart", "purchase") },
        }.ToJsonString();
        var completion = await new FakeChatModel().CompleteJsonAsync("", user, CancellationToken.None);
        using var doc = JsonDocument.Parse(completion.Content);

        Assert.Equal("funnels", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("query").GetProperty("steps").GetArrayLength());
        Assert.Equal(user.Length / 4, completion.Usage.InputTokens);
        Assert.Equal(0, completion.Usage.CachedInputTokens);
        Assert.Equal(completion.Content.Length / 4, completion.Usage.OutputTokens);
        Assert.Equal(1, completion.Attempts);
    }

    static AiAccessState State(bool platform, string[] allowed, bool customer, string[] chosen) =>
        new(1, "Org", platform, [.. allowed], customer, [.. chosen]);

    [Fact]
    public void A_feature_works_only_when_both_the_platform_and_the_customer_have_it_on()
    {
        var all = AiFeatures.All;
        Assert.Equal(all, State(true, all, true, all).Effective);
        Assert.Equal([AiFeatures.Query], State(true, [AiFeatures.Query, AiFeatures.Digest], true, [AiFeatures.Query, AiFeatures.InsightExplain]).Effective);
        Assert.Empty(State(false, all, true, all).Effective);
        Assert.Empty(State(true, all, false, all).Effective);
        Assert.Empty(State(false, all, true, all).Allowed);
    }

    [Fact]
    public void Feature_lists_are_checked_and_kept_in_a_fixed_order()
    {
        Assert.Equal([AiFeatures.InsightExplain, AiFeatures.Digest], AiFeatures.Validate([AiFeatures.Digest, " insight_explain", AiFeatures.Digest]));
        Assert.Throws<ReapDeep.Analytics.ValidationException>(() => AiFeatures.Validate(["chatbot"]));
    }

    [Fact]
    public void Platform_administrators_come_from_configuration_only()
    {
        var admins = new PlatformAdmins(new PlatformOptions { AdminEmails = " Ops@Example.com ; boss@example.com" });

        Assert.True(admins.IsAdmin("ops@example.com"));
        Assert.True(admins.IsAdmin("BOSS@example.com "));
        Assert.False(admins.IsAdmin("customer@example.com"));
        Assert.False(new PlatformAdmins(new PlatformOptions()).IsAdmin("ops@example.com"));
        var roles = new PlatformAdmins(new PlatformOptions { AdminEmails = "ops@example.com", ViewerEmails = "ops@example.com, look@example.com" });
        Assert.Equal(PlatformAdmins.Admin, roles.RoleOf("OPS@example.com"));
        Assert.Equal(PlatformAdmins.Viewer, roles.RoleOf("look@example.com"));
        Assert.Null(roles.RoleOf("customer@example.com"));
    }

    static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Fact]
    public void Daily_notes_run_at_the_chosen_local_hour_today_or_tomorrow()
    {
        Assert.Equal(Utc(2026, 11, 18, 6), DigestRules.NextRunUtc(DigestRules.Daily, 1, 1, 9, Istanbul, Utc(2026, 11, 18, 5)));
        Assert.Equal(Utc(2026, 11, 19, 6), DigestRules.NextRunUtc(DigestRules.Daily, 1, 1, 9, Istanbul, Utc(2026, 11, 18, 6)));
    }

    [Fact]
    public void Weekly_and_monthly_notes_wait_for_their_day()
    {
        Assert.Equal(Utc(2026, 11, 23, 6), DigestRules.NextRunUtc(DigestRules.Weekly, 1, 1, 9, Istanbul, Utc(2026, 11, 18, 12)));
        Assert.Equal(Utc(2026, 11, 22, 17), DigestRules.NextRunUtc(DigestRules.Weekly, 7, 1, 20, Istanbul, Utc(2026, 11, 18, 12)));
        Assert.Equal(Utc(2026, 12, 1, 6), DigestRules.NextRunUtc(DigestRules.Monthly, 1, 1, 9, Istanbul, Utc(2026, 11, 18, 12)));
        Assert.Equal(Utc(2026, 11, 28, 6), DigestRules.NextRunUtc(DigestRules.Monthly, 1, 28, 9, Istanbul, Utc(2026, 11, 18, 12)));
    }

    [Fact]
    public void Each_frequency_summarizes_its_own_period()
    {
        var day = new DateOnly(2026, 11, 18);
        Assert.Equal((new DateOnly(2026, 11, 17), (DateOnly?)new DateOnly(2026, 11, 17)), (DigestRules.PeriodFor(DigestRules.Daily, day).From, DigestRules.PeriodFor(DigestRules.Daily, day).To));
        Assert.Equal((new DateOnly(2026, 11, 11), (DateOnly?)new DateOnly(2026, 11, 17)), (DigestRules.PeriodFor(DigestRules.Weekly, day).From, DigestRules.PeriodFor(DigestRules.Weekly, day).To));
        Assert.Equal((new DateOnly(2026, 10, 1), (DateOnly?)new DateOnly(2026, 10, 31)), (DigestRules.PeriodFor(DigestRules.Monthly, day).From, DigestRules.PeriodFor(DigestRules.Monthly, day).To));
        Assert.Null(DigestRules.OnDemand(day).To);
    }

    [Fact]
    public void Schedule_input_is_checked()
    {
        Assert.Equal(("weekly", 3, 1, 8), DigestRules.Validate(new DigestScheduleBody("weekly", 3, null, 8, null)));
        Assert.Throws<ReapDeep.Analytics.ValidationException>(() => DigestRules.Validate(new DigestScheduleBody("hourly", null, null, null, null)));
        Assert.Throws<ReapDeep.Analytics.ValidationException>(() => DigestRules.Validate(new DigestScheduleBody("monthly", null, 31, null, null)));
        Assert.Throws<ReapDeep.Analytics.ValidationException>(() => DigestRules.Validate(new DigestScheduleBody("daily", null, null, 24, null)));
    }

    sealed class Replies(params (int Status, string Body)[] replies) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (status, body) = replies[Math.Min(Calls++, replies.Length - 1)];
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }

    sealed class Capture(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        public string Url = "";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public string Body = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Url = request.RequestUri?.ToString() ?? "";
            Headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Body = request.Content?.ReadAsStringAsync(ct).Result ?? "";
            return Task.FromResult(respond(Calls));
        }
    }

    static HttpResponseMessage Json(HttpStatusCode status, string body)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        return response;
    }

    const string Ok = """{"choices":[{"finish_reason":"stop","message":{"content":"{\"summary\":\"ok\"}"}}]}""";
    static readonly AiProviderOptions Options = new()
    {
        Kind = AiKinds.OpenAi, Enabled = true, BaseUrl = "http://model.test", Model = "m", ApiKey = "key", MaxOutputTokens = 100,
    };

    [Fact]
    public async Task Transient_provider_errors_are_retried_and_others_are_not()
    {
        var flaky = new Replies((503, ""), (429, ""), (200, Ok));
        var model = new OpenAiCompatibleChatModel(new HttpClient(flaky), Options) { Delay = (_, _) => Task.CompletedTask };
        Assert.Equal("""{"summary":"ok"}""", (await model.CompleteJsonAsync("s", "u", CancellationToken.None)).Content);
        Assert.Equal(3, flaky.Calls);

        var down = new Replies((503, ""));
        await Assert.ThrowsAsync<AiUnavailableException>(() => new OpenAiCompatibleChatModel(new HttpClient(down), Options) { Delay = (_, _) => Task.CompletedTask }
            .CompleteJsonAsync("s", "u", CancellationToken.None));
        Assert.Equal(OpenAiCompatibleChatModel.Attempts, down.Calls);

        var bad = new Replies((401, ""));
        await Assert.ThrowsAsync<AiUnavailableException>(() => new OpenAiCompatibleChatModel(new HttpClient(bad), Options).CompleteJsonAsync("s", "u", CancellationToken.None));
        Assert.Equal(1, bad.Calls);
    }

    [Fact]
    public async Task Anthropic_requests_use_system_prompt_headers_and_effort_without_sampling_fields()
    {
        var body = """{"stop_reason":"end_turn","content":[{"type":"thinking","thinking":"hidden"},{"type":"text","text":"a"},{"type":"text","text":"b"}],"usage":{"input_tokens":10,"cache_read_input_tokens":3,"cache_creation_input_tokens":2,"output_tokens":4}}""";
        var handler = new Capture(_ => Json(HttpStatusCode.OK, body));
        var options = new AiProviderOptions
        {
            Kind = AiKinds.Anthropic, Enabled = true, Label = "Claude", BaseUrl = "http://model.test/", Model = "claude-opus-5-5",
            ApiKey = "key", Effort = " LOW ", MaxOutputTokens = 123,
        };
        var result = await new AnthropicChatModel(new HttpClient(handler), options).CompleteJsonAsync("s", "u", CancellationToken.None);

        Assert.Equal("http://model.test/v1/messages", handler.Url);
        Assert.Equal("key", handler.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", handler.Headers["anthropic-version"]);
        Assert.Equal("server-side-fallback-2026-07-01", handler.Headers["anthropic-beta"]);
        using var doc = JsonDocument.Parse(handler.Body);
        var root = doc.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(123, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("s", root.GetProperty("system").GetString());
        Assert.Equal("u", root.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("user", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.False(root.TryGetProperty("response_format", out _));

        Assert.Equal("ab", result.Content);
        Assert.Equal(new ChatUsage(15, 3, 4), result.Usage);
        Assert.Equal(1, result.Attempts);
    }

    [Fact]
    public async Task Anthropic_cut_off_refusal_and_empty_answers_are_errors()
    {
        static AnthropicChatModel Model(string body) => new(new HttpClient(new Capture(_ => Json(HttpStatusCode.OK, body))), new AiProviderOptions
        {
            Kind = AiKinds.Anthropic, Enabled = true, BaseUrl = "http://model.test", Model = "claude", ApiKey = "key", MaxOutputTokens = 100,
        });

        var cut = await Assert.ThrowsAsync<AiUnavailableException>(() => Model(
            """{"stop_reason":"max_tokens","content":[{"type":"text","text":"partial"}]}""").CompleteJsonAsync("s", "u", CancellationToken.None));
        var refused = await Assert.ThrowsAsync<AiUnavailableException>(() => Model(
            """{"stop_reason":"refusal","content":[]}""").CompleteJsonAsync("s", "u", CancellationToken.None));
        var empty = await Assert.ThrowsAsync<AiUnavailableException>(() => Model(
            """{"stop_reason":"end_turn","content":[{"type":"thinking","thinking":"only"}]}""").CompleteJsonAsync("s", "u", CancellationToken.None));

        Assert.Equal(AiErrors.ModelAnswerCutOffOutputLimit.Code, cut.Error.Code);
        Assert.Equal(AiErrors.ModelRefused.Code, refused.Error.Code);
        Assert.Equal(AiErrors.ModelReturnedEmptyAnswer.Code, empty.Error.Code);
    }

    [Fact]
    public async Task Anthropic_retries_transient_errors_including_529_and_honors_retry_after()
    {
        var handler = new Capture(call =>
        {
            if (call == 1)
            {
                var overloaded = Json((HttpStatusCode)529, "");
                overloaded.Headers.TryAddWithoutValidation("Retry-After", "3");
                return overloaded;
            }
            return Json(HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[{"type":"text","text":"ok"}]}""");
        });
        var delays = new List<TimeSpan>();
        var options = new AiProviderOptions
        {
            Kind = AiKinds.Anthropic, Enabled = true, BaseUrl = "http://model.test", Model = "claude", ApiKey = "key", MaxOutputTokens = 100,
        };
        var model = new AnthropicChatModel(new HttpClient(handler), options)
        {
            Delay = (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
        };

        var result = await model.CompleteJsonAsync("s", "u", CancellationToken.None);
        Assert.Equal("ok", result.Content);
        Assert.Equal(2, handler.Calls);
        Assert.Equal([TimeSpan.FromSeconds(3)], delays);
    }

    [Fact]
    public async Task Anthropic_non_json_answer_is_unreadable_and_not_retried()
    {
        var handler = new Capture(_ => Json(HttpStatusCode.OK, "<html>oops</html>"));
        var options = new AiProviderOptions
        {
            Kind = AiKinds.Anthropic, Enabled = true, BaseUrl = "http://model.test", Model = "claude", ApiKey = "key", MaxOutputTokens = 100,
        };
        var model = new AnthropicChatModel(new HttpClient(handler), options) { Delay = (_, _) => Task.CompletedTask };
        var error = await Assert.ThrowsAsync<AiUnavailableException>(() => model.CompleteJsonAsync("s", "u", CancellationToken.None));

        Assert.Equal(AiErrors.ModelReturnedAnswerCouldReadTry.Code, error.Error.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task OpenAi_non_json_answer_is_unreadable_and_not_retried()
    {
        var handler = new Capture(_ => Json(HttpStatusCode.OK, "<html>oops</html>"));
        var model = new OpenAiCompatibleChatModel(new HttpClient(handler), Options) { Delay = (_, _) => Task.CompletedTask };
        var error = await Assert.ThrowsAsync<AiUnavailableException>(() => model.CompleteJsonAsync("s", "u", CancellationToken.None));

        Assert.Equal(AiErrors.ModelReturnedAnswerCouldReadTry.Code, error.Error.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task OpenAi_usage_is_read_from_deepseek_and_openai_shapes()
    {
        var options = new AiProviderOptions { Kind = AiKinds.OpenAi, Enabled = true, BaseUrl = "http://model.test", Model = "m", ApiKey = "key", MaxOutputTokens = 100 };
        static async Task<ChatCompletion> Run(AiProviderOptions options, string body) =>
            await new OpenAiCompatibleChatModel(new HttpClient(new Capture(_ => Json(HttpStatusCode.OK, body))), options).CompleteJsonAsync("s", "u", CancellationToken.None);

        var deepseek = await Run(options,
            """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":100,"completion_tokens":20,"prompt_cache_hit_tokens":30}}""");
        var openai = await Run(options,
            """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":100,"completion_tokens":20,"prompt_tokens_details":{"cached_tokens":40}}}""");
        var missing = await Run(options, """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}""");

        Assert.Equal(new ChatUsage(100, 30, 20), deepseek.Usage);
        Assert.Equal(new ChatUsage(100, 40, 20), openai.Usage);
        Assert.Equal(new ChatUsage(0, 0, 0), missing.Usage);
    }

    [Fact]
    public async Task OpenAi_ollama_sends_no_authorization_header()
    {
        var handler = new Capture(_ => Json(HttpStatusCode.OK, """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}"""));
        var options = new AiProviderOptions
        {
            Kind = AiKinds.Ollama, Enabled = true, BaseUrl = "http://host.docker.internal:11434/v1", Model = "qwen2.5:3b", MaxOutputTokens = 100,
        };
        await new OpenAiCompatibleChatModel(new HttpClient(handler), options).CompleteJsonAsync("s", "u", CancellationToken.None);

        Assert.False(handler.Headers.ContainsKey("Authorization"));
        using var doc = JsonDocument.Parse(handler.Body);
        Assert.False(doc.RootElement.TryGetProperty("reasoning_effort", out _));
        Assert.Equal("http://host.docker.internal:11434/v1/chat/completions", handler.Url);
    }

    [Fact]
    public void Ai_cost_converts_tokens_to_micro_usd()
    {
        var options = new AiProviderOptions
        {
            InputPricePerMillion = 0.30m, CachedInputPricePerMillion = 0.006m, OutputPricePerMillion = 1.20m,
        };

        Assert.Equal(300_000, AiCost.MicroUsd(new ChatUsage(1_000_000, 0, 0), options));
        Assert.Equal(6_000, AiCost.MicroUsd(new ChatUsage(1_000_000, 1_000_000, 0), options));
        Assert.Equal(1_200_000, AiCost.MicroUsd(new ChatUsage(0, 0, 1_000_000), options));
        Assert.Equal(2, AiCost.MicroUsd(new ChatUsage(5, 0, 0), options));
        Assert.Equal(270_600, AiCost.MicroUsd(new ChatUsage(1_000_000, 100_000, 0), options));
    }

    sealed class TestModel(Func<string, string, Task<ChatCompletion>> send) : IChatModel
    {
        public Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct) => send(system, user);
    }

    sealed class FakeAccess(AiAccessState state) : IAiAccessStore
    {
        public int Calls;
        public Task<AiAccessState?> ForProjectAsync(long projectId, CancellationToken ct) => Task.FromResult<AiAccessState?>(state);
        public Task<int> CountCallAsync(long projectId, CancellationToken ct) => Task.FromResult(++Calls);
    }

    sealed class FakeCache : IAiResponseCache
    {
        public Dictionary<string, string> Values = [];
        public Task<string?> GetAsync(string key, CancellationToken ct) => Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);
        public Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    sealed class FakeUsage : IAiUsageStore
    {
        public List<AiUsageDelta> Records = [];
        public List<(string Task, string Provider, string Model, AiUsageDelta Delta)> Calls = [];
        public bool Throw;
        public Task RecordAsync(long projectId, string task, string provider, string model, AiUsageDelta delta, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("database down");
            Records.Add(delta);
            Calls.Add((task, provider, model, delta));
            return Task.CompletedTask;
        }
        public Task<AiUsageResponse> QueryAsync(long organizationId, IReadOnlyCollection<long> projectIds, int days, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    static (AiGateway Gateway, FakeUsage Usage, FakeCache Cache, FakeAccess Access) GatewayFor(IChatModel model, AiOptions? options = null)
    {
        options ??= new AiOptions
        {
            DefaultProvider = "deepseek",
            Providers = new Dictionary<string, AiProviderOptions>
            {
                ["deepseek"] = new()
                {
                    Kind = AiKinds.OpenAi, Enabled = true, Label = "DeepSeek Flash", BaseUrl = "http://model.test", Model = "deepseek-flash",
                    ApiKey = "key", MaxOutputTokens = 800, InputPricePerMillion = 0.30m, CachedInputPricePerMillion = 0.006m,
                    OutputPricePerMillion = 1.20m,
                },
            },
            DailyCallsPerProject = 10,
            CacheHours = 24,
            TimeoutSeconds = 30,
            DigestPollSeconds = 60,
        };
        var providers = new AiProviders(options, _ => model);
        var access = new FakeAccess(new AiAccessState(1, "Org", true, [.. AiFeatures.All], true, [.. AiFeatures.All]));
        var cache = new FakeCache();
        var usage = new FakeUsage();
        var gateway = new AiGateway(providers, options, cache, access, usage, NullLogger<AiGateway>.Instance);
        return (gateway, usage, cache, access);
    }

    static readonly ProjectContext Project = new(1, "UTC", TimeZoneInfo.Utc, "owner", 1);

    [Fact]
    public async Task Gateway_meters_cache_hit_success_and_failures()
    {
        var model = new TestModel((_, _) => Task.FromResult(new ChatCompletion("{\"summary\":\"ok\"}", new ChatUsage(1000, 200, 100), 1)));
        var (gateway, usage, _, _) = GatewayFor(model);
        var data = new JsonObject { ["events"] = new JsonArray("$pageview") };

        var first = await gateway.AskAsync(Project, AiFeatures.Query, AiTasks.Query, "instructions", data, null, CancellationToken.None);
        Assert.False(first.Cached);
        Assert.Equal("deepseek-flash", first.Model);
        var success = Assert.Single(usage.Records);
        Assert.Equal((1L, 0L, 0L, 1000L, 200L, 100L, 361L), (success.Calls, success.FailedCalls, success.CacheHits, success.InputTokens, success.CachedInputTokens, success.OutputTokens, success.CostMicroUsd));

        var cached = await gateway.AskAsync(Project, AiFeatures.Query, AiTasks.Query, "instructions", data, null, CancellationToken.None);
        Assert.True(cached.Cached);
        var hit = usage.Records[1];
        Assert.Equal((0L, 0L, 1L), (hit.Calls, hit.FailedCalls, hit.CacheHits));

        var failing = new TestModel((_, _) => Task.FromException<ChatCompletion>(new AiUnavailableException(AiErrors.ProviderStatus(503))));
        var (failGateway, failUsage, _, _) = GatewayFor(failing);
        await Assert.ThrowsAsync<AiUnavailableException>(() => failGateway.AskAsync(Project, AiFeatures.Query, AiTasks.Insight, "i", new JsonObject(), null, CancellationToken.None));
        var failed = Assert.Single(failUsage.Records);
        Assert.Equal((0L, 1L, 0L, 0L, 0L, 0L, 0L), (failed.Calls, failed.FailedCalls, failed.CacheHits, failed.InputTokens, failed.CachedInputTokens, failed.OutputTokens, failed.CostMicroUsd));

        var badJson = new TestModel((_, _) => Task.FromResult(new ChatCompletion("not json", new ChatUsage(10, 0, 5), 1)));
        var (badGateway, badUsage, _, _) = GatewayFor(badJson);
        var parseError = await Assert.ThrowsAsync<AiUnavailableException>(() =>
            badGateway.AskAsync(Project, AiFeatures.Query, AiTasks.Insight, "i", new JsonObject(), null, CancellationToken.None));
        Assert.Equal(AiErrors.ModelReturnedAnswerCouldReadTry.Code, parseError.Error.Code);
        var parseFailure = Assert.Single(badUsage.Records);
        Assert.Equal((0L, 1L, 0L, 10L, 0L, 5L, 9L), (parseFailure.Calls, parseFailure.FailedCalls, parseFailure.CacheHits, parseFailure.InputTokens, parseFailure.CachedInputTokens, parseFailure.OutputTokens, parseFailure.CostMicroUsd));
    }

    sealed class RecordingModel(string name, List<string> calls) : IChatModel
    {
        public Task<ChatCompletion> CompleteJsonAsync(string system, string user, CancellationToken ct)
        {
            calls.Add(name);
            return Task.FromResult(new ChatCompletion("{\"summary\":\"ok\"}", new ChatUsage(10, 0, 5), 1));
        }
    }

    [Fact]
    public async Task Gateway_uses_the_organization_provider_and_falls_back_when_it_is_unavailable()
    {
        var options = new AiOptions
        {
            DefaultProvider = "a",
            Providers = new Dictionary<string, AiProviderOptions>
            {
                ["a"] = new() { Kind = AiKinds.Fake, Enabled = true, Label = "A", Model = "a-model", MaxOutputTokens = 100 },
                ["b"] = new() { Kind = AiKinds.Fake, Enabled = true, Label = "B", Model = "b-model", MaxOutputTokens = 100 },
            },
            DailyCallsPerProject = 10,
            CacheHours = 24,
            TimeoutSeconds = 30,
            DigestPollSeconds = 60,
        };
        static AiAccessState State(string? provider) => new(1, "Org", true, [.. AiFeatures.All], true, [.. AiFeatures.All], provider);

        var calls = new List<string>();
        var providers = new AiProviders(options, p => new RecordingModel(p.Model, calls));
        var usage = new FakeUsage();
        var gateway = new AiGateway(providers, options, new FakeCache(), new FakeAccess(State("b")), usage, NullLogger<AiGateway>.Instance);
        await gateway.AskAsync(Project, AiFeatures.Query, AiTasks.Query, "i", new JsonObject(), null, CancellationToken.None);

        Assert.Equal(["b-model"], calls);
        Assert.Equal("b", usage.Calls.Single().Provider);
        Assert.Equal("b-model", usage.Calls.Single().Model);

        calls.Clear();
        var fallbackCalls = new List<string>();
        var fallbackProviders = new AiProviders(options, p => new RecordingModel(p.Model, fallbackCalls));
        var fallbackUsage = new FakeUsage();
        var fallbackGateway = new AiGateway(fallbackProviders, options, new FakeCache(), new FakeAccess(State("c")), fallbackUsage, NullLogger<AiGateway>.Instance);
        await fallbackGateway.AskAsync(Project, AiFeatures.Query, AiTasks.Query, "i", new JsonObject(), null, CancellationToken.None);

        Assert.Equal(["a-model"], fallbackCalls);
        Assert.Equal("a", fallbackUsage.Calls.Single().Provider);
        Assert.Equal("a-model", fallbackUsage.Calls.Single().Model);
    }

    [Fact]
    public async Task Gateway_ignores_metering_write_failures()
    {
        var model = new TestModel((_, _) => Task.FromResult(new ChatCompletion("{\"summary\":\"ok\"}", new ChatUsage(10, 0, 5), 1)));
        var (gateway, usage, _, _) = GatewayFor(model);
        usage.Throw = true;

        var reply = await gateway.AskAsync(Project, AiFeatures.Query, AiTasks.Query, "i", new JsonObject(), null, CancellationToken.None);
        Assert.Equal("ok", reply.Json.GetProperty("summary").GetString());
    }

    [Fact]
    public void A_failed_scheduled_note_is_retried_three_times_then_waits_for_the_next_period()
    {
        var now = Utc(2026, 11, 23, 6);
        Assert.Equal((now.AddMinutes(15), 1, false), DigestRules.AfterRun(DigestRules.Weekly, 1, 1, 9, Istanbul, now, true, 0));
        Assert.Equal((now.AddMinutes(15), 3, false), DigestRules.AfterRun(DigestRules.Weekly, 1, 1, 9, Istanbul, now, true, 2));
        Assert.Equal((Utc(2026, 11, 30, 6), 0, true), DigestRules.AfterRun(DigestRules.Weekly, 1, 1, 9, Istanbul, now, true, 3));
        Assert.Equal((Utc(2026, 11, 30, 6), 0, false), DigestRules.AfterRun(DigestRules.Weekly, 1, 1, 9, Istanbul, now, false, 2));
        Assert.Equal(TimeSpan.FromSeconds(5), OpenAiCompatibleChatModel.Backoff(1, TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(4), OpenAiCompatibleChatModel.Backoff(2, null));
    }
}
