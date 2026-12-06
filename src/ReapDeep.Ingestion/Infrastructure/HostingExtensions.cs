using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Npgsql;
using ReapDeep.Ingestion.Capture;
using ReapDeep.Ingestion.Definitions;
using ReapDeep.Ingestion.Geo;
using ReapDeep.Ingestion.Kafka;
using ReapDeep.Ingestion.Privacy;
using ReapDeep.Ingestion.Projects;
using ReapDeep.Ingestion.Replay;
using ReapDeep.Replay;
using ReapDeep.Kafka;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Ingestion.Infrastructure;

public static class HostingExtensions
{
    const long MaxRequestBodyBytes = 2 * 1024 * 1024;

    public static WebApplicationBuilder AddIngestion(this WebApplicationBuilder builder)
    {
        var cfg = builder.Configuration;
        var services = builder.Services;
        builder.AddReapDeepTelemetry("reapdeep-ingestion");

        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = MaxRequestBodyBytes);
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default));
        services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().WithMethods("POST")));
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
        services.AddOptions<IngestionOptions>().BindConfiguration(IngestionOptions.Section).Validated<IngestionOptions, IngestionOptionsValidator>();
        services.AddOptions<GroupsOptions>().BindConfiguration(GroupsOptions.Section).Validated<GroupsOptions, GroupsOptionsValidator>();
        services.AddOptions<RedisOptions>().BindConfiguration(RedisOptions.Section).Validated<RedisOptions, RedisOptionsValidator>();
        services.AddOptions<GeoIpOptions>().BindConfiguration(GeoIpOptions.Section).Validated<GeoIpOptions, GeoIpOptionsValidator>();
        services.AddOptions<ReplayOptions>().BindConfiguration(ReplayOptions.Section).Validated<ReplayOptions, ReplayOptionsValidator>();

        var pg = new NpgsqlSlimDataSourceBuilder(cfg.GetConnectionString("Postgres"));
        pg.EnableTransportSecurity();
        pg.EnableArrays();
        services.AddSingleton(pg.Build());
        services.AddSingleton(KafkaSettings.From(k => cfg[k]));
        services.AddSingleton<EventProducer>();
        services.AddSingleton<RedisConnection>();
        services.AddSingleton<EventDeduplicator>();
        services.AddSingleton<IdempotencyRepository>();
        services.AddHostedService<IdempotencyCleanup>();
        services.AddSingleton<IngestionQuota>();
        services.AddSingleton<GeoLookup>();
        services.AddSingleton<IGeoLookup>(sp => sp.GetRequiredService<GeoLookup>());
        services.AddHostedService<GeoIpReloader>();
        services.AddSingleton<ProjectKeyRepository>();
        services.AddSingleton<ProjectCache>();
        services.AddHostedService(sp => sp.GetRequiredService<ProjectCache>());
        services.AddSingleton<DefinitionTracker>();
        services.AddSingleton<DefinitionRepository>();
        services.AddSingleton<SensitiveDataTracker>();
        services.AddSingleton<SensitiveDataRepository>();
        services.AddOptions<ObjectStoreOptions>().BindConfiguration(ObjectStoreOptions.Section).Validated<ObjectStoreOptions, ObjectStoreOptionsValidator>();
        var objectStore = cfg.GetSection(ObjectStoreOptions.Section).Get<ObjectStoreOptions>();
        if (objectStore is { IsConfigured: true }) services.AddSingleton<IObjectStore>(new S3ObjectStore(objectStore));
        services.AddSingleton<ReplayQuota>();
        services.AddSingleton<ReplayRepository>();
        services.AddHostedService<DefinitionWriter>();
        return builder;
    }

    public static WebApplication UseIngestion(this WebApplication app)
    {
        if (app.Services.GetRequiredService<ForwardedHeadersSettings>().Networks.Length > 0) app.UseForwardedHeaders();
        app.UseCors();
        app.Lifetime.ApplicationStopping.Register(() => app.Services.GetRequiredService<EventProducer>().Flush());
        app.MapCapture();
        app.MapReplay();
        return app;
    }
}
