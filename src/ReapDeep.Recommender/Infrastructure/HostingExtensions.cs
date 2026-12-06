using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using ReapDeep.Recommender.Flags;
using ReapDeep.Recommender.Projects;
using ReapDeep.Recommender.Recommendations;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Recommender.Infrastructure;

public static class HostingExtensions
{
    public const string PublicPolicy = "public";

    public static WebApplicationBuilder AddRecommender(this WebApplicationBuilder builder)
    {
        var cfg = builder.Configuration;
        var services = builder.Services;
        builder.AddReapDeepTelemetry("reapdeep-recommender");
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        });
        services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().WithMethods("GET")));
        var forwarded = cfg.GetSection(ForwardedHeadersSettings.Section).Get<ForwardedHeadersSettings>() ?? new();
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            foreach (var cidr in forwarded.Networks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
        });
        services.AddSingleton(forwarded);
        services.AddOptions<RegionOptions>().BindConfiguration(RegionOptions.Section).Validated<RegionOptions, RegionOptionsValidator>();
        services.AddSingleton<IValidateOptions<RegionOptions>, RegionOptionsCoverageValidator>();
        services.AddOptions<RecommenderOptions>().BindConfiguration(RecommenderOptions.Section).Validated<RecommenderOptions, RecommenderOptionsValidator>();

        var settings = cfg.GetSection(RecommenderOptions.Section).Get<RecommenderOptions>() ?? new();
        var perMinute = settings.RequestsPerMinutePerIp;
        var exempt = RateLimitRules.Networks(settings.RateLimitExemptNetworks);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (ctx, _) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(PublicPolicy, context => perMinute <= 0 || RateLimitRules.IsExempt(context.Connection.RemoteIpAddress, exempt)
                ? RateLimitPartition.GetNoLimiter("off")
                : RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        var pg = new NpgsqlSlimDataSourceBuilder(cfg.GetConnectionString("Postgres"));
        pg.EnableTransportSecurity();
        pg.EnableArrays();
        services.AddSingleton(pg.Build());
        services.AddSingleton<ProjectKeyRepository>();
        services.AddSingleton<ProjectCache>();
        services.AddHostedService(sp => sp.GetRequiredService<ProjectCache>());
        services.AddSingleton<PersonHistoryStore>();
        services.AddSingleton<CatalogRepository>();
        services.AddSingleton<RecommendationCache>();
        services.AddHostedService(sp => sp.GetRequiredService<RecommendationCache>());
        services.AddSingleton<FlagRepository>();
        services.AddSingleton<FlagCache>();
        services.AddHostedService(sp => sp.GetRequiredService<FlagCache>());
        return builder;
    }

    public static WebApplication UseRecommender(this WebApplication app)
    {
        if (app.Services.GetRequiredService<ForwardedHeadersSettings>().Networks.Length > 0) app.UseForwardedHeaders();
        app.UseCors();
        app.UseRateLimiter();
        app.MapRecommend();
        app.MapFlags();
        return app;
    }
}
