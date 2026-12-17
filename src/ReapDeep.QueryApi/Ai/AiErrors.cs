using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Ai;

public static class AiErrors
{
    public static ApiError UnknownFeatures(object? value, object? value2) =>
        new("ai.unknown_features", $"Unknown AI features: {value} ({value2})");

    public static readonly ApiError NotSignedIn = new("auth.not_signed_in", "Not signed in");

    public static readonly ApiError PlatformOnly = new("ai.platform_only", "Only the platform team can see customers");

    public static readonly ApiError PlatformReadOnly = new("ai.platform_read_only", "Platform viewers can look but not change customers' settings");

    public static readonly ApiError ProjectNotFound = new("project.not_found", "Project not found");

    public static readonly ApiError OrganizationNotFound = new("organization.not_found", "Organization not found");

    public static readonly ApiError QueryMustAnalysisRequestObject = new("ai.query_must_analysis_request_object", "query must be the analysis request object");

    public static readonly ApiError EMailDeliveryNeedsSmtpServer = new("ai.e_mail_delivery_needs_smtp_server", "E-mail delivery needs an SMTP server (Alerts__Smtp__Host); leave email_to empty to keep notes in the app");

    public static readonly ApiError QueryEmpty = new("ai.query_empty", "query is empty");

    public static ApiError InvalidQuery(object? message) =>
        new("ai.invalid_query", $"query is not a valid request: {message}");

    public static ApiError InvalidContext(object? message) =>
        new("ai.invalid_context", $"context is not a valid previous query: {message}");

    public static readonly ApiError ContextTooLarge =
        new("ai.context_too_large", "context.query is too large (at most 8192 bytes)");

    public static readonly ApiError ExperimentNotFound = new("experiment.not_found", "Experiment not found");

    public static readonly ApiError StartExperimentBeforeAskingInterpretationDraft = new("ai.start_experiment_before_asking_interpretation_draft", "Start the experiment before asking for an interpretation; a draft has no results yet");

    public static readonly ApiError ModelCouldTurnQuestionIntoTrend = new("ai.model_could_turn_question_into_trend", "The model could not turn the question into a trend or funnel; try rephrasing it");

    public static readonly ApiError InvalidDashboardDraft = new("ai.invalid_dashboard_draft",
        "The model could not build a dashboard with at least two valid insights; try rephrasing the request");

    public static ApiError InvalidCohortDefinition(object? reason) =>
        new("ai.invalid_cohort_definition", $"The model returned an invalid cohort definition: {reason}");

    public static ApiError InvalidExperimentDesign(object? reason) =>
        new("ai.invalid_experiment_design", $"The model returned an invalid experiment design: {reason}");

    public static ApiError UnknownNamesInAnswer(object? value) =>
        new("ai.unknown_names_in_answer", $"The model used names this project does not have: {value}");

    public static readonly ApiError AiProviderConfiguredServerAiApikey = new("ai.ai_provider_configured_server_ai_apikey", "No AI provider profile is available on the server (Ai:DefaultProvider / Ai:Providers)");

    public static ApiError UnknownProvider(object? provider) =>
        new("ai.unknown_provider", $"Unknown or unavailable AI provider profile: {provider}");

    public static readonly ApiError ModelRefused = new("ai.model_refused", "The model declined to answer this request");

    public static readonly ApiError AiFeatureIncludedOrganizationAskPlatform = new("ai.ai_feature_included_organization_ask_platform", "This AI feature is not included for your organization; ask the platform team to turn it on");

    public static readonly ApiError AiFeatureTurnedOffOrganizationOwner = new("ai.ai_feature_turned_off_organization_owner", "This AI feature is turned off for your organization; an owner or admin can turn it on in Settings");

    public static readonly ApiError ModelDidAnswerTime = new("ai.model_did_answer_time", "The model did not answer in time");

    public static readonly ApiError ModelProviderCouldReached = new("ai.model_provider_could_reached", "The model provider could not be reached");

    public static readonly ApiError ModelReturnedAnswerCouldReadTry = new("ai.model_returned_answer_could_read_try", "The model returned an answer that could not be read; try again");

    public static ApiError ProjectReachedAiRequestsTodayAnswers(object? dailyCallsPerProject) =>
        new("ai.project_reached_ai_requests_today_answers", $"This project reached its {dailyCallsPerProject} AI requests for today; answers already given stay available from the cache");

    public static readonly ApiError ModelAnswerCutOffOutputLimit = new("ai.model_answer_cut_off_output_limit", "The model's answer was cut off at the provider profile's MaxOutputTokens; try again or raise the limit");

    public static readonly ApiError ModelReturnedEmptyAnswer = new("ai.model_returned_empty_answer", "The model returned an empty answer");

    public static ApiError ProviderUnavailable(string reason) => new("ai.provider_unavailable", reason);

    public static ApiError ProviderStatus(int status) => new("ai.provider_error", $"The model provider answered {status}");
}
