namespace ReapDeep.Analytics.Experiments;

public static class ExperimentBayes
{
    const int Intervals = 2_000;
    const double Z975 = 1.96;
    const double MinimumSd = 1e-9;

    public readonly record struct BetaPosterior(double A, double B)
    {
        public double Mean => A / (A + B);
        public double Variance => A * B / ((A + B) * (A + B) * (A + B + 1));
    }

    public readonly record struct NormalPosterior(double Mean, double Variance)
    {
        public double StandardError => Math.Sqrt(Math.Max(0, Variance));
    }

    public static BetaPosterior Beta(long conversions, long persons) =>
        new(1 + conversions, 1 + persons - conversions);

    public static NormalPosterior? Normal(long persons, double mean, double? variance) =>
        persons >= 2 && variance is { } v && v >= 0 ? new NormalPosterior(mean, v / persons) : null;

    public static double ProbabilityToBeat(double controlA, double controlB, double a, double b)
    {
        var (lo, hi) = BetaRange([(controlA, controlB), (a, b)]);
        return Simpson(x => Distributions.BetaPdf(x, a, b) * Distributions.RegularizedBeta(x, controlA, controlB), lo, hi);
    }

    public static double[] ProbabilityToBeBest(IReadOnlyList<(double A, double B)> posteriors)
    {
        var values = new double[posteriors.Count];
        if (posteriors.Count == 0) return values;
        var (lo, hi) = BetaRange(posteriors);
        var sum = 0.0;
        for (var i = 0; i < posteriors.Count; i++)
        {
            var (a, b) = posteriors[i];
            var value = Simpson(x =>
            {
                var product = Distributions.BetaPdf(x, a, b);
                for (var j = 0; j < posteriors.Count && product > 0; j++)
                    if (j != i) product *= Distributions.RegularizedBeta(x, posteriors[j].A, posteriors[j].B);
                return product;
            }, lo, hi);
            values[i] = value;
            sum += value;
        }
        if (sum > 0)
            for (var i = 0; i < values.Length; i++) values[i] /= sum;
        return values;
    }

    public static (double Low, double High) CredibleDifference(double controlA, double controlB, double a, double b)
    {
        var control = new BetaPosterior(controlA, controlB);
        var variant = new BetaPosterior(a, b);
        var difference = variant.Mean - control.Mean;
        var radius = Z975 * Math.Sqrt(variant.Variance + control.Variance);
        return (difference - radius, difference + radius);
    }

    public static double NormalProbabilityToBeat(NormalPosterior control, NormalPosterior variant)
    {
        var variance = control.Variance + variant.Variance;
        var difference = variant.Mean - control.Mean;
        if (variance <= 0) return difference > 0 ? 1 : difference < 0 ? 0 : 0.5;
        return Distributions.NormalCdf(difference / Math.Sqrt(variance));
    }

    public static double?[] NormalProbabilityToBeBest(IReadOnlyList<NormalPosterior?> posteriors)
    {
        var values = new double?[posteriors.Count];
        var valid = posteriors.Select((p, i) => (P: p, Index: i)).Where(x => x.P is not null).ToList();
        if (valid.Count == 0) return values;
        if (valid.Count == 1)
        {
            values[valid[0].Index] = 1;
            return values;
        }

        var lo = valid.Min(x => x.P!.Value.Mean - 10 * Math.Max(x.P!.Value.StandardError, MinimumSd));
        var hi = valid.Max(x => x.P!.Value.Mean + 10 * Math.Max(x.P!.Value.StandardError, MinimumSd));
        var sum = 0.0;
        foreach (var (posterior, index) in valid)
        {
            var p = posterior!.Value;
            var value = Simpson(x =>
            {
                var product = NormalPdf(x, p.Mean, Math.Max(p.StandardError, MinimumSd));
                foreach (var (other, otherIndex) in valid)
                {
                    if (otherIndex == index || product <= 0) continue;
                    var q = other!.Value;
                    product *= Distributions.NormalCdf((x - q.Mean) / Math.Max(q.StandardError, MinimumSd));
                }
                return product;
            }, lo, hi);
            values[index] = value;
            sum += value;
        }
        if (sum > 0)
            for (var i = 0; i < values.Length; i++)
                if (values[i] is { } value) values[i] = value / sum;
        return values;
    }

    public static (double Low, double High)? NormalCredibleDifference(NormalPosterior control, NormalPosterior variant)
    {
        var difference = variant.Mean - control.Mean;
        var radius = Z975 * Math.Sqrt(variant.Variance + control.Variance);
        return (difference - radius, difference + radius);
    }

    static (double Lo, double Hi) BetaRange(IReadOnlyList<(double A, double B)> posteriors)
    {
        var lo = 1.0;
        var hi = 0.0;
        foreach (var (a, b) in posteriors)
        {
            var posterior = new BetaPosterior(a, b);
            var sd = Math.Sqrt(posterior.Variance);
            lo = Math.Min(lo, posterior.Mean - 10 * sd);
            hi = Math.Max(hi, posterior.Mean + 10 * sd);
        }
        lo = Math.Max(0, lo);
        hi = Math.Min(1, hi);
        return hi > lo ? (lo, hi) : (0, 1);
    }

    static double NormalPdf(double x, double mean, double sd)
    {
        var z = (x - mean) / sd;
        return Math.Exp(-0.5 * z * z) / (sd * Math.Sqrt(2 * Math.PI));
    }

    static double Simpson(Func<double, double> f, double lo, double hi)
    {
        if (hi <= lo) return 0;
        var h = (hi - lo) / Intervals;
        var sum = f(lo) + f(hi);
        for (var i = 1; i < Intervals; i++) sum += f(lo + i * h) * (i % 2 == 0 ? 2 : 4);
        return sum * h / 3;
    }
}
