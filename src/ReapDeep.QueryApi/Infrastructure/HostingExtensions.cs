using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Threading.RateLimiting;
using MySqlConnector;
using Npgsql;
using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Annotations;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Cohorts;
using ReapDeep.QueryApi.Currency;
using ReapDeep.QueryApi.Deletion;
using ReapDeep.QueryApi.Destinations;
using ReapDeep.Destinations;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Flags;
using ReapDeep.QueryApi.Groups;
using ReapDeep.QueryApi.Insights;
using ReapDeep.QueryApi.Metadata;
using ReapDeep.QueryApi.Organization;
using ReapDeep.QueryApi.Persons;
using ReapDeep.QueryApi.Replay;
using ReapDeep.QueryApi.Scim;
using ReapDeep.QueryApi.Sso;
using ReapDeep.Replay;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Infrastructure;

public static class HostingExtensions
{
    public static WebApplicationBuilder AddQueryApi(this WebApplicationBuilder builder)
    {
        var cfg = builder.Configuration;
        var services = builder.Services;
        SamlCrypto.EnsureRegistered();
        builder.AddReapDeepTelemetry("reapdeep-query-api");

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        });
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddProblemDetails();

        services.AddOptions<RegionOptions>().BindConfiguration(RegionOptions.Section).Validated<RegionOptions, RegionOptionsValidator>();
        services.AddSingleton<IValidateOptions<RegionOptions>, RegionOptionsCoverageValidator>();
        services.AddOptions<QueryApiOptions>().BindConfiguration(QueryApiOptions.Section).Validated<QueryApiOptions, QueryApiOptionsValidator>();
        services.AddOptions<GroupsOptions>().BindConfiguration(GroupsOptions.Section).Validated<GroupsOptions, GroupsOptionsValidator>();
        services.AddOptions<RedisOptions>().BindConfiguration(RedisOptions.Section).Validated<RedisOptions, RedisOptionsValidator>();
        services.AddOptions<AuthOptions>().BindConfiguration(AuthOptions.Section).Validated<AuthOptions, AuthOptionsValidator>();
        services.AddOptions<AlertOptions>().BindConfiguration(AlertOptions.Section).Validated<AlertOptions, AlertOptionsValidator>();
        services.AddOptions<DestinationsOptions>().BindConfiguration(DestinationsOptions.Section).Validated<DestinationsOptions, DestinationsOptionsValidator>();
        services.AddOptions<AiOptions>().BindConfiguration(AiOptions.Section).Validated<AiOptions, AiOptionsValidator>();
        services.AddSingleton<IValidateOptions<AiOptions>, AiProvidersValidator>();
        services.AddOptions<ReplayOptions>().BindConfiguration(ReplayOptions.Section).Validated<ReplayOptions, ReplayOptionsValidator>();
        services.AddOptions<SsoOptions>().BindConfiguration(SsoOptions.Section).Validated<SsoOptions, SsoOptionsValidator>();
        services.AddOptions<ScimOptions>().BindConfiguration(ScimOptions.Section).Validated<ScimOptions, ScimOptionsValidator>();
        services.AddOptions<PlatformOptions>().BindConfiguration(PlatformOptions.Section);
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PlatformOptions>>().Value);
        var settings = cfg.GetSection(QueryApiOptions.Section).Get<QueryApiOptions>() ?? new();
        var auth = cfg.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new();
        var alerts = cfg.GetSection(AlertOptions.Section).Get<AlertOptions>() ?? new();
        var scim = cfg.GetSection(ScimOptions.Section).Get<ScimOptions>() ?? new();

        if (settings.Origins.Length > 0)
            services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(settings.Origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

        var forwarded = cfg.GetSection(ForwardedHeadersSettings.Section).Get<ForwardedHeadersSettings>() ?? new();
        services.AddSingleton(forwarded);
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            foreach (var cidr in forwarded.Networks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
        });

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AuthEndpoints.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = auth.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.AddPolicy(AuthEndpoints.AccountRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = auth.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.AddPolicy(ScimEndpoints.RateLimit, ctx =>
            {
                var token = ScimContext.TryGetRequest(ctx)?.Token;
                return RateLimitPartition.GetFixedWindowLimiter(
                    ScimRules.PartitionKey(token, ctx.Connection.RemoteIpAddress?.ToString()),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = token is null ? scim.UnauthenticatedRequestsPerMinute : scim.RequestsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            });
            o.OnRejected = async (context, ct) =>
            {
                var ctx = context.HttpContext;
                if (!ctx.Request.Path.StartsWithSegments("/scim")) return;
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var value) ? (int)Math.Ceiling(value.TotalSeconds) : 1;
                ctx.Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await ctx.Response.WriteAsJsonAsync(ScimErrorBody.Create(StatusCodes.Status429TooManyRequests, ScimErrors.TooManyRequests),
                    ScimJsonContext.Default.ScimErrorBody, contentType: ScimEndpoints.ContentType, cancellationToken: ct);
            };
        });

        var pg = new NpgsqlSlimDataSourceBuilder(cfg.GetConnectionString("Postgres"));
        pg.EnableTransportSecurity();
        pg.EnableArrays();
        services.AddSingleton(pg.Build());
        services.AddSingleton(new MySqlDataSource(cfg.GetConnectionString("StarRocks")!));
        services.AddSingleton<StarRocksClient>();
        services.AddSingleton<ReapDeep.QueryApi.Health.HealthRepository>();

        services.AddSingleton<AccountRepository>();
        services.AddSingleton<AccountDeletionRepository>();
        services.AddSingleton<RedisConnection>();
        services.AddSingleton<AuthCache>();
        services.AddSingleton<QueryQuota>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<ApiKeyAuthenticator>();
        services.AddHostedService<BootstrapOwner>();

        services.AddSingleton<TrendService>();
        services.AddSingleton<FunnelService>();
        services.AddSingleton<RetentionService>();
        services.AddSingleton<PathService>();
        services.AddSingleton<RfmService>();
        services.AddSingleton<LifecycleService>();
        services.AddSingleton<StickinessService>();
        services.AddSingleton<WebAnalyticsService>();
        services.AddSingleton<HeatmapService>();
        services.AddSingleton<EventService>();
        services.AddOptions<ObjectStoreOptions>().BindConfiguration(ObjectStoreOptions.Section).Validated<ObjectStoreOptions, ObjectStoreOptionsValidator>();
        var objectStore = cfg.GetSection(ObjectStoreOptions.Section).Get<ObjectStoreOptions>();
        if (objectStore is { IsConfigured: true }) services.AddSingleton<IObjectStore>(new S3ObjectStore(objectStore));
        services.AddSingleton<ReplayRepository>();
        services.AddSingleton<ReplayService>();
        services.AddSingleton<AnalyticsCache>();

        services.AddSingleton<PersonRepository>();
        services.AddSingleton<GroupRepository>();
        services.AddSingleton<GroupService>();
        services.AddSingleton<MetadataRepository>();
        services.AddSingleton<ReapDeep.QueryApi.DataQuality.DataQualityRepository>();
        services.AddSingleton<InsightRepository>();
        services.AddSingleton<AnnotationRepository>();
        services.AddSingleton<ActionRepository>();
        services.AddSingleton<DashboardRepository>();
        services.AddSingleton<MemberRepository>();
        services.AddSingleton<ApiKeyRepository>();
        services.AddSingleton<ProjectRepository>();
        services.AddSingleton<CurrencyRepository>();
        services.AddSingleton<DeletionRequestRepository>();
        services.AddSingleton<CohortRepository>();
        services.AddSingleton<CohortService>();
        services.AddSingleton<CatalogRepository>();
        services.AddSingleton<CatalogService>();
        services.AddSingleton<DestinationRepository>();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DestinationsOptions>>().Value);
        services.AddSingleton<DestinationTester>();
        services.AddSingleton<DestinationService>();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SsoOptions>>().Value);
        services.AddSingleton<SsoRepository>();
        services.AddSingleton<SsoHttp>();
        services.AddSingleton<OidcClient>();
        services.AddSingleton<SsoService>();
        services.AddSingleton<SsoTransactionStore>();
        services.AddSingleton<SsoSignInService>();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ScimOptions>>().Value);
        services.AddSingleton<ScimRepository>();
        services.AddSingleton<ScimTokenCache>();
        services.AddSingleton<ScimService>();
        services.AddSingleton<AlertRepository>();
        services.AddSingleton<RootCauseRepository>();
        services.AddSingleton<RootCauseService>();
        services.AddSingleton<WebhookSender>();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AiOptions>>().Value);
        services.AddSingleton(sp => AiProviders.CreateDefault(sp.GetRequiredService<AiOptions>()));
        services.AddSingleton<IAiResponseCache, RedisAiResponseCache>();
        services.AddSingleton<AiGateway>();
        services.AddSingleton<AiAccessRepository>();
        services.AddSingleton<IAiAccessStore>(sp => sp.GetRequiredService<AiAccessRepository>());
        services.AddSingleton<AiUsageRepository>();
        services.AddSingleton<IAiUsageStore>(sp => sp.GetRequiredService<AiUsageRepository>());
        services.AddSingleton<DigestRepository>();
        services.AddSingleton<ReapDeep.QueryApi.Notifications.NotificationRepository>();
        services.AddSingleton<DigestService>();
        services.AddSingleton<PlatformAdmins>();
        services.AddSingleton<EmailSender>();
        services.AddSingleton<AuthTokenRepository>();
        services.AddSingleton<AccountMailer>();
        services.AddHostedService(sp => sp.GetRequiredService<AccountMailer>());
        services.AddSingleton<AlertService>();
        services.AddSingleton<FlagRepository>();
        services.AddSingleton<ExperimentRepository>();
        services.AddSingleton<ExperimentService>();
        if (alerts.RunJob)
        {
            services.AddHostedService<AlertJob>();
            services.AddHostedService<DigestJob>();
        }
        return builder;
    }

    public static WebApplication UseQueryApi(this WebApplication app)
    {
        if (app.Services.GetRequiredService<ForwardedHeadersSettings>().Networks.Length > 0) app.UseForwardedHeaders();
        app.UseExceptionHandler();
        if (app.Services.GetRequiredService<QueryApiOptions>().Origins.Length > 0) app.UseCors();
        app.UseMiddleware<ScimAuthenticationMiddleware>();
        app.UseRateLimiter();
        app.UseMiddleware<ProjectAccessMiddleware>();
        app.UseMiddleware<QueryQuotaMiddleware>();
        app.MapQueryApi();
        return app;
    }
}
