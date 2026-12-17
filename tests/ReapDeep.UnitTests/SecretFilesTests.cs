using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Configuration;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.UnitTests;

public class SecretFilesTests
{
    static readonly Type SecretFilesType = typeof(SecretFileConfiguration).Assembly.GetType("ReapDeep.ServiceDefaults.SecretFiles", throwOnError: true)!;

    static Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string?> environment, Func<string, string> readFile)
    {
        try
        {
            return (Dictionary<string, string>)SecretFilesType.GetMethod("Resolve")!.Invoke(null, [environment, readFile])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    static Func<string, string?> Lookup(IReadOnlyDictionary<string, string?> environment, Func<string, string> readFile) =>
        (Func<string, string?>)SecretFilesType.GetMethod("Lookup")!.Invoke(null, [environment, readFile])!;

    static Dictionary<string, string?> Env(params (string Key, string? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

    static Func<string, string> Files(params (string Path, string Content)[] files)
    {
        var map = files.ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        return path => map.TryGetValue(path, out var content) ? content : throw new FileNotFoundException(path);
    }

    [Fact]
    public void A_file_setting_supplies_the_value_under_the_name_without_the_suffix()
    {
        var resolved = Resolve(
            Env(("ConnectionStrings__Postgres_FILE", "/run/secrets/pg")),
            Files(("/run/secrets/pg", "Host=db;Password=x\r\n")));

        Assert.Equal("Host=db;Password=x", resolved["ConnectionStrings__Postgres"]);
    }

    [Fact]
    public void Setting_both_the_value_and_the_file_stops_startup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Resolve(
            Env(("ConnectionStrings__Postgres", "Host=db"), ("ConnectionStrings__Postgres_FILE", "/run/secrets/pg")),
            _ => "from-file"));

        Assert.Equal("ConnectionStrings__Postgres and ConnectionStrings__Postgres_FILE are both set; set only one", ex.Message);
    }

    [Fact]
    public void A_missing_or_empty_file_stops_startup_without_showing_content()
    {
        var missing = Assert.Throws<InvalidOperationException>(() => Resolve(
            Env(("ConnectionStrings__Postgres_FILE", "/run/secrets/missing")),
            _ => throw new FileNotFoundException()));
        Assert.Contains("ConnectionStrings__Postgres_FILE: cannot read /run/secrets/missing", missing.Message);

        var empty = Assert.Throws<InvalidOperationException>(() => Resolve(
            Env(("ConnectionStrings__Postgres_FILE", "/run/secrets/empty")),
            Files(("/run/secrets/empty", "\n"))));
        Assert.Equal("ConnectionStrings__Postgres_FILE: /run/secrets/empty is empty", empty.Message);
    }

    [Fact]
    public void Only_names_ending_with_FILE_are_read()
    {
        var reads = 0;
        var resolved = Resolve(
            Env(("Kafka__StarRocksSslCaFile", "ca"), ("Redis__CaFile", "/x")),
            _ => { reads++; return "value"; });

        Assert.Empty(resolved);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void The_configuration_source_maps_double_underscores_to_sections()
    {
        var configuration = new ConfigurationBuilder()
            .AddSecretFiles(
                Env(("ConnectionStrings__Postgres_FILE", "/run/secrets/pg"), ("Ai__Providers__deepseek__ApiKey_FILE", "/run/secrets/ai")),
                Files(("/run/secrets/pg", "Host=db;Database=reapdeep\n"), ("/run/secrets/ai", "sk-test")))
            .Build();

        Assert.Equal("Host=db;Database=reapdeep", configuration.GetConnectionString("Postgres"));
        Assert.Equal("sk-test", configuration["Ai:Providers:deepseek:ApiKey"]);
    }

    [Fact]
    public void Migration_lookup_prefers_the_file_value_and_falls_back_to_the_environment()
    {
        var lookup = Lookup(
            Env(("STARROCKS_QUERY_PASSWORD_FILE", "/run/secrets/sr"), ("STARROCKS_JOBS_PASSWORD", "from-env")),
            Files(("/run/secrets/sr", "from-file")));

        Assert.Equal("from-file", lookup("STARROCKS_QUERY_PASSWORD"));
        Assert.Equal("from-env", lookup("STARROCKS_JOBS_PASSWORD"));
        Assert.Null(lookup("MISSING"));
    }
}
