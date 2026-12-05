using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Currency;

public static class CurrencyEndpoints
{
    public static void MapCurrency(this RouteGroupBuilder api)
    {
        api.MapGet("/project/currency", Get);
        api.MapPut("/project/currency", Put).RequireManager();
    }

    static async Task<IResult> Get(ProjectContext project, CurrencyRepository currencies, CancellationToken ct) =>
        ApiResults.Ok(await currencies.GetAsync(project.ProjectId, ct), AppJsonContext.Default.CurrencySettings);

    static async Task<IResult> Put(CurrencySettings req, ProjectContext project, CurrencyRepository currencies, CancellationToken ct)
    {
        var normalized = CurrencyRules.Normalize(req);
        await currencies.SaveAsync(project.ProjectId, normalized, ct);
        return ApiResults.Ok(await currencies.GetAsync(project.ProjectId, ct), AppJsonContext.Default.CurrencySettings);
    }
}
