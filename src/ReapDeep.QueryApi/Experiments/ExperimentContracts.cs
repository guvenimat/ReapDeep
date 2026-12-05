using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Flags;

namespace ReapDeep.QueryApi.Experiments;

public sealed record ExperimentBody(
    string? Name, string? Description, long? FlagId, string? ControlVariant, ExperimentMetric? Metric, string? StartDate, string? EndDate,
    List<ExperimentMetric>? SecondaryMetrics = null, ExperimentAnalysis? Analysis = null);

public sealed record Experiment(
    long Id, string Name, string Description, long FlagId, string FlagKey, bool FlagEnabled, List<FlagVariant> Variants, string ControlVariant,
    string Status, ExperimentMetric Metric, List<ExperimentMetric> SecondaryMetrics, ExperimentAnalysis Analysis, DateTime? StartDate, DateTime? EndDate,
    string? CreatedBy, string? UpdatedBy, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record ExperimentsResponse(List<Experiment> Experiments);

public sealed record ExperimentResultsKey(long Id, string FlagKey, List<FlagVariant> Variants, string ControlVariant, ExperimentMetric Metric,
    List<ExperimentMetric> SecondaryMetrics, ExperimentAnalysis Analysis, DateTime From, DateTime? To, string? Currency);

public sealed record ExperimentComparison(
    double Difference, double? DifferenceLow, double? DifferenceHigh, double? RelativeLift, double? RelativeLow, double? RelativeHigh,
    double? Statistic, double? PValue, double? DegreesOfFreedom, double? AdjustedPValue, double? ProbabilityToBeatControl,
    double? CredibleLow, double? CredibleHigh, bool Significant);

public sealed record ExperimentVariantResult(
    string Key, int Percentage, bool IsControl, long Persons, long Conversions, double Mean, double? StandardDeviation,
    ExperimentComparison? Comparison, double? ProbabilityToBeBest);

public sealed record ExperimentSrm(double ChiSquare, double PValue, bool Warning, double Threshold);

public sealed record ExperimentMetricResults(string MetricKind, ExperimentMetric Metric, ExperimentAnalysis Analysis, string Test,
    List<ExperimentVariantResult> Variants, long ExcludedPersons, ExperimentSrm? Srm, string? Error = null);

public sealed record ExperimentSeries(string Variant, List<string> Buckets, List<double?> Values, List<long> Persons);

public sealed record ExperimentResults(
    long ExperimentId, string MetricKind, ExperimentAnalysis Analysis, string Test, string ControlVariant, DateTime DateFrom, DateTime DateTo,
    List<ExperimentVariantResult> Variants, long ExcludedPersons, ExperimentSrm? Srm, string Interval, List<ExperimentSeries> Series,
    List<ExperimentMetricResults> Secondary, double TookMs, string? BaseCurrency);

public sealed record SampleSizeRequest(double? BaselineRate, double? RelativeLift, double? Alpha, double? Power, int? Variants);
