using System.Diagnostics;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Catalog;

public sealed class CatalogService(StarRocksClient starRocks)
{
    public const int MaxItemsPerRequest = 10_000;
    const int MaxUrlLength = 2048;

    public static bool IsSafeUrl(string url) =>
        url.Length == 0
        || (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal))
        || (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp));
    const int MaxAttributesLength = 8 * 1024;

    public static List<ValidItem> Validate(List<ItemBody>? items)
    {
        var list = items ?? [];
        Ensure.That(list.Count is > 0 and <= MaxItemsPerRequest, CatalogErrors.ItemsMustContainEntries(MaxItemsPerRequest));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return list.Select((i, n) =>
        {
            var id = Ensure.NotBlank(i.ItemId, $"items[{n}].item_id");
            Ensure.That(seen.Add(id), CatalogErrors.DuplicateItemId(id));
            var title = Ensure.NotBlank(i.Title, $"items[{n}].title", 500);
            var category = i.Category?.Trim() ?? "";
            Ensure.That(category.Length <= 100, CatalogErrors.CategoryTooLong(n));
            Ensure.That(i.Price is null || (i.Price >= 0 && i.Price < 10_000_000_000m), CatalogErrors.ItemsPriceMustBetween(n));
            var currency = (i.Currency?.Trim() is { Length: > 0 } c ? c : "TRY").ToUpperInvariant();
            Ensure.That(currency.Length <= 10, CatalogErrors.CurrencyTooLong(n));
            var url = i.Url?.Trim() ?? "";
            var image = i.ImageUrl?.Trim() ?? "";
            Ensure.That(url.Length <= MaxUrlLength && image.Length <= MaxUrlLength, CatalogErrors.UrlTooLong(n, MaxUrlLength));
            Ensure.That(IsSafeUrl(url) && IsSafeUrl(image), CatalogErrors.ItemsUrlsMustHttpAddressesPaths(n));
            var attributes = i.Attributes is { ValueKind: JsonValueKind.Object } a ? a.GetRawText() : "{}";
            Ensure.That(i.Attributes is null or { ValueKind: JsonValueKind.Object or JsonValueKind.Null }, CatalogErrors.ItemsAttributesMustObject(n));
            Ensure.That(attributes.Length <= MaxAttributesLength, CatalogErrors.ItemsAttributesTooLarge(n));
            return new ValidItem(id, title, category, i.Price is { } p ? Math.Round(p, 2) : null, currency, i.InStock ?? true, url, image, attributes);
        }).ToList();
    }

    public async Task<RecommendationPerformanceResponse> PerformanceAsync(ProjectContext project, int? days, CancellationToken ct)
    {
        var window = days ?? 30;
        Ensure.That(RecommendationSql.PerformanceDays.Contains(window), CatalogErrors.PerformanceDaysNotAllowed(string.Join(" | ", RecommendationSql.PerformanceDays)));
        var sw = Stopwatch.StartNew();
        var rows = await starRocks.QueryAsync(RecommendationSql.Performance(project.ProjectId, DateTime.UtcNow, window), r =>
        {
            var (shown, clicks, purchases) = (Convert.ToInt64(r.GetValue(2)), Convert.ToInt64(r.GetValue(3)), Convert.ToInt64(r.GetValue(4)));
            return new RecommendationPerformance(r.GetString(0), r.GetString(1), shown, clicks, purchases,
                shown == 0 ? null : Math.Round((double)clicks / shown, 4), clicks == 0 ? null : Math.Round((double)purchases / clicks, 4));
        }, ct);
        return new RecommendationPerformanceResponse(window, RecommendationSql.AttributionDays, rows, sw.Elapsed.TotalMilliseconds);
    }

    public async Task<HitRateResponse> HitRateAsync(ProjectContext project, int k, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        var row = (await starRocks.QueryAsync(RecommendationSql.HitRate(project.ProjectId, now, k), r => (
            Cases: Convert.ToInt64(r.GetValue(0)),
            Similar: r.IsDBNull(1) ? 0 : Convert.ToInt64(r.GetValue(1)),
            Covered: r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)),
            Popular: r.IsDBNull(3) ? 0 : Convert.ToInt64(r.GetValue(3)),
            Weighted: r.IsDBNull(4) ? 0 : Convert.ToInt64(r.GetValue(4)),
            Session: r.IsDBNull(5) ? 0 : Convert.ToInt64(r.GetValue(5))), ct)).Single();
        double Rate(long hits) => row.Cases == 0 ? 0 : Math.Round((double)hits / row.Cases, 4);
        var testFrom = now - RecommendationSql.EvaluationWindow;
        return new HitRateResponse(k, row.Cases, row.Covered, row.Similar, Rate(row.Similar), row.Popular, Rate(row.Popular),
            row.Weighted, Rate(row.Weighted), row.Session, Rate(row.Session),
            (testFrom - RecommendationSql.CoViewedWindow).ToString("o"), testFrom.ToString("o"), now.ToString("o"), sw.Elapsed.TotalMilliseconds);
    }
}
