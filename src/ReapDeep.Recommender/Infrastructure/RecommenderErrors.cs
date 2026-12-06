using ReapDeep.Analytics;

namespace ReapDeep.Recommender.Infrastructure;

public static class RecommenderErrors
{
    public static readonly ApiError StartingUpTryAgainShortly = new("recommender.starting_up_try_again_shortly", "Starting up, try again shortly");

    public static readonly ApiError ServerKeysMustStayServerRequest = new("recommender.server_keys_must_stay_server_request", "Server keys must stay on the server; this request came from a browser");

    public static readonly ApiError ServerKeyRequiredAuthorizationBearerSk = new("recommender.server_key_required_authorization_bearer_sk", "A server key is required: Authorization: Bearer sk_...");

    public static readonly ApiError InvalidApiKey = new("recommender.invalid_api_key", "Invalid api_key");

    public static ApiError IdentityRequired(object? maxIdentityLength) =>
        new("recommender.identity_required", $"identity is required (at most {maxIdentityLength} characters)");

    public static ApiError InvalidProperties(object? maxPropertiesLength, object? maxProperties) =>
        new("recommender.invalid_properties", $"properties must be a JSON object of at most {maxPropertiesLength} characters with at most {maxProperties} string, number or boolean values; other values are ignored");

    public static ApiError UnknownModel(object? value) =>
        new("recommender.unknown_model", $"model: {value}");

    public static ApiError ItemIdRequired(object? m) =>
        new("recommender.item_id_required", $"item_id is required for {m}");

    public static readonly ApiError IdTooLong = new("recommender.id_too_long", "item_id, category and distinct_id can be at most 200 characters");

    public static ApiError MaxPerCategoryOutOfRange(object? maxLimit) =>
        new("recommender.max_per_category_out_of_range", $"max_per_category must be between 1 and {maxLimit}");

    public static ApiError UnknownFallback(object? popular, object? content) =>
        new("recommender.unknown_fallback", $"fallback: {popular} | {content}");

    public static readonly ApiError DistinctIdExpiresSignatureRequired = new("recommender.distinct_id_expires_signature_required", "distinct_id, expires and signature are required for for_you");

    public static readonly ApiError PersonalizedRecommendationsEnabledProject = new("recommender.personalized_recommendations_enabled_project", "Personalized recommendations are not enabled for this project");

    public static readonly ApiError InvalidSignature = new("recommender.invalid_signature", "Invalid signature");

    public static readonly ApiError SignatureExpired = new("recommender.signature_expired", "Signature expired");

    public static ApiError ExpiresTooFar(object? totalMinutes) =>
        new("recommender.expires_too_far", $"expires can be at most {totalMinutes:0} minutes ahead");

    public static readonly ApiError WrongRegion = new("recommender.wrong_region",
        "This project's data is in another region; use the recommender_url in this response");
}
