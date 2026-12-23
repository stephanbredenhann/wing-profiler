namespace WingProfiler.Core;

/// <summary>What the wing asks of a section. Used to rank the library and as the goal for the optimiser.</summary>
public sealed class SectionGoal
{
    public double Re { get; set; } = 200_000;
    public double NCrit { get; set; } = 9;
    public double CruiseCL { get; set; } = 0.5;
    public double ClimbCL { get; set; } = 0.9;
    /// <summary>Share of the drag score that comes from the climb or thermal point.</summary>
    public double ClimbWeight { get; set; } = 0.3;
    public double MinCLmax { get; set; } = 1.1;
    public double MinThickness { get; set; } = 0.08;
    public double MaxThickness { get; set; } = 0.16;
    /// <summary>Most negative pitching moment allowed at cruise. Use about 0 for a tailless wing.</summary>
    public double MinCM { get; set; } = -0.12;
}

public sealed record Ranked(string Id, Airfoil Foil, double Score, double CruiseCD, double ClimbCD, double CLmax, double CM);

public static class Search
{
    static readonly double[] Alphas = Enumerable.Range(0, 14).Select(i => -4 + i * 1.5).ToArray();

    /// <summary>Lower is better: weighted drag in counts plus penalties for each missed requirement.</summary>
    static (double Score, double Cd1, double Cd2, double CLmax, double CM) Evaluate(Kulfan k, SectionGoal g)
    {
        Span<double> cl = stackalloc double[14], cd = stackalloc double[14], cm = stackalloc double[14];
        double conf = 1; int top = 0;
        for (int i = 0; i < 14; i++)
        {
            var a = NeuralFoil.Fast.Analyze(k, Alphas[i], g.Re, g.NCrit);
            (cl[i], cd[i], cm[i]) = (a.CL, a.CD, a.CM);
            if (i is > 1 and < 10) conf = Math.Min(conf, a.Confidence);
            if (cl[i] > cl[top]) top = i;
        }
        (double Cd, double Cm, double Miss) AtCL(Span<double> cl, Span<double> cd, Span<double> cm, double want)
        {
            for (int i = 1; i <= top; i++)
                if (cl[i] >= want && cl[i - 1] < want)
                {
                    double t = (want - cl[i - 1]) / (cl[i] - cl[i - 1]);
                    return (Math.Exp(Math.Log(cd[i - 1]) + (Math.Log(cd[i]) - Math.Log(cd[i - 1])) * t), cm[i - 1] + (cm[i] - cm[i - 1]) * t, 0);
                }
            return want > cl[top] ? (cd[top], cm[top], want - cl[top]) : (cd[0], cm[0], cl[0] - want);
        }
        var a1 = AtCL(cl, cd, cm, g.CruiseCL); var a2 = AtCL(cl, cd, cm, g.ClimbCL);
        double score = 1e4 * ((1 - g.ClimbWeight) * a1.Cd + g.ClimbWeight * a2.Cd)
            + 2000 * (a1.Miss + a2.Miss) + 300 * Math.Max(0, g.MinCLmax - cl[top]) + 3000 * Math.Max(0, g.MinCM - a1.Cm)
            + 500 * Math.Max(0, 0.8 - conf); // stay where the network has seen similar sections
        return (score, a1.Cd, a2.Cd, cl[top], a1.Cm);
    }

    public static List<Ranked> Rank(IEnumerable<(string Id, Airfoil Foil)> library, SectionGoal g, CancellationToken ct = default) =>
        library.AsParallel().WithCancellation(ct)
            .Where(f => f.Foil.Stats.Thickness >= g.MinThickness && f.Foil.Stats.Thickness <= g.MaxThickness && f.Foil.Roughness() < 0.01)
            .Select(f => { var e = Evaluate(f.Foil.Kulfan, g); return new Ranked(f.Id, f.Foil, e.Score, e.Cd1, e.Cd2, e.CLmax, e.CM); })
            .Where(r => double.IsFinite(r.Score)).OrderBy(r => r.Score).ToList();

    /// <summary>
    /// Improves a section with an evolution strategy on its CST weights (separable CMA-ES).
    /// Thickness limits, a buildable trailing edge and smooth weights are part of the score.
    /// </summary>
    public static Airfoil Optimize(Airfoil start, SectionGoal g, double maxChange = 0.04, int generations = 120, Action<int, Airfoil, double>? progress = null, CancellationToken ct = default)
    {
        var k0 = start.Kulfan;
        double[] x0 = [.. k0.Lower, .. k0.Upper, k0.Nose];
        Kulfan Make(double[] x) => k0 with { Lower = x[..8], Upper = x[8..16], Nose = x[16] };
        double Cost(double[] x)
        {
            var k = Make(x);
            double t = 0, thin = 0;
            for (int i = 1; i < 40; i++)
            {
                double c = i / 40.0, h = k.Y(c, true) - k.Y(c, false);
                t = Math.Max(t, h);
                thin += Math.Max(0, 0.12 * (1 - c) * Math.Min(1, c * 5) * 0.5 - h); // keeps the tail thick enough to build
            }
            double wiggle = 0, move = 0;
            for (int s = 0; s < 16; s += 8) for (int i = 1; i < 7; i++) wiggle += Math.Pow(x[s + i - 1] - 2 * x[s + i] + x[s + i + 1], 2);
            for (int i = 0; i < 17; i++) move += Math.Pow(Math.Max(0, Math.Abs(x[i] - x0[i]) - maxChange * 4), 2);
            double score = Evaluate(k, g).Score + 5000 * (Math.Max(0, g.MinThickness - t) + Math.Max(0, t - g.MaxThickness)) + 3000 * thin + 15 * wiggle + 3000 * move;
            return double.IsFinite(score) ? score : 1e9;
        }

        // Fixed seed: the same inputs give the same section every time.
        var rnd = new Random(1);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        const int dim = 17, lambda = 24, mu = 12;
        var w = Enumerable.Range(0, mu).Select(i => Math.Log(mu + 0.5) - Math.Log(i + 1)).ToArray();
        double sum = w.Sum(); for (int i = 0; i < mu; i++) w[i] /= sum;
        double mueff = 1 / w.Sum(v => v * v), cs = (mueff + 2) / (dim + mueff + 5), ds = 1 + cs, cc = 4.0 / (dim + 4);
        double c1 = 2 / ((dim + 1.3) * (dim + 1.3) + mueff) * (dim + 2) / 3, cmu = Math.Min(1 - c1, 2 * (mueff - 2 + 1 / mueff) / ((dim + 2) * (dim + 2) + mueff) * (dim + 2) / 3);
        double chi = Math.Sqrt(dim) * (1 - 1.0 / (4 * dim) + 1.0 / (21 * dim * dim)), sigma = 0.02;
        var mean = (double[])x0.Clone(); var best = (double[])x0.Clone(); double bestCost = Cost(x0);
        var cov = Enumerable.Repeat(1.0, dim).ToArray(); var ps = new double[dim]; var pc = new double[dim];
        for (int gen = 0; gen < generations && !ct.IsCancellationRequested; gen++)
        {
            var z = Enumerable.Range(0, lambda).Select(_ => Enumerable.Range(0, dim).Select(i => Gauss() * Math.Sqrt(cov[i])).ToArray()).ToArray();
            var pop = z.AsParallel().AsOrdered().Select(v => { var x = v.Select((d, i) => mean[i] + sigma * d).ToArray(); return (Z: v, X: x, Cost: Cost(x)); }).OrderBy(p => p.Cost).ToArray();
            if (pop[0].Cost < bestCost) { bestCost = pop[0].Cost; best = pop[0].X; }
            var step = new double[dim];
            for (int i = 0; i < dim; i++) for (int m = 0; m < mu; m++) step[i] += w[m] * pop[m].Z[i];
            for (int i = 0; i < dim; i++)
            {
                mean[i] += sigma * step[i];
                ps[i] = (1 - cs) * ps[i] + Math.Sqrt(cs * (2 - cs) * mueff) * step[i] / Math.Sqrt(cov[i]);
                pc[i] = (1 - cc) * pc[i] + Math.Sqrt(cc * (2 - cc) * mueff) * step[i];
                double rank = 0; for (int m = 0; m < mu; m++) rank += w[m] * pop[m].Z[i] * pop[m].Z[i];
                cov[i] = (1 - c1 - cmu) * cov[i] + c1 * pc[i] * pc[i] + cmu * rank;
            }
            sigma *= Math.Exp(cs / ds * (Math.Sqrt(ps.Sum(v => v * v)) / chi - 1));
            progress?.Invoke(gen + 1, new Airfoil(start.Name + " optimised", Make(best).ToPoints()), bestCost);
        }
        return new Airfoil(start.Name + " optimised", Make(best).ToPoints());
    }
}
