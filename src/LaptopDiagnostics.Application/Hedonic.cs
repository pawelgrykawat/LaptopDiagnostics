using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.Application;

public static class Hedonic
{
    public const int Minimum = 50;
    private static readonly double[] Grid = [0.1, 1, 5, 20, 100];
    private static double Square(double x) => x * x;

    // Normal matrix is positive definite for lambda > 0. Solve LLᵀb = rhs without inversion.
    public static double[] Cholesky(double[,] matrix, double[] rhs)
    {
        int n = rhs.Length;
        var l = new double[n, n];
        var b = (double[])rhs.Clone();
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = matrix[i, j];
                for (int k = 0; k < j; k++) sum -= l[i, k] * l[j, k];
                if (i == j && !(sum > 0)) throw new ArithmeticException("Macierz nie jest dodatnio określona.");
                l[i, j] = i == j ? Math.Sqrt(sum) : sum / l[j, j];
            }
            for (int j = 0; j < i; j++) b[i] -= l[i, j] * b[j];
            b[i] /= l[i, i];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = i + 1; j < n; j++) b[i] -= l[j, i] * b[j];
            b[i] /= l[i, i];
        }
        return b;
    }

    private static double Log(TrainingPoint p) => Math.Log((double)p.Price);
    public static double Predict(Regression fit, double[] x)
    {
        double y = fit.Intercept;
        for (int i = 0; i < x.Length; i++) y += fit.Beta[i] * (x[i] - fit.Means[i]) / fit.Scales[i];
        return y;
    }

    public static Regression Fit(TrainingPoint[] rows, double lambda)
    {
        int n = rows[0].X.Length;
        var mean = new double[n];
        var scale = new double[n];
        var min = new double[n];
        var max = new double[n];
        double intercept = rows.Average(Log);
        var gram = new double[n, n];
        var rhs = new double[n];
        for (int i = 0; i < n; i++)
        {
            min[i] = rows.Min(p => p.X[i]);
            max[i] = rows.Max(p => p.X[i]);
            mean[i] = rows.Average(p => p.X[i]);
            double sd = Math.Sqrt(rows.Average(p => Square(p.X[i] - mean[i])));
            scale[i] = sd < 1e-10 ? 1 : sd;
            gram[i, i] = lambda;
        }
        var z = new double[n];
        foreach (var p in rows)
        {
            for (int i = 0; i < n; i++)
            {
                z[i] = (p.X[i] - mean[i]) / scale[i];
                rhs[i] += z[i] * (Log(p) - intercept);
                for (int j = 0; j <= i; j++) gram[i, j] += z[i] * z[j];
            }
        }
        var model = new Regression(intercept, mean, scale, Cholesky(gram, rhs), min, max, 0, lambda);
        double sigma = Math.Sqrt(rows.Sum(p => Square(Log(p) - Predict(model, p.X))) / (rows.Length - 1));
        return model with { Sigma = sigma };
    }

    public static double Quantile(IEnumerable<double> values, double q = 0.5)
    {
        var a = values.Order().ToArray();
        double pos = (a.Length - 1) * q;
        int i = (int)pos;
        return a[i] + (a[(int)Math.Ceiling(pos)] - a[i]) * (pos - i);
    }

    private static Regression Robust(TrainingPoint[] rows, double lambda, out string[] outliers)
    {
        var fit = Fit(rows, lambda);
        var residuals = rows.Select(p => Log(p) - Predict(fit, p.X)).ToArray();
        var center = Quantile(residuals);
        var limit = Math.Max(1e-9, 3 * 1.4826 * Quantile(residuals.Select(r => Math.Abs(r - center))));
        bool Out(int i) => Math.Abs(residuals[i] - center) > limit;
        outliers = rows.Where((_, i) => Out(i)).Select(p => p.Key).ToArray();
        return outliers.Length == 0 ? fit : Fit(rows.Where((_, i) => !Out(i)).ToArray(), lambda);
    }

    private static double[] CrossValidate(TrainingPoint[] rows, double? lambda, CancellationToken ct)
    {
        int[] order = Enumerable.Range(0, rows.Length).ToArray();
        new Random(3310).Shuffle(order);
        var predicted = new double[rows.Length];
        for (int fold = 0; fold < 5; fold++)
        {
            ct.ThrowIfCancellationRequested();
            var train = order.Where((_, i) => i % 5 != fold).Select(i => rows[i]).ToArray();
            var fit = Robust(train, lambda ?? Choose(train, ct), out _);
            for (int i = fold; i < order.Length; i += 5)
                predicted[order[i]] = Predict(fit, rows[order[i]].X);
        }
        return predicted;
    }

    private static double Choose(TrainingPoint[] rows, CancellationToken ct) =>
        Grid.MinBy(lambda => CrossValidate(rows, lambda, ct).Select((v, i) => Square(v - Log(rows[i]))).Average());

    private static double? R2(double[] truth, double[] prediction)
    {
        double mean = truth.Average();
        var total = truth.Sum(x => Square(x - mean));
        return total < 1e-14 ? null : 1 - truth.Select((y, i) => Square(y - prediction[i])).Sum() / total;
    }

    public static ModelSnapshot Train(TrainingPoint[] rows, int days, int year, CancellationToken ct = default)
    {
        if (rows.Length < Minimum) throw new PricingException($"Brak modelu. Dostępnych obserwacji: {rows.Length}. Wymagane minimum: {Minimum}.");
        // Outer holdouts never participate in feature scaling, rejection or lambda selection.
        var logPred = CrossValidate(rows, null, ct);
        var actual = rows.Select(p => (double)p.Price).ToArray();
        var pred = logPred.Select(Math.Exp).ToArray();
        var errors = actual.Select((p, i) => Math.Abs(p - pred[i])).ToArray();
        var relative = errors.Select((e, i) => 100 * e / actual[i]).ToArray();
        var validation = new Validation(errors.Average(), relative.Average(), Quantile(relative),
            R2(rows.Select(Log).ToArray(), logPred), R2(actual, pred));
        var fit = Robust(rows, Choose(rows, ct), out var excluded);
        if (rows.Length - excluded.Length < Minimum)
            throw new PricingException($"Po odrzuceniu odstających pozostało {rows.Length - excluded.Length} ofert. Wymagane minimum: {Minimum}.");
        return new(PricingFeatures.Names, fit, validation, rows, excluded, days, year, MarketParser.Version);
    }
}

public sealed class PricingException(string message) : Exception(message);
