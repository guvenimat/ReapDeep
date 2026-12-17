using System.Text.Json;

namespace ReapDeep.AiEval;

public sealed record EvalCase(string Id, string Question, JsonElement? Context, EvalExpectation Expected);
public sealed record EvalExpectation(
    string? Kind = null, List<string>? Events = null, string? Interval = null, EvalBreakdown? Breakdown = null,
    List<EvalFilter>? Filters = null, bool? Compare = null, string? Metric = null, int? DateRangeDays = null, int? HttpStatus = null);
public sealed record EvalBreakdown(string? Scope, string Property);
public sealed record EvalFilter(string? Scope, string Property, string Operator, JsonElement? Value);
public sealed record EvalFieldResult(string Field, bool Passed, string? Expected, string? Actual);
public sealed record EvalResult(string Id, bool Passed, List<EvalFieldResult> Fields);

public static class EvalDataset
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static IReadOnlyList<EvalCase> Load(string path) => Parse(File.ReadAllText(path));

    public static IReadOnlyList<EvalCase> Parse(string json) =>
        JsonSerializer.Deserialize<List<EvalCase>>(json, Options) ?? throw new InvalidOperationException("Eval dataset is empty");
}
