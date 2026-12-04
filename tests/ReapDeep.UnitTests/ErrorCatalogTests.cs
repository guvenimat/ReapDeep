using System.Reflection;
using System.Text.RegularExpressions;
using ReapDeep.Analytics;

namespace ReapDeep.UnitTests;

public partial class ErrorCatalogTests
{
    static readonly Assembly[] Assemblies =
    [
        typeof(ApiError).Assembly,
        typeof(ReapDeep.QueryApi.Infrastructure.ApiErrors).Assembly,
        typeof(ReapDeep.Recommender.Infrastructure.RecommenderErrors).Assembly,
        typeof(ReapDeep.Ingestion.Capture.IngestionErrors).Assembly,
    ];

    static IEnumerable<Type> Catalogs() =>
        Assemblies.SelectMany(a => a.GetTypes()).Where(t => t is { IsAbstract: true, IsSealed: true } && t.Name.EndsWith("Errors", StringComparison.Ordinal));

    static object? Sample(Type type) =>
        type == typeof(int) ? 3 : type == typeof(long) ? 4L : type == typeof(double) ? 0.5 : type == typeof(string) ? "x" :
        type != typeof(object) && type.IsAssignableFrom(typeof(string[])) ? new[] { "a", "b" } : "x";

    static IEnumerable<(string Where, ApiError Error)> AllErrors()
    {
        foreach (var catalog in Catalogs())
        {
            foreach (var field in catalog.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(ApiError)))
                yield return ($"{catalog.Name}.{field.Name}", (ApiError)field.GetValue(null)!);
            foreach (var method in catalog.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType == typeof(ApiError)))
                yield return ($"{catalog.Name}.{method.Name}", (ApiError)method.Invoke(null, [.. method.GetParameters().Select(p => Sample(p.ParameterType))])!);
        }
    }

    [Fact]
    public void Every_catalog_error_has_a_dotted_snake_case_code_and_a_complete_message()
    {
        var errors = AllErrors().ToList();
        Assert.True(errors.Count > 250, $"only {errors.Count} errors found");
        Assert.All(errors, e =>
        {
            Assert.Matches(CodePattern(), e.Error.Code);
            Assert.False(string.IsNullOrWhiteSpace(e.Error.Message), e.Where);
            Assert.DoesNotContain("{", e.Error.Message.Replace("{x}", ""));
        });
    }

    [Fact]
    public void The_generic_validators_name_the_field()
    {
        var error = Assert.Throws<ValidationException>(() => Ensure.NotBlank(" ", "name", 100)).Error;
        Assert.Equal(new ApiError("validation.required", "name is required (at most 100 characters)", "name"), error);
        Assert.Equal("validation.out_of_range", Assert.Throws<ValidationException>(() => Ensure.InRange(0, 1, 5, "limit")).Error.Code);
        Assert.Equal(("validation.not_allowed", "kind: a | b"), (Assert.Throws<ValidationException>(() => Ensure.OneOf("c", "kind", "a", "b")).Error is var e ? (e.Code, e.Message) : default));
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*$")]
    private static partial Regex CodePattern();
}
