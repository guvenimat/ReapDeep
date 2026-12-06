using MySqlConnector;
using Npgsql;
using ReapDeep.Kafka;
using ReapDeep.PersonWorker.Cohorts;
using ReapDeep.PersonWorker.DataRetention;
using ReapDeep.PersonWorker.Deletion;
using ReapDeep.PersonWorker.Destinations;
using ReapDeep.PersonWorker.Groups;
using ReapDeep.PersonWorker.Identity;
using ReapDeep.PersonWorker.Operations;
using ReapDeep.PersonWorker.Outbox;
using ReapDeep.PersonWorker.Recommendations;
using ReapDeep.PersonWorker.Replay;
using ReapDeep.Replay;
using ReapDeep.Destinations;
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
        pg.EnableTransportSecurity();
        pg.EnableArrays();
        services.AddSingleton(pg.Build());

        services.AddSingleton(KafkaSettings.From(k => cfg[k]));
        services.AddOptions<IdentityOptions>().BindConfiguration(IdentityOptions.Section).Validated<IdentityOptions, IdentityOptionsValidator>();
        services.AddOptions<OutboxOptions>().BindConfiguration(OutboxOptions.Section).Validated<OutboxOptions, OutboxOptionsValidator>();
        services.AddOptions<RoutineLoadOptions>().BindConfiguration(RoutineLoadOptions.Section).Validated<RoutineLoadOptions, RoutineLoadOptionsValidator>();
        services.AddOptions<StarRocksOptions>().BindConfiguration(StarRocksOptions.Section).Validated<StarRocksOptions, StarRocksOptionsValidator>();
        services.AddOptions<DeletionOptions>().BindConfiguration(DeletionOptions.Section).Validated<DeletionOptions, DeletionOptionsValidator>();
        services.AddOptions<DataRetentionOptions>().BindConfiguration(DataRetentionOptions.Section).Validated<DataRetentionOptions, DataRetentionOptionsValidator>();
        services.AddOptions<ProjectDeletionOptions>().BindConfiguration(ProjectDeletionOptions.Section).Validated<ProjectDeletionOptions, ProjectDeletionOptionsValidator>();
        services.AddOptions<CohortOptions>().BindConfiguration(CohortOptions.Section).Validated<CohortOptions, CohortOptionsValidator>();
        services.AddOptions<RecommendationOptions>().BindConfiguration(RecommendationOptions.Section).Validated<RecommendationOptions, RecommendationOptionsValidator>();
        services.AddOptions<GroupsOptions>().BindConfiguration(GroupsOptions.Section).Validated<GroupsOptions, GroupsOptionsValidator>();
        services.AddOptions<ReplayOptions>().BindConfiguration(ReplayOptions.Section).Validated<ReplayOptions, ReplayOptionsValidator>();
        services.AddOptions<ObjectStoreOptions>().BindConfiguration(ObjectStoreOptions.Section).Validated<ObjectStoreOptions, ObjectStoreOptionsValidator>();
        services.AddOptions<DestinationsOptions>().BindConfiguration(DestinationsOptions.Section).Validated<DestinationsOptions, DestinationsOptionsValidator>();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DestinationsOptions>>().Value);
        services.AddSingleton<DestinationRepository>();
        services.AddSingleton<DestinationSettingsReader>();
        services.AddSingleton(sp => new DestinationExportRepository(sp.GetService<StarRocksStore>()));
        services.AddSingleton<WarehousePersonRepository>();
        services.AddSingleton<BatchExporterFactory>();
        services.AddSingleton<DestinationExportJob>();
        services.AddSingleton<DestinationTestJob>();
        services.AddSingleton<DestinationSupervisor>();
        var objectStore = cfg.GetSection(ObjectStoreOptions.Section).Get<ObjectStoreOptions>();
        if (objectStore is { IsConfigured: true }) services.AddSingleton<IObjectStore>(new S3ObjectStore(objectStore));
        services.AddSingleton<IdentityResolver>();
        services.AddSingleton<GroupRepository>();
        services.AddSingleton(sp => new GroupSyncService(
            sp.GetRequiredService<GroupRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<GroupsOptions>(),
            sp.GetRequiredService<ILogger<GroupSyncService>>()));
        services.AddSingleton<GroupResolver>();
        services.AddHostedService<GroupSyncJob>();
        services.AddHostedService(sp => new GroupDeletionJob(
            sp.GetRequiredService<GroupRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<GroupsOptions>(),
            sp.GetRequiredService<ILogger<GroupDeletionJob>>()));
        services.AddSingleton<DeadLetterProducer>();
        services.AddHostedService<EventConsumer>();
        services.AddHostedService<RoutineLoadWatchdog>();
        services.AddSingleton<OutboxRepository>();
        services.AddHostedService<OutboxPublisher>();
        services.AddHostedService(sp => sp.GetRequiredService<DestinationSupervisor>());
        services.AddHostedService(sp => sp.GetRequiredService<DestinationExportJob>());
        services.AddHostedService(sp => sp.GetRequiredService<DestinationTestJob>());

        var starRocks = cfg.GetConnectionString("StarRocks");
        if (!string.IsNullOrEmpty(starRocks))
        {
            services.AddSingleton(new MySqlDataSource(starRocks));
            services.AddSingleton<StarRocksDeleter>();
            services.AddSingleton<StarRocksStore>();
        }
        services.AddSingleton<DataRetentionRepository>();
        services.AddHostedService(sp => new DataRetentionJob(
            sp.GetRequiredService<DataRetentionRepository>(),
            sp.GetService<StarRocksDeleter>(),
            sp.GetRequiredService<DataRetentionOptions>(),
            sp.GetRequiredService<ILogger<DataRetentionJob>>()));

        services.AddSingleton<DeletionRepository>();
        services.AddHostedService(sp => new DeletionJob(
            sp.GetRequiredService<DeletionRepository>(),
            sp.GetService<StarRocksDeleter>(),
            sp.GetRequiredService<DeletionOptions>(),
            sp.GetRequiredService<ILogger<DeletionJob>>()));

        services.AddSingleton<ReplayCleanupRepository>();
        services.AddHostedService(sp => new ReplayCleanupJob(
            sp.GetRequiredService<ReplayCleanupRepository>(),
            sp.GetService<IObjectStore>(),
            sp.GetRequiredService<ReplayOptions>(),
            sp.GetRequiredService<ILogger<ReplayCleanupJob>>()));
        services.AddHostedService(sp => new ProjectDeletionJob(
            sp.GetRequiredService<DeletionRepository>(),
            sp.GetService<StarRocksDeleter>(),
            sp.GetService<IObjectStore>(),
            sp.GetRequiredService<ProjectDeletionOptions>(),
            sp.GetRequiredService<ILogger<ProjectDeletionJob>>()));

        services.AddSingleton<CohortRepository>();
        services.AddHostedService(sp => new CohortRefreshJob(
            sp.GetRequiredService<CohortRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<CohortOptions>(),
            sp.GetRequiredService<ILogger<CohortRefreshJob>>()));

        services.AddSingleton<FlagCohortRepository>();
        services.AddHostedService(sp => new FlagCohortSyncJob(
            sp.GetRequiredService<FlagCohortRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<CohortOptions>(),
            sp.GetRequiredService<ILogger<FlagCohortSyncJob>>()));

        services.AddSingleton<RecommendationRepository>();
        services.AddHostedService(sp => new RecommendationRefreshJob(
            sp.GetRequiredService<RecommendationRepository>(),
            sp.GetService<StarRocksStore>(),
            sp.GetRequiredService<RecommendationOptions>(),
            sp.GetRequiredService<ILogger<RecommendationRefreshJob>>()));
        return builder;
    }
}
