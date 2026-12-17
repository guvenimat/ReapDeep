using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using ReapDeep.Ingestion.Geo;
using ReapDeep.Ingestion.Infrastructure;
using ReapDeep.PersonWorker.Cohorts;
using ReapDeep.PersonWorker.DataRetention;
using ReapDeep.PersonWorker.Deletion;
using ReapDeep.PersonWorker.Identity;
using ReapDeep.PersonWorker.Operations;
using ReapDeep.PersonWorker.Outbox;
using ReapDeep.PersonWorker.Recommendations;
using ReapDeep.PersonWorker.Replay;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.Destinations;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Groups;
using ReapDeep.QueryApi.Replay;
using ReapDeep.QueryApi.Scim;
using ReapDeep.QueryApi.Sso;
using ReapDeep.Replay;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.Recommender.Infrastructure;
using ReapDeep.ServiceDefaults;
using IngestionGroupsOptions = ReapDeep.Ingestion.Definitions.GroupsOptions;
using IngestionGroupsOptionsValidator = ReapDeep.Ingestion.Definitions.GroupsOptionsValidator;
using WorkerGroupsOptions = ReapDeep.PersonWorker.Groups.GroupsOptions;
using WorkerGroupsOptionsValidator = ReapDeep.PersonWorker.Groups.GroupsOptionsValidator;
using WorkerStarRocksOptions = ReapDeep.PersonWorker.Infrastructure.StarRocksOptions;
using WorkerStarRocksOptionsValidator = ReapDeep.PersonWorker.Infrastructure.StarRocksOptionsValidator;
using IngestionRedisOptions = ReapDeep.Ingestion.Infrastructure.RedisOptions;
using IngestionRedisOptionsValidator = ReapDeep.Ingestion.Infrastructure.RedisOptionsValidator;
using IngestionReplayOptions = ReapDeep.Ingestion.Infrastructure.ReplayOptions;
using IngestionReplayOptionsValidator = ReapDeep.Ingestion.Infrastructure.ReplayOptionsValidator;
using QueryApiReplayOptions = ReapDeep.QueryApi.Replay.ReplayOptions;
using QueryApiReplayOptionsValidator = ReapDeep.QueryApi.Replay.ReplayOptionsValidator;
using WorkerReplayOptions = ReapDeep.PersonWorker.Replay.ReplayOptions;
using WorkerReplayOptionsValidator = ReapDeep.PersonWorker.Replay.ReplayOptionsValidator;
using QueryApiRedisOptions = ReapDeep.QueryApi.Infrastructure.RedisOptions;
using QueryApiRedisOptionsValidator = ReapDeep.QueryApi.Infrastructure.RedisOptionsValidator;

namespace ReapDeep.UnitTests;

public static class AppSettings
{
    static readonly string Root = FindRoot();

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ReapDeep.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    public static IConfiguration Of(string project, params (string Key, string? Value)[] overrides) =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Root, "src", project, "appsettings.json"))
            .AddInMemoryCollection(overrides.Select(o => KeyValuePair.Create(o.Key, o.Value)))
            .Build();

    public static T Bind<T>(IConfiguration cfg, string section) where T : class, new() => cfg.GetSection(section).Get<T>() ?? new T();

    public static IReadOnlyList<string> Failures<T>(IValidateOptions<T> validator, T options) where T : class =>
        validator.Validate(null, options) is { Failed: true } r ? [.. r.Failures] : [];
}

public class SettingsTests
{
    const string Ingestion = "ReapDeep.Ingestion";
    const string Worker = "ReapDeep.PersonWorker";
    const string QueryApi = "ReapDeep.QueryApi";
    const string Recommender = "ReapDeep.Recommender";

    static void Valid<T>(string project, string section, IValidateOptions<T> validator) where T : class, new() =>
        Assert.Empty(AppSettings.Failures(validator, AppSettings.Bind<T>(AppSettings.Of(project), section)));

    [Fact]
    public void Every_service_starts_with_the_values_in_its_appsettings()
    {
        Valid(Ingestion, RegionOptions.Section, new RegionOptionsValidator());
        Assert.True(new RegionOptionsCoverageValidator().Validate(null, AppSettings.Bind<RegionOptions>(AppSettings.Of(Ingestion), RegionOptions.Section)).Succeeded);
        Valid(Ingestion, IngestionOptions.Section, new IngestionOptionsValidator());
        Valid(Ingestion, IngestionGroupsOptions.Section, new IngestionGroupsOptionsValidator());
        Valid(Ingestion, GeoIpOptions.Section, new GeoIpOptionsValidator());
        Valid(Ingestion, IngestionRedisOptions.Section, new IngestionRedisOptionsValidator());
        Valid(Ingestion, IngestionReplayOptions.Section, new IngestionReplayOptionsValidator());
        Valid(Ingestion, ObjectStoreOptions.Section, new ObjectStoreOptionsValidator());
        Valid(Worker, DestinationsOptions.Section, new DestinationsOptionsValidator());
        Valid(Worker, CohortOptions.Section, new CohortOptionsValidator());
        Valid(Worker, DeletionOptions.Section, new DeletionOptionsValidator());
        Valid(Worker, DataRetentionOptions.Section, new DataRetentionOptionsValidator());
        Valid(Worker, ProjectDeletionOptions.Section, new ProjectDeletionOptionsValidator());
        Valid(Worker, RecommendationOptions.Section, new RecommendationOptionsValidator());
        Valid(Worker, RoutineLoadOptions.Section, new RoutineLoadOptionsValidator());
        Valid(Worker, WorkerGroupsOptions.Section, new WorkerGroupsOptionsValidator());
        Valid(Worker, OutboxOptions.Section, new OutboxOptionsValidator());
        Valid(Worker, IdentityOptions.Section, new IdentityOptionsValidator());
        Valid(Worker, WorkerStarRocksOptions.Section, new WorkerStarRocksOptionsValidator());
        Valid(Worker, WorkerReplayOptions.Section, new WorkerReplayOptionsValidator());
        Valid(Worker, ObjectStoreOptions.Section, new ObjectStoreOptionsValidator());
        Valid(QueryApi, RegionOptions.Section, new RegionOptionsValidator());
        Assert.True(new RegionOptionsCoverageValidator().Validate(null, AppSettings.Bind<RegionOptions>(AppSettings.Of(QueryApi), RegionOptions.Section)).Succeeded);
        Valid(QueryApi, QueryApiOptions.Section, new QueryApiOptionsValidator());
        Valid(QueryApi, GroupsOptions.Section, new GroupsOptionsValidator());
        Valid(QueryApi, QueryApiRedisOptions.Section, new QueryApiRedisOptionsValidator());
        Valid(QueryApi, QueryApiReplayOptions.Section, new QueryApiReplayOptionsValidator());
        Valid(QueryApi, ObjectStoreOptions.Section, new ObjectStoreOptionsValidator());
        Valid(QueryApi, DestinationsOptions.Section, new DestinationsOptionsValidator());
        Valid(QueryApi, AuthOptions.Section, new AuthOptionsValidator());
        Valid(QueryApi, AlertOptions.Section, new AlertOptionsValidator());
        Valid(QueryApi, SsoOptions.Section, new SsoOptionsValidator());
        Valid(QueryApi, ScimOptions.Section, new ScimOptionsValidator());
        Valid(QueryApi, AiOptions.Section, new AiOptionsValidator());
        Valid(QueryApi, AiOptions.Section, new AiProvidersValidator());
        Valid(Recommender, RegionOptions.Section, new RegionOptionsValidator());
        Assert.True(new RegionOptionsCoverageValidator().Validate(null, AppSettings.Bind<RegionOptions>(AppSettings.Of(Recommender), RegionOptions.Section)).Succeeded);
        Valid(Recommender, RecommenderOptions.Section, new RecommenderOptionsValidator());
    }

    [Fact]
    public void A_missing_or_out_of_range_value_stops_the_service()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Contains(AppSettings.Failures(new CohortOptionsValidator(), AppSettings.Bind<CohortOptions>(empty, CohortOptions.Section)), f => f.Contains("PollSeconds"));
        var zero = AppSettings.Bind<OutboxOptions>(AppSettings.Of(Worker, ("Outbox:BatchSize", "0")), OutboxOptions.Section);
        Assert.Contains(AppSettings.Failures(new OutboxOptionsValidator(), zero), f => f.Contains("BatchSize"));
        var port = AppSettings.Bind<AlertOptions>(AppSettings.Of(QueryApi, ("Alerts:Smtp:Port", "70000")), AlertOptions.Section);
        Assert.Contains(AppSettings.Failures(new AlertOptionsValidator(), port), f => f.Contains("Port"));
        var watchdog = AppSettings.Bind<RoutineLoadOptions>(AppSettings.Of(Worker, ("RoutineLoad:CheckSeconds", "2")), RoutineLoadOptions.Section);
        Assert.NotEmpty(AppSettings.Failures(new RoutineLoadOptionsValidator(), watchdog));
        var geo = AppSettings.Bind<GeoIpOptions>(AppSettings.Of(Ingestion, ("GeoIp:ReloadSeconds", "9")), GeoIpOptions.Section);
        Assert.Contains(AppSettings.Failures(new GeoIpOptionsValidator(), geo), f => f.Contains("ReloadSeconds"));
        var missingRegion = AppSettings.Bind<RegionOptions>(AppSettings.Of(QueryApi, ("Region:Current", "")), RegionOptions.Section);
        Assert.NotEmpty(AppSettings.Failures(new RegionOptionsValidator(), missingRegion));
        var unknownRegion = AppSettings.Bind<RegionOptions>(AppSettings.Of(QueryApi, ("Region:Current", "mars")), RegionOptions.Section);
        Assert.Contains(AppSettings.Failures(new RegionOptionsCoverageValidator(), unknownRegion), f => f.Contains("Current"));
        var missingHost = AppSettings.Bind<RegionOptions>(AppSettings.Of(QueryApi, ("Region:Hosts:us:IngestUrl", "")), RegionOptions.Section);
        Assert.NotEmpty(AppSettings.Failures(new RegionOptionsCoverageValidator(), missingHost));
        var ssoTimeout = AppSettings.Bind<SsoOptions>(AppSettings.Of(QueryApi, ("Sso:HttpTimeoutSeconds", "0")), SsoOptions.Section);
        Assert.Contains(AppSettings.Failures(new SsoOptionsValidator(), ssoTimeout), f => f.Contains("HttpTimeoutSeconds"));
        var scimLimit = AppSettings.Bind<ScimOptions>(AppSettings.Of(QueryApi, ("Scim:RequestsPerMinute", "0")), ScimOptions.Section);
        Assert.Contains(AppSettings.Failures(new ScimOptionsValidator(), scimLimit), f => f.Contains("RequestsPerMinute"));
        var scimAnonymous = AppSettings.Bind<ScimOptions>(AppSettings.Of(QueryApi, ("Scim:UnauthenticatedRequestsPerMinute", "0")), ScimOptions.Section);
        Assert.Contains(AppSettings.Failures(new ScimOptionsValidator(), scimAnonymous), f => f.Contains("UnauthenticatedRequestsPerMinute"));
        var identityBatch = AppSettings.Bind<IdentityOptions>(AppSettings.Of(Worker, ("Identity:BatchMaxMessages", "0")), IdentityOptions.Section);
        Assert.Contains(AppSettings.Failures(new IdentityOptionsValidator(), identityBatch), f => f.Contains("BatchMaxMessages"));
        var aiKind = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:deepseek:Kind", "other")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiKind), f => f.Contains("Kind"));
        var aiDefault = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:DefaultProvider", "missing")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiDefault), f => f.Contains("DefaultProvider"));
        var aiUrl = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:deepseek:BaseUrl", "")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiUrl), f => f.Contains("BaseUrl"));
        var aiModel = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:deepseek:Model", "")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiModel), f => f.Contains("Model"));
        var aiTokens = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:deepseek:MaxOutputTokens", "0")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiTokens), f => f.Contains("MaxOutputTokens"));
        var aiPrice = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:deepseek:OutputPricePerMillion", "-0.1")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiPrice), f => f.Contains("prices"));
        var aiName = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:Providers:Bad Name:Kind", "fake")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiProvidersValidator(), aiName), f => f.Contains("name"));
        var aiDaily = AppSettings.Bind<AiOptions>(AppSettings.Of(QueryApi, ("Ai:DailyCallsPerProject", "0")), AiOptions.Section);
        Assert.Contains(AppSettings.Failures(new AiOptionsValidator(), aiDaily), f => f.Contains("DailyCallsPerProject"));
    }

    [Fact]
    public void Environment_style_overrides_replace_the_appsettings_values()
    {
        var cohorts = AppSettings.Bind<CohortOptions>(AppSettings.Of(Worker, ("Cohorts:PollSeconds", "5")), CohortOptions.Section);
        Assert.Equal(TimeSpan.FromSeconds(5), cohorts.PollInterval);
        Assert.Equal(TimeSpan.FromDays(1), cohorts.MaxRefreshInterval);
        var recommender = AppSettings.Bind<RecommenderOptions>(AppSettings.Of(Recommender, ("Recommender:RateLimitExemptNetworks", "10.0.0.0/8, 192.168.0.0/16")), RecommenderOptions.Section);
        Assert.Equal(["10.0.0.0/8", "192.168.0.0/16"], recommender.ExemptNetworks);
        Assert.Equal(6000, recommender.RequestsPerMinutePerIp);
    }

    [Fact]
    public void Trusted_networks_are_a_comma_separated_list() =>
        Assert.Equal(["10.0.0.0/8", "172.16.0.0/12"], new ForwardedHeadersSettings { TrustedNetworks = " 10.0.0.0/8,,172.16.0.0/12 " }.Networks);
}
