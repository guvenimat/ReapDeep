using MySqlConnector;
using Npgsql;
using ReapDeep.Kafka;
using ReapDeep.PersonWorker.Cohorts;
using ReapDeep.PersonWorker.Deletion;
using ReapDeep.PersonWorker.Identity;
using ReapDeep.PersonWorker.Operations;
using ReapDeep.PersonWorker.Outbox;
using ReapDeep.PersonWorker.Recommendations;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.PersonWorker.Infrastructure;

public static class HostingExtensions
{
    public static HostApplicationBuilder AddPersonWorker(this HostApplicationBuilder builder)
    {
        var cfg = builder.Configuration;
        var services = builder.Services;
        builder.AddReapDeepTelemetry("reapdeep-person-worker", "ReapDeep.PersonWorker");

        var pg = new NpgsqlSlimDataSourceBuilder(cfg.GetConnectionString("Postgres"));
        pg.EnableArrays();
        services.AddSingleton(pg.Build());

        services.AddSingleton(KafkaSettings.From(k => cfg[k]));
        services.AddSingleton<IdentityResolver>();
        services.AddSingleton<DeadLetterProducer>();
        services.AddHostedService<EventConsumer>();
        services.AddHostedService<RoutineLoadWatchdog>();
        services.AddHostedService<OutboxPublisher>();

        var starRocks = cfg.GetConnectionString("StarRocks");
        if (!string.IsNullOrEmpty(starRocks))
        {
            services.AddSingleton(new MySqlDataSource(starRocks));
            services.AddSingleton<StarRocksDeleter>();
            services.AddSingleton<StarRocksStore>();
        }
        services.AddSingleton(DeletionOptions.From(cfg));
        services.AddHostedService(sp => new DeletionJob(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetService<StarRocksDeleter>(),
            sp.GetRequiredService<DeletionOptions>(),
            sp.GetRequiredService<ILogger<DeletionJob>>()));

        services.AddHostedService(sp => new ProjectDeletionJob(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetService<StarRocksDeleter>(),
            cfg,
            sp.GetRequiredService<ILogger<ProjectDeletionJob>>()));

        services.AddSingleton<CohortRepository>();
        services.AddSingleton(CohortOptions.From(cfg));
        services.AddHostedService(sp => new CohortRefreshJob(
            sp.GetRequiredService<CohortRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<CohortOptions>(),
            sp.GetRequiredService<ILogger<CohortRefreshJob>>()));

        services.AddHostedService(sp => new FlagCohortSyncJob(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetService<StarRocksStore>(),
            cfg,
            sp.GetRequiredService<ILogger<FlagCohortSyncJob>>()));

        services.AddSingleton<RecommendationRepository>();
        services.AddSingleton(RecommendationOptions.From(cfg));
        services.AddHostedService(sp => new RecommendationRefreshJob(
            sp.GetRequiredService<RecommendationRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<RecommendationOptions>(),
            sp.GetRequiredService<ILogger<RecommendationRefreshJob>>()));
        return builder;
    }
}
