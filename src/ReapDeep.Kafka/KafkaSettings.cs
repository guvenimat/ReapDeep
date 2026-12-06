using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ReapDeep.Kafka;

public sealed partial record KafkaSettings(
    string BootstrapServers,
    string SecurityProtocol,
    string? SaslMechanism,
    string? SaslUsername,
    string? SaslPassword,
    string? SslCaLocation,
    string TopicPrefix,
    string StarRocksBrokerList,
    string? StarRocksSslCaFile,
    int? ConsumerQueuedMaxMessagesKbytes = null,
    int? ConsumerFetchMaxBytes = null)
{
    public const string Plaintext = "plaintext";
    public const string Ssl = "ssl";
    public const string SaslPlaintext = "sasl_plaintext";
    public const string SaslSsl = "sasl_ssl";
    public static readonly string[] Protocols = [Plaintext, Ssl, SaslPlaintext, SaslSsl];
    public static readonly string[] Mechanisms = ["PLAIN", "SCRAM-SHA-256", "SCRAM-SHA-512"];
    public const int MaxTopicPrefixLength = 100;

    public const string EventsTopic = "events";
    public const string PersonUpdatesTopic = "person_updates";
    public const string PersonDistinctIdUpdatesTopic = "person_distinct_id_updates";
    public const string DeadLetterTopic = "events_dead_letter";

    public bool UsesSasl => SecurityProtocol is SaslPlaintext or SaslSsl;
    public bool UsesTls => SecurityProtocol is Ssl or SaslSsl;

    public static KafkaSettings From(Func<string, string?> get) =>
        TryFrom(get) ?? throw new InvalidOperationException("Kafka:BootstrapServers is not set");

    public static KafkaSettings? TryFrom(Func<string, string?> get)
    {
        string? Value(string key) => get($"Kafka:{key}") is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var servers = Value("BootstrapServers");
        if (servers is null) return null;
        var protocol = (Value("SecurityProtocol") ?? Plaintext).ToLowerInvariant();
        if (!Protocols.Contains(protocol))
            throw new InvalidOperationException($"Kafka:SecurityProtocol must be one of {string.Join(", ", Protocols)}");
        var sasl = protocol is SaslPlaintext or SaslSsl;
        var tls = protocol is Ssl or SaslSsl;

        var mechanism = Value("SaslMechanism")?.ToUpperInvariant();
        var username = Value("SaslUsername");
        var password = get("Kafka:SaslPassword") is { Length: > 0 } p ? p : null;
        if (sasl)
        {
            mechanism ??= "PLAIN";
            if (!Mechanisms.Contains(mechanism))
                throw new InvalidOperationException($"Kafka:SaslMechanism must be one of {string.Join(", ", Mechanisms)}");
            if (username is null || password is null)
                throw new InvalidOperationException($"Kafka:SaslUsername and Kafka:SaslPassword are required with Kafka:SecurityProtocol {protocol}");
        }
        else if (mechanism is not null || username is not null || password is not null)
        {
            throw new InvalidOperationException("Kafka:SaslMechanism, Kafka:SaslUsername and Kafka:SaslPassword need Kafka:SecurityProtocol sasl_plaintext or sasl_ssl");
        }

        var ca = Value("SslCaLocation");
        var starRocksCa = Value("StarRocksSslCaFile");
        if (!tls && (ca is not null || starRocksCa is not null))
            throw new InvalidOperationException("Kafka:SslCaLocation and Kafka:StarRocksSslCaFile need Kafka:SecurityProtocol ssl or sasl_ssl");
        if (starRocksCa is not null && !FileNamePattern().IsMatch(starRocksCa))
            throw new InvalidOperationException("Kafka:StarRocksSslCaFile is the name of a file registered with CREATE FILE (letters, digits, '.', '_' and '-')");

        var prefix = Value("TopicPrefix") ?? "";
        if (prefix.Length > MaxTopicPrefixLength || !TopicPattern().IsMatch(prefix))
            throw new InvalidOperationException($"Kafka:TopicPrefix may contain letters, digits, '.', '_' and '-', at most {MaxTopicPrefixLength} characters");

        var queued = OptionalInt(Value("ConsumerQueuedMaxMessagesKbytes"), "Kafka:ConsumerQueuedMaxMessagesKbytes");
        var fetch = OptionalInt(Value("ConsumerFetchMaxBytes"), "Kafka:ConsumerFetchMaxBytes");
        return new KafkaSettings(servers, protocol, sasl ? mechanism : null, sasl ? username : null, sasl ? password : null, ca, prefix,
            Value("StarRocksBrokerList") ?? servers, starRocksCa, queued, fetch);
    }

    public string Topic(string name) => TopicPrefix + name;

    public string ConsumerGroup(string name) => TopicPrefix + name;

    public IEnumerable<KeyValuePair<string, string>> ClientProperties()
    {
        yield return new("bootstrap.servers", BootstrapServers);
        yield return new("security.protocol", SecurityProtocol);
        if (UsesSasl)
        {
            yield return new("sasl.mechanism", SaslMechanism!);
            yield return new("sasl.username", SaslUsername!);
            yield return new("sasl.password", SaslPassword!);
        }
        if (SslCaLocation is not null) yield return new("ssl.ca.location", SslCaLocation);
    }

    public IEnumerable<KeyValuePair<string, string>> ConsumerProperties()
    {
        if (ConsumerQueuedMaxMessagesKbytes is { } queued) yield return new("queued.max.messages.kbytes", queued.ToString(CultureInfo.InvariantCulture));
        if (ConsumerFetchMaxBytes is { } fetch) yield return new("fetch.max.bytes", fetch.ToString(CultureInfo.InvariantCulture));
    }

    static int? OptionalInt(string? value, string name)
    {
        if (value is null) return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{name} must be a positive integer");
        return parsed;
    }

    public IEnumerable<KeyValuePair<string, string>> RoutineLoadProperties(string job)
    {
        yield return new("kafka_broker_list", StarRocksBrokerList);
        yield return new("property.security.protocol", SecurityProtocol);
        if (UsesSasl)
        {
            yield return new("property.sasl.mechanism", SaslMechanism!);
            yield return new("property.sasl.username", SaslUsername!);
            yield return new("property.sasl.password", SaslPassword!);
        }
        if (StarRocksSslCaFile is not null) yield return new("property.ssl.ca.location", $"FILE:{StarRocksSslCaFile}");
        if (TopicPrefix.Length > 0) yield return new("property.group.id", ConsumerGroup($"starrocks-{job}"));
    }

    public string RoutineLoadHash(string job) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("\n", RoutineLoadProperties(job).Select(p => $"{p.Key}={p.Value}")))));

    public override string ToString() =>
        $"{SecurityProtocol}://{BootstrapServers}" + (UsesSasl ? $" as {SaslUsername} ({SaslMechanism})" : "") +
        (TopicPrefix.Length > 0 ? $", topics '{TopicPrefix}*'" : "");

    [GeneratedRegex("^[A-Za-z0-9._-]*$")]
    private static partial Regex TopicPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex FileNamePattern();
}
