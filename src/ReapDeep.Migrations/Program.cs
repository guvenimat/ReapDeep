using MySqlConnector;
using Npgsql;
using ReapDeep.Kafka;
using ReapDeep.Migrations;
using ReapDeep.Replay;
using ReapDeep.ServiceDefaults;

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    Console.Error.WriteLine($"Migration failed: {(e.ExceptionObject as Exception)?.Message ?? e.ExceptionObject}");
    Environment.Exit(1);
};

var env = SecretFiles.Lookup(SecretFiles.Environment(), File.ReadAllText);
MigrationSettings.Use(env);
var kafka = KafkaSettings.TryFrom(MigrationSettings.Get);
var kafkaOptions = KafkaSetupOptions.From(MigrationSettings.Get);
var schema = StarRocksSchemaSettings.FromEnvironment();
if (args is ["kafka-check"])
    return await KafkaCheck.RunAsync(kafka ?? throw new InvalidOperationException("Kafka__BootstrapServers is not set"), kafkaOptions,
        MigrationSettings.Get("ConnectionStrings:StarRocksAdmin"), schema);

var settings = MigrationSettings.FromEnvironment();
var migrations = MigrationCatalog.Load(typeof(MigrationCatalog).Assembly);

var pgBuilder = new NpgsqlSlimDataSourceBuilder(settings.Postgres);
pgBuilder.EnableTransportSecurity();
await using var pg = pgBuilder.Build();
await using var conn = await Retry("PostgreSQL", () => pg.OpenConnectionAsync().AsTask());
var history = new MigrationRepository(conn);
await history.LockAsync();
await history.EnsureHistoryAsync();

await history.BaselinePostgresAsync();
foreach (var m in MigrationCatalog.Pending(migrations, await history.AppliedAsync(MigrationCatalog.Postgres), MigrationCatalog.Postgres))
{
    await history.ApplyAsync(m);
    Console.WriteLine($"postgres: applied {m.Version}_{m.Name}");
}
if (settings.ReadApiKey is { } readKey && await history.SeedReadKeyAsync(readKey)) Console.WriteLine("postgres: added the local read API key");

if (kafka is not null)
{
    var created = await Retry("Kafka", () => KafkaTopics.EnsureAsync(kafka, KafkaTopics.Required(kafka, kafkaOptions.Partitions),
        kafkaOptions.CreateTopics, kafkaOptions.ReplicationFactor, TimeSpan.FromSeconds(10)));
    Console.WriteLine(created.Count == 0 ? $"kafka: topics are present ({kafka})" : $"kafka: created {string.Join(", ", created)} ({kafka})");
}

var storeOptions = ObjectStoreOptions.FromEnvironment(MigrationSettings.Get);
if (storeOptions.IsConfigured)
{
    using var store = new S3ObjectStore(storeOptions);
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await store.EnsureBucketAsync(CancellationToken.None);
            Console.WriteLine($"object store: bucket {storeOptions.Bucket} is ready");
            break;
        }
        catch (Exception ex) when (attempt < 60)
        {
            Console.WriteLine($"object store is not ready ({ex.Message}), retrying");
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

if (settings.StarRocksAdmin is { } starRocks)
{
    await using var sr = await Retry("StarRocks", async () =>
    {
        var c = new MySqlConnection(starRocks);
        await c.OpenAsync();
        return c;
    });
    var analytics = new StarRocksMigrationRepository(sr);
    var existingSchema = await analytics.SchemaExistsAsync();
    if (existingSchema && (schema.ReplicationNum != StarRocksSchemaSettings.DefaultReplicationNum || schema.Buckets != StarRocksSchemaSettings.DefaultBuckets))
        Console.WriteLine("starrocks: StarRocks__ReplicationNum/Buckets apply to new tables only; existing tables keep their settings");
    if (existingSchema && (await history.AppliedAsync(MigrationCatalog.StarRocks)).Count == 0)
        foreach (var m in migrations.Where(m => m.Target == MigrationCatalog.StarRocks && m.Version is "0001" or "0002"))
            await history.RecordAsync(m, note: "starrocks: existing schema, marked");
    foreach (var m in MigrationCatalog.Pending(migrations, await history.AppliedAsync(MigrationCatalog.StarRocks), MigrationCatalog.StarRocks))
    {
        foreach (var statement in MigrationCatalog.Statements(m.Sql))
        {
            if (kafka is not null && MigrationCatalog.RoutineLoadJob(statement, RoutineLoads.Database) is { } managed &&
                managed.Database == RoutineLoads.Database && RoutineLoads.Topics.ContainsKey(managed.Name))
                continue;
            if (MigrationCatalog.RoutineLoadJob(statement, RoutineLoads.Database) is { } job && await analytics.RoutineLoadExistsAsync(job.Database, job.Name))
            {
                Console.WriteLine($"starrocks: routine load {job.Database}.{job.Name} already exists, skipped");
                continue;
            }
            await analytics.ExecuteAsync(StarRocksSchema.Configure(statement, schema));
        }
        await history.RecordAsync(m);
        Console.WriteLine($"starrocks: applied {m.Version}_{m.Name}");
    }
    if (kafka is not null) await RoutineLoads.SyncAsync(sr, conn, kafka, migrations, kafkaOptions.RecreateRoutineLoads);
    if (schema.ManageUsers)
        foreach (var statement in StarRocksUsers.Statements(env))
            await analytics.ExecuteAsync(statement);
    else
        Console.WriteLine("starrocks: users and grants are managed outside ReapDeep (StarRocks__ManageUsers=false)");
    if (schema.ManageSettings)
        foreach (var statement in StarRocksSettings.Statements) await analytics.ExecuteAsync(statement);
    else
        Console.WriteLine("starrocks: global query queue settings are managed outside ReapDeep (StarRocks__ManageSettings=false)");
    if (schema.ManageUsers && schema.ManageSettings)
        Console.WriteLine("starrocks: users, grants and query queue settings are up to date");
}

await history.UnlockAsync();
Console.WriteLine("Migrations are up to date");
return 0;

static async Task<T> Retry<T>(string what, Func<Task<T>> open)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            return await open();
        }
        catch (Exception ex) when (!ConnectErrors.IsPermanent(ex) && attempt < 60 && ex is NpgsqlException or MySqlException or Confluent.Kafka.KafkaException)
        {
            Console.WriteLine($"{what} is not ready ({ex.Message}), retrying");
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
