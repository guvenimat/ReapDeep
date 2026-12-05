namespace ReapDeep.Analytics.Experiments;

public sealed record Comparison(
    double Difference, double? DifferenceLow, double? DifferenceHigh,
    double? RelativeLift, double? RelativeLow, double? RelativeHigh,
    double? Statistic, double? PValue, double? DegreesOfFreedom, double? StandardError, bool Significant);

public sealed record SrmCheck(double ChiSquare, double PValue, bool Mismatch);
public sealed record SampleSize(long PerVariant, long Total, double BaselineRate, double RelativeLift, double Alpha, double Power, int Variants);

public static class ExperimentStats
{
    public const double Alpha = 0.05;
    public const double SrmAlpha = 0.001;

    public static Comparison TwoProportion(long controlPersons, long controlConversions, long persons, long conversions)
    {
        Ensure.That(controlPersons > 0 && persons > 0, ExperimentRuleErrors.BothGroupsNeedLeastPerson);
        Ensure.That(controlConversions >= 0 && controlConversions <= controlPersons && conversions >= 0 && conversions <= persons,
            ExperimentRuleErrors.ConversionsMustBetweenNumberPersons);
        var p1 = (double)controlConversions / controlPersons;
        var p2 = (double)conversions / persons;
        var diff = p2 - p1;

        var pooled = (double)(controlConversions + conversions) / (controlPersons + persons);
        var pooledSe = Math.Sqrt(pooled * (1 - pooled) * (1.0 / controlPersons + 1.0 / persons));
        double? z = pooledSe > 0 ? diff / pooledSe : null;
        double? p = z is { } zz ? Distributions.NormalTwoSidedP(zz) : null;

        var v1 = p1 * (1 - p1) / controlPersons;
        var v2 = p2 * (1 - p2) / persons;
        return Build(diff, p1, p2, v1, v2, Distributions.Z975, z, p, null);
    }

    public static Comparison Welch(long controlPersons, double controlMean, double controlVariance, long persons, double mean, double variance)
    {
        Ensure.That(controlPersons >= 2 && persons >= 2, ExperimentRuleErrors.BothGroupsNeedLeastTwoPersons);
        Ensure.That(controlVariance >= 0 && variance >= 0, ExperimentRuleErrors.VariancesCannotNegative);
        var diff = mean - controlMean;
        var v1 = controlVariance / controlPersons;
        var v2 = variance / persons;
        var se2 = v1 + v2;
        if (se2 <= 0) return Build(diff, controlMean, mean, v1, v2, 0, null, null, null);

        var df = se2 * se2 / (v1 * v1 / (controlPersons - 1) + v2 * v2 / (persons - 1));
        var t = diff / Math.Sqrt(se2);
        return Build(diff, controlMean, mean, v1, v2, Distributions.StudentTQuantile975(df), t, Distributions.StudentTTwoSidedP(t, df), df);
    }

    static Comparison Build(double diff, double control, double value, double controlVar, double var, double critical, double? statistic, double? p, double? df)
    {
        var se = Math.Sqrt(controlVar + var);
        double? low = null, high = null, lift = null, liftLow = null, liftHigh = null;
        if (se > 0 && critical > 0)
        {
            low = diff - critical * se;
            high = diff + critical * se;
        }
        if (control > 0)
        {
            lift = value / control - 1;
            var liftSe = Math.Sqrt(var / (control * control) + value * value * controlVar / Math.Pow(control, 4));
            if (liftSe > 0 && critical > 0)
            {
                liftLow = lift - critical * liftSe;
                liftHigh = lift + critical * liftSe;
            }
        }
        return new Comparison(diff, low, high, lift, liftLow, liftHigh, statistic, p, df, se, p is { } pv && pv < Alpha);
    }

    public static SampleSize ForTwoProportions(double baselineRate, double relativeLift, double alpha = Alpha, double power = 0.8, int variants = 2)
    {
        Ensure.That(baselineRate is > 0 and < 1, ExperimentRuleErrors.BaselineRateMustBetween);
        Ensure.That(relativeLift is > -1 and < 10 && relativeLift != 0, ExperimentRuleErrors.RelativeLiftMustBetweenCannotZero);
        Ensure.That(alpha is > 0 and < 1, ExperimentRuleErrors.AlphaMustBetween);
        Ensure.That(power is > 0.5 and < 1, ExperimentRuleErrors.PowerMustBetween);
        Ensure.That(variants is >= 2 and <= 10, ExperimentRuleErrors.VariantsMustBetween);

        var p1 = baselineRate;
        var p2 = Math.Clamp(baselineRate * (1 + relativeLift), 0.0001, 0.9999);
        var pBar = (p1 + p2) / 2;
        var zAlpha = Distributions.NormalQuantile(1 - alpha / 2);
        var zPower = Distributions.NormalQuantile(power);
        var numerator = zAlpha * Math.Sqrt(2 * pBar * (1 - pBar)) + zPower * Math.Sqrt(p1 * (1 - p1) + p2 * (1 - p2));
        var perVariant = (long)Math.Ceiling(numerator * numerator / Math.Pow(p2 - p1, 2));
        return new SampleSize(perVariant, perVariant * variants, baselineRate, relativeLift, alpha, power, variants);
    }

    public static SrmCheck? SampleRatioMismatch(IReadOnlyList<(long Observed, int Percentage)> groups)
    {
        var used = groups.Where(g => g.Percentage > 0).ToList();
        var total = used.Sum(g => g.Observed);
        var weights = used.Sum(g => g.Percentage);
        if (used.Count < 2 || total == 0) return null;
        var chi = used.Sum(g =>
        {
            var expected = (double)total * g.Percentage / weights;
            return (g.Observed - expected) * (g.Observed - expected) / expected;
        });
        var p = Distributions.ChiSquareSurvival(chi, used.Count - 1);
        return new SrmCheck(chi, p, p < SrmAlpha);
    }

    public static IReadOnlyList<double?> Adjust(IReadOnlyList<double?> pValues, string correction)
    {
        var result = pValues.ToArray();
        if (correction == ExperimentCorrections.None) return result;
        var indexed = pValues.Select((p, i) => (P: p, Index: i)).Where(x => x.P is not null)
            .Select(x => (P: x.P!.Value, x.Index)).OrderBy(x => x.P).ThenBy(x => x.Index).ToList();
        if (indexed.Count == 0) return result;
        var m = indexed.Count;
        if (correction == ExperimentCorrections.Holm)
        {
            var previous = 0.0;
            for (var i = 0; i < m; i++)
            {
                var adjusted = Math.Min(1, (m - i) * indexed[i].P);
                previous = Math.Max(previous, adjusted);
                result[indexed[i].Index] = previous;
            }
            return result;
        }
        if (correction == ExperimentCorrections.Bh)
        {
            var next = 1.0;
            for (var i = m - 1; i >= 0; i--)
            {
                var adjusted = Math.Min(1, indexed[i].P * m / (i + 1));
                next = Math.Min(next, adjusted);
                result[indexed[i].Index] = next;
            }
        }
        return result;
    }

    public readonly record struct SequentialResult(double? PValue, double? Radius);

    public static SequentialResult Sequential(double difference, double? standardError, double controlValue, double minimumEffect, bool rates)
    {
        if (standardError is not { } se || se <= 0) return new(null, null);
        var tau2 = TauSquared(controlValue, minimumEffect, rates);
        if (tau2 <= 0) return new(null, null);
        var se2 = se * se;
        var logLambda = 0.5 * Math.Log(se2 / (se2 + tau2)) + difference * difference * tau2 / (2 * se2 * (se2 + tau2));
        var p = logLambda <= 0 ? 1 : Math.Min(1, Math.Exp(-logLambda));
        var radius = Math.Sqrt(se2 * (se2 + tau2) / tau2 * (Math.Log((se2 + tau2) / se2) + 2 * Math.Log(1 / Alpha)));
        return new(p, radius);
    }

    public static double MsprtLambda(double difference, double standardError, double controlValue, double minimumEffect, bool rates)
    {
        var tau2 = TauSquared(controlValue, minimumEffect, rates);
        var se2 = standardError * standardError;
        return Math.Sqrt(se2 / (se2 + tau2)) * Math.Exp(difference * difference * tau2 / (2 * se2 * (se2 + tau2)));
    }

    static double TauSquared(double controlValue, double minimumEffect, bool rates)
    {
        if (controlValue == 0) return rates ? minimumEffect * minimumEffect : 1;
        var effect = minimumEffect * controlValue;
        return effect * effect;
    }
}
