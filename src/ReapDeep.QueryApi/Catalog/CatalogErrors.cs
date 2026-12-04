using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Catalog;

public static class CatalogErrors
{
    public static readonly ApiError ItemNotFound = new("item.not_found", "Item not found");

    public static ApiError ItemsMustContainEntries(object? maxItemsPerRequest) =>
        new("catalog.items_must_contain_entries", $"items must contain 1-{maxItemsPerRequest} entries");

    public static ApiError DuplicateItemId(object? id) =>
        new("catalog.duplicate_item_id", $"Duplicate item_id: '{id}'");

    public static ApiError CategoryTooLong(object? n) =>
        new("catalog.category_too_long", $"items[{n}].category can be at most 100 characters");

    public static ApiError ItemsPriceMustBetween(object? n) =>
        new("catalog.items_price_must_between", $"items[{n}].price must be between 0 and 9,999,999,999.99");

    public static ApiError CurrencyTooLong(object? n) =>
        new("catalog.currency_too_long", $"items[{n}].currency can be at most 10 characters");

    public static ApiError UrlTooLong(object? n, object? maxUrlLength) =>
        new("catalog.url_too_long", $"items[{n}] urls can be at most {maxUrlLength} characters");

    public static ApiError ItemsUrlsMustHttpAddressesPaths(object? n) =>
        new("catalog.items_urls_must_http_addresses_paths", $"items[{n}] urls must be http(s) addresses or paths starting with '/'");

    public static ApiError ItemsAttributesMustObject(object? n) =>
        new("catalog.items_attributes_must_object", $"items[{n}].attributes must be an object");

    public static ApiError ItemsAttributesTooLarge(object? n) =>
        new("catalog.items_attributes_too_large", $"items[{n}].attributes is too large");

    public static ApiError PerformanceDaysNotAllowed(object? value) =>
        new("catalog.performance_days_not_allowed", $"days: {value}");
}
