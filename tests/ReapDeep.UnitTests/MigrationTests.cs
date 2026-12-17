using System.Security.Authentication;
using Npgsql;
using ReapDeep.Migrations;

namespace ReapDeep.UnitTests;

public class MigrationTests
{
    static readonly IReadOnlyList<Migration> All = MigrationCatalog.Load(typeof(MigrationCatalog).Assembly);

    [Fact]
    public void Migrations_are_embedded_and_ordered_per_target()
    {
        Assert.Equal(["0001", "0002", "0003", "0004", "0005", "0006", "0007", "0008", "0009", "0010", "0011", "0012", "0013", "0014", "0015", "0016", "0017", "0018", "0019", "0020", "0021", "0022", "0023", "0024", "0025", "0026", "0027", "0028", "0029", "0030", "0031", "0032", "0033", "0034", "0035", "0036", "0037", "0038", "0039", "0040", "0041", "0042", "0043", "0044", "0045", "0046", "0047"], All.Where(m => m.Target == MigrationCatalog.Postgres).Select(m => m.Version));
        Assert.Equal(["0001", "0002", "0003", "0004"], All.Where(m => m.Target == MigrationCatalog.StarRocks).Select(m => m.Version));
        Assert.All(All, m => Assert.False(string.IsNullOrWhiteSpace(m.Sql)));
    }

    [Theory]
    [InlineData("CREATE ROUTINE LOAD analytics.events_from_kafka ON events\nCOLUMNS (a)", "analytics", "events_from_kafka")]
    [InlineData("  create routine load persons_from_kafka on persons", "analytics", "persons_from_kafka")]
    [InlineData("CREATE ROUTINE LOAD other.job_1 ON t", "other", "job_1")]
    public void Routine_load_statements_are_recognized(string statement, string database, string name) =>
        Assert.Equal((database, name), MigrationCatalog.RoutineLoadJob(statement, "analytics"));

    [Fact]
    public void Other_statements_are_not_routine_loads()
    {
        Assert.Null(MigrationCatalog.RoutineLoadJob("CREATE TABLE IF NOT EXISTS events (a INT)", "analytics"));
        Assert.Null(MigrationCatalog.RoutineLoadJob("PAUSE ROUTINE LOAD FOR analytics.events_from_kafka", "analytics"));
    }

    [Fact]
    public void Every_routine_load_in_the_migrations_can_be_skipped_when_it_exists()
    {
        var creates = All.Where(m => m.Target == MigrationCatalog.StarRocks).SelectMany(m => MigrationCatalog.Statements(m.Sql))
            .Where(s => s.Contains("ROUTINE LOAD", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(3, creates.Count);
        Assert.All(creates, s => Assert.NotNull(MigrationCatalog.RoutineLoadJob(s, "analytics")));
    }

    [Theory]
    [InlineData("Postgres/0003_add_index.sql", "postgres", "0003", "add_index")]
    [InlineData("StarRocks/0010_new_table.sql", "starrocks", "0010", "new_table")]
    public void File_names_give_target_version_and_name(string resource, string target, string version, string name)
    {
        var m = MigrationCatalog.Parse(resource, "SELECT 1");
        Assert.Equal((target, version, name), (m!.Target, m.Version, m.Name));
    }

    [Theory]
    [InlineData("Postgres/3_short.sql")]
    [InlineData("Other/0001_x.sql")]
    [InlineData("Postgres/0001_x.txt")]
    public void Other_resources_are_ignored(string resource) => Assert.Null(MigrationCatalog.Parse(resource, ""));

    [Fact]
    public void StarRocks_statements_are_split_outside_quotes_and_comments_are_dropped()
    {
        var schema = All.Single(m => m.Target == MigrationCatalog.StarRocks && m.Version == "0001").Sql;
        var statements = MigrationCatalog.Statements(schema);
        Assert.Equal(3, statements.Count(s => s.StartsWith("CREATE ROUTINE LOAD", StringComparison.Ordinal)));
        Assert.Contains(statements, s => s.Contains("\\\"$.project_id\\\",\\\"$.event\\\"", StringComparison.Ordinal));
        Assert.DoesNotContain(statements, s => s.Contains("--", StringComparison.Ordinal));
        Assert.Equal("USE analytics", statements[1]);
    }

    [Fact]
    public void Semicolons_inside_strings_do_not_split() =>
        Assert.Equal(["INSERT INTO t VALUES ('a;b', \"c;\\\"d\")", "SELECT 1"],
            MigrationCatalog.Statements("INSERT INTO t VALUES ('a;b', \"c;\\\"d\");\n-- a comment; with a semicolon\nSELECT 1;"));

    [Fact]
    public void Only_unapplied_migrations_of_the_target_are_pending() =>
        Assert.Equal(["0002", "0003", "0004"], MigrationCatalog.Pending(All, new HashSet<string> { "0001" }, MigrationCatalog.StarRocks).Select(m => m.Version));

    [Fact]
    public void Queries_over_a_resource_group_limit_queue_for_less_than_the_query_api_waits()
    {
        Assert.Contains("SET GLOBAL enable_query_queue_select = true", StarRocksSettings.Statements);
        Assert.Contains("SET GLOBAL enable_group_level_query_queue = true", StarRocksSettings.Statements);
        Assert.Contains($"SET GLOBAL query_queue_pending_timeout_second = {StarRocksSettings.QueuePendingTimeoutSeconds}", StarRocksSettings.Statements);
        Assert.InRange(StarRocksSettings.QueuePendingTimeoutSeconds, 1,
            AppSettings.Bind<ReapDeep.QueryApi.Infrastructure.QueryApiOptions>(AppSettings.Of("ReapDeep.QueryApi"), "QueryApi").StarRocksCommandTimeoutSeconds / 2);
    }

    [Fact]
    public void StarRocks_tables_take_replication_and_buckets_from_the_settings()
    {
        var settings = new StarRocksSchemaSettings(3, 16, true, true);
        var creates = All.Where(m => m.Target == MigrationCatalog.StarRocks).SelectMany(m => MigrationCatalog.Statements(m.Sql))
            .Where(s => s.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(6, creates.Count);
        Assert.All(creates, s =>
        {
            var configured = StarRocksSchema.Configure(s, settings);
            Assert.Contains("\"replication_num\" = \"3\"", configured);
            Assert.Contains("BUCKETS 16", configured);
            Assert.DoesNotContain("\"replication_num\" = \"1\"", configured);
            Assert.DoesNotContain("BUCKETS 8", configured);
        });
    }

    [Fact]
    public void Non_table_statements_are_left_unchanged()
    {
        var schema = All.Single(m => m.Target == MigrationCatalog.StarRocks && m.Version == "0001").Sql;
        var routine = MigrationCatalog.Statements(schema).First(s => s.StartsWith("CREATE ROUTINE LOAD", StringComparison.Ordinal));
        Assert.Equal(routine, StarRocksSchema.Configure(routine, new StarRocksSchemaSettings(3, 16, true, true)));
        Assert.Equal("USE analytics", StarRocksSchema.Configure("USE analytics", new StarRocksSchemaSettings(3, 16, true, true)));
    }

    [Fact]
    public void Settings_outside_the_range_are_refused()
    {
        static void Refused(string key, string value, string named)
        {
            var env = new Dictionary<string, string> { [key] = value };
            var ex = Assert.Throws<InvalidOperationException>(() => StarRocksSchemaSettings.From(env.GetValueOrDefault));
            Assert.Contains(named, ex.Message);
        }

        Refused("StarRocks:ReplicationNum", "0", "StarRocks__ReplicationNum");
        Refused("StarRocks:ReplicationNum", "6", "StarRocks__ReplicationNum");
        Refused("StarRocks:Buckets", "0", "StarRocks__Buckets");
        Refused("StarRocks:Buckets", "1025", "StarRocks__Buckets");
    }

    [Fact]
    public void Empty_starrocks_table_settings_mean_the_defaults()
    {
        var env = new Dictionary<string, string> { ["StarRocks:ReplicationNum"] = "", ["StarRocks:Buckets"] = " " };
        var settings = StarRocksSchemaSettings.From(env.GetValueOrDefault);
        Assert.Equal(StarRocksSchemaSettings.DefaultReplicationNum, settings.ReplicationNum);
        Assert.Equal(StarRocksSchemaSettings.DefaultBuckets, settings.Buckets);
    }

    [Fact]
    public void StarRocks_admin_switches_default_to_true_and_accept_false()
    {
        var defaults = StarRocksSchemaSettings.From(_ => null);
        Assert.True(defaults.ManageUsers);
        Assert.True(defaults.ManageSettings);

        var empty = new Dictionary<string, string> { ["StarRocks:ManageUsers"] = "", ["StarRocks:ManageSettings"] = " " };
        var emptySettings = StarRocksSchemaSettings.From(empty.GetValueOrDefault);
        Assert.True(emptySettings.ManageUsers);
        Assert.True(emptySettings.ManageSettings);

        var off = new Dictionary<string, string> { ["StarRocks:ManageUsers"] = "false", ["StarRocks:ManageSettings"] = "false" };
        var offSettings = StarRocksSchemaSettings.From(off.GetValueOrDefault);
        Assert.False(offSettings.ManageUsers);
        Assert.False(offSettings.ManageSettings);

        var badUsers = new Dictionary<string, string> { ["StarRocks:ManageUsers"] = "nope" };
        Assert.Contains("StarRocks__ManageUsers",
            Assert.Throws<InvalidOperationException>(() => StarRocksSchemaSettings.From(badUsers.GetValueOrDefault)).Message);
        var badSettings = new Dictionary<string, string> { ["StarRocks:ManageSettings"] = "nope" };
        Assert.Contains("StarRocks__ManageSettings",
            Assert.Throws<InvalidOperationException>(() => StarRocksSchemaSettings.From(badSettings.GetValueOrDefault)).Message);
    }

    [Fact]
    public void Permanent_authentication_errors_are_not_retried()
    {
        Assert.True(ConnectErrors.IsPermanent(new AuthenticationException("TLS certificate")));
        Assert.True(ConnectErrors.IsPermanent(new NpgsqlException("open failed", new AuthenticationException("TLS"))));
        Assert.True(ConnectErrors.IsPermanent(new PostgresException("no pg_hba.conf entry", "FATAL", "FATAL", "28000")));
        Assert.True(ConnectErrors.IsPermanent(new PostgresException("password authentication failed", "FATAL", "FATAL", "28P01")));
        Assert.False(ConnectErrors.IsPermanent(new NpgsqlException("connection refused")));
        Assert.False(ConnectErrors.IsPermanent(new PostgresException("relation does not exist", "ERROR", "ERROR", "42P01")));
    }

    [Fact]
    public void Users_are_created_only_when_their_password_is_set_and_passwords_are_escaped()
    {
        var env = new Dictionary<string, string> { ["STARROCKS_QUERY_PASSWORD"] = "it's" };
        var statements = StarRocksUsers.Statements(k => env.GetValueOrDefault(k)).ToList();
        Assert.All(statements, s => Assert.DoesNotContain("reapdeep_jobs", s));
        Assert.Contains("CREATE USER IF NOT EXISTS 'reapdeep_query'@'%' IDENTIFIED BY 'it''s'", statements);
    }
}
