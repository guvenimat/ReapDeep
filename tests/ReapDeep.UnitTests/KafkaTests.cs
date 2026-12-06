using ReapDeep.Kafka;
using ReapDeep.Migrations;

namespace ReapDeep.UnitTests;

public class KafkaTests
{
    static KafkaSettings? Try(params (string Key, string Value)[] pairs)
    {
        var values = pairs.ToDictionary(p => $"Kafka:{p.Key}", p => p.Value);
        return KafkaSettings.TryFrom(k => values.GetValueOrDefault(k));
    }

    static KafkaSettings Of(params (string Key, string Value)[] pairs) => Try([("BootstrapServers", "kafka:29092"), .. pairs])!;

    static KafkaSettings Sasl(string password = "s3cret", string prefix = "") => Of(("SecurityProtocol", "SASL_SSL"), ("SaslMechanism", "scram-sha-512"),
        ("SaslUsername", "reapdeep"), ("SaslPassword", password), ("TopicPrefix", prefix));

    static string Message(Action act) => Assert.Throws<InvalidOperationException>(act).Message;

    static readonly string EventsLoad = MigrationCatalog.Load(typeof(MigrationCatalog).Assembly)
        .Where(m => m.Target == MigrationCatalog.StarRocks)
        .SelectMany(m => MigrationCatalog.Statements(m.Sql))
        .Single(s => MigrationCatalog.RoutineLoadJob(s, "analytics")?.Name == "events_from_kafka");

    [Fact]
    public void Plaintext_is_the_default_and_bootstrap_servers_are_required()
    {
        var s = Of();
        Assert.Equal(KafkaSettings.Plaintext, s.SecurityProtocol);
        Assert.Equal("kafka:29092", s.StarRocksBrokerList);
        Assert.Equal("", s.TopicPrefix);
        Assert.Null(Try());
        Assert.Null(Try(("BootstrapServers", "  ")));
        Assert.Contains("Kafka:BootstrapServers", Message(() => KafkaSettings.From(_ => null)));
        Assert.Equal(new KeyValuePair<string, string>[] { new("bootstrap.servers", "kafka:29092"), new("security.protocol", "plaintext") }, s.ClientProperties());
    }

    [Fact]
    public void Sasl_needs_a_known_mechanism_and_credentials()
    {
        var s = Sasl();
        Assert.Equal(KafkaSettings.SaslSsl, s.SecurityProtocol);
        Assert.Equal("SCRAM-SHA-512", s.SaslMechanism);
        Assert.Equal("PLAIN", Of(("SecurityProtocol", "sasl_plaintext"), ("SaslUsername", "u"), ("SaslPassword", "p")).SaslMechanism);
        Assert.Contains("SaslUsername", Message(() => Of(("SecurityProtocol", "sasl_plaintext"), ("SaslPassword", "p"))));
        Assert.Contains("SaslPassword", Message(() => Of(("SecurityProtocol", "sasl_plaintext"), ("SaslUsername", "u"))));
        Assert.Contains("SaslMechanism must be one of", Message(() => Of(("SecurityProtocol", "sasl_ssl"), ("SaslMechanism", "GSSAPI"), ("SaslUsername", "u"), ("SaslPassword", "p"))));
        Assert.Contains("SecurityProtocol must be one of", Message(() => Of(("SecurityProtocol", "tls"))));
        Assert.Contains("need Kafka:SecurityProtocol sasl", Message(() => Of(("SaslUsername", "u"))));
        Assert.Contains("need Kafka:SecurityProtocol ssl", Message(() => Of(("SslCaLocation", "/ca.pem"))));
        Assert.Equal("/ca.pem", Of(("SecurityProtocol", "ssl"), ("SslCaLocation", "/ca.pem")).SslCaLocation);
    }

    [Fact]
    public void Client_properties_carry_the_credentials_but_the_text_form_hides_them()
    {
        var s = Sasl("pa ss\"word");
        var props = s.ClientProperties().ToDictionary();
        Assert.Equal("sasl_ssl", props["security.protocol"]);
        Assert.Equal("SCRAM-SHA-512", props["sasl.mechanism"]);
        Assert.Equal("reapdeep", props["sasl.username"]);
        Assert.Equal("pa ss\"word", props["sasl.password"]);
        Assert.DoesNotContain("pa ss", s.ToString());
        Assert.Contains("reapdeep", s.ToString());
    }

    [Theory]
    [InlineData("reapdeep.", true)]
    [InlineData("team-a_prod.", true)]
    [InlineData("bad prefix", false)]
    [InlineData("a/b", false)]
    public void Topic_prefixes_use_kafka_topic_characters(string prefix, bool valid)
    {
        if (valid) Assert.Equal(prefix + "events", Of(("TopicPrefix", prefix)).Topic(KafkaSettings.EventsTopic));
        else Assert.Contains("TopicPrefix", Message(() => Of(("TopicPrefix", prefix))));
        Assert.Contains("TopicPrefix", Message(() => Of(("TopicPrefix", new string('a', KafkaSettings.MaxTopicPrefixLength + 1)))));
    }

    [Fact]
    public void Required_topics_follow_the_prefix_and_the_dead_letter_topic_keeps_thirty_days()
    {
        var topics = KafkaTopics.Required(Of(("TopicPrefix", "rd.")), 12);
        Assert.Equal(["rd.events", "rd.person_updates", "rd.person_distinct_id_updates", "rd.events_dead_letter"], topics.Select(t => t.Name));
        Assert.Equal([12, 12, 12, 1], topics.Select(t => t.Partitions));
        Assert.Equal(KafkaTopics.DeadLetterRetentionMs, topics[3].Config["retention.ms"]);
        Assert.Equal(["rd.person_updates", "rd.events_dead_letter"], KafkaTopics.Missing(topics, ["rd.events", "rd.person_distinct_id_updates", "events"]).Select(t => t.Name));
    }

    [Fact]
    public void Routine_loads_get_the_brokers_topic_and_credentials_from_the_settings()
    {
        var sql = RoutineLoads.Configure(EventsLoad, Sasl("p\"w\\d", "rd.") with { StarRocksBrokerList = "b1:9092,b2:9092" }, "events_from_kafka");
        Assert.DoesNotContain("kafka:29092", sql);
        Assert.Contains("\"kafka_broker_list\" = \"b1:9092,b2:9092\"", sql);
        Assert.Contains("\"kafka_topic\" = \"rd.events\"", sql);
        Assert.Contains("\"property.security.protocol\" = \"sasl_ssl\"", sql);
        Assert.Contains("\"property.sasl.mechanism\" = \"SCRAM-SHA-512\"", sql);
        Assert.Contains("\"property.sasl.password\" = \"p\\\"w\\\\d\"", sql);
        Assert.Contains("\"property.group.id\" = \"rd.starrocks-events_from_kafka\"", sql);
        Assert.Contains("\"property.kafka_default_offsets\" = \"OFFSET_BEGINNING\"", sql);
        Assert.StartsWith(EventsLoad[..EventsLoad.IndexOf("FROM KAFKA", StringComparison.Ordinal)], sql);
        Assert.EndsWith(")", sql);
    }

    [Fact]
    public void Plaintext_routine_loads_keep_their_topic_and_need_no_group_id()
    {
        var sql = RoutineLoads.Configure(EventsLoad, Of(), "events_from_kafka");
        Assert.Contains("\"kafka_broker_list\" = \"kafka:29092\"", sql);
        Assert.Contains("\"kafka_topic\" = \"events\"", sql);
        Assert.Contains("\"property.security.protocol\" = \"plaintext\"", sql);
        Assert.DoesNotContain("sasl", sql);
        Assert.DoesNotContain("group.id", sql);
        Assert.Contains("ALTER ROUTINE LOAD FOR analytics.`events_from_kafka` FROM KAFKA", RoutineLoads.Alter("events_from_kafka", Of()));
        Assert.DoesNotContain("kafka_topic", RoutineLoads.Alter("events_from_kafka", Of()));
    }

    [Fact]
    public void The_settings_hash_changes_with_any_connection_setting_including_the_password()
    {
        const string job = "events_from_kafka";
        Assert.NotEqual(Sasl("a").RoutineLoadHash(job), Sasl("b").RoutineLoadHash(job));
        Assert.NotEqual(Of().RoutineLoadHash(job), Of(("StarRocksBrokerList", "other:9092")).RoutineLoadHash(job));
        Assert.Equal(Of().RoutineLoadHash(job), Of().RoutineLoadHash(job));
        var prefixed = Of(("TopicPrefix", "rd."));
        Assert.NotEqual(prefixed.RoutineLoadHash(job), prefixed.RoutineLoadHash("persons_from_kafka"));
    }

    static RoutineLoadState State(string state = "RUNNING", string topic = "events", string brokers = "kafka:29092", params (string, string)[] custom) =>
        new(state, topic, brokers, custom.ToDictionary(c => c.Item1, c => c.Item2));

    [Fact]
    public void A_missing_job_is_created_and_a_stopped_one_only_on_request()
    {
        const string job = "events_from_kafka";
        Assert.Equal(RoutineLoads.SyncAction.Create, RoutineLoads.Plan(job, null, null, null, Of(), recreate: false));
        Assert.Contains("Kafka__RecreateRoutineLoads", Message(() => RoutineLoads.Plan(job, null, State("STOPPED"), null, Of(), recreate: false)));
        Assert.Equal(RoutineLoads.SyncAction.Create, RoutineLoads.Plan(job, null, State("STOPPED"), "old", Of(), recreate: true));
    }

    [Fact]
    public void An_existing_job_is_recorded_once_then_altered_only_when_its_settings_change()
    {
        const string job = "events_from_kafka";
        var local = Of();
        Assert.Equal(RoutineLoads.SyncAction.Record, RoutineLoads.Plan(job, State(), null, null, local, false));
        Assert.Equal(RoutineLoads.SyncAction.None, RoutineLoads.Plan(job, State(), null, local.RoutineLoadHash(job), local, false));
        Assert.Equal(RoutineLoads.SyncAction.Alter, RoutineLoads.Plan(job, State(), null, null, Of(("StarRocksBrokerList", "b:1")), false));
        Assert.Equal(RoutineLoads.SyncAction.Alter, RoutineLoads.Plan(job, State(), null, null, Sasl(), false));
        Assert.Equal(RoutineLoads.SyncAction.Alter, RoutineLoads.Plan(job, State("PAUSED"), null, Sasl("old").RoutineLoadHash(job), Sasl("new"), false));
        Assert.Equal(RoutineLoads.SyncAction.Alter, RoutineLoads.Plan(job, State(custom: ("security.protocol", "SASL_SSL")), null, null, local, false));
    }

    [Fact]
    public void A_job_on_another_topic_is_never_altered()
    {
        var error = Message(() => RoutineLoads.Plan("events_from_kafka", State(), null, null, Of(("TopicPrefix", "rd.")), false));
        Assert.Contains("cannot change its topic", error);
        Assert.Contains("STOP ROUTINE LOAD FOR analytics.events_from_kafka", error);
    }

    [Fact]
    public void Job_state_is_read_from_the_routine_load_json()
    {
        var s = RoutineLoads.Parse("RUNNING", """{"topic":"events","currentKafkaPartitions":"0,1","brokerList":"kafka:29092"}""",
            """{"kafka_default_offsets":"OFFSET_BEGINNING","security.protocol":"SASL_SSL","sasl.password":"******"}""");
        Assert.Equal(("RUNNING", "events", "kafka:29092"), (s.State, s.Topic, s.BrokerList));
        Assert.Equal("SASL_SSL", s.Custom["security.protocol"]);
        Assert.Empty(RoutineLoads.Parse("PAUSED", "{}", "").Custom);
    }

    [Fact]
    public void Consumer_buffers_are_optional_and_positive()
    {
        var configured = Of(("ConsumerQueuedMaxMessagesKbytes", "2048"), ("ConsumerFetchMaxBytes", "2097152"));
        Assert.Equal(new KeyValuePair<string, string>[]
        {
            new("queued.max.messages.kbytes", "2048"),
            new("fetch.max.bytes", "2097152"),
        }, configured.ConsumerProperties());
        Assert.Empty(Of().ConsumerProperties());
        Assert.Contains("positive integer", Message(() => Of(("ConsumerQueuedMaxMessagesKbytes", "0"))));
        Assert.Contains("positive integer", Message(() => Of(("ConsumerFetchMaxBytes", "x"))));
    }

    [Fact]
    public void Setup_options_default_to_creating_six_partition_topics_with_the_broker_replication()
    {
        var o = KafkaSetupOptions.From(_ => null);
        Assert.Equal(new KafkaSetupOptions(true, 6, -1, false), o);
        var values = new Dictionary<string, string> { ["Kafka:CreateTopics"] = "false", ["Kafka:Partitions"] = "3", ["Kafka:ReplicationFactor"] = "3", ["Kafka:RecreateRoutineLoads"] = "true" };
        Assert.Equal(new KafkaSetupOptions(false, 3, 3, true), KafkaSetupOptions.From(k => values.GetValueOrDefault(k)));
        Assert.Equal(6, KafkaSetupOptions.From(k => k == "Kafka:Partitions" ? "0" : null).Partitions);
    }
}
