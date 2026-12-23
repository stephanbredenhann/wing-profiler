namespace WingProfiler.Core;

public sealed record WingPoint(double Alpha, double CL, double CDi, double CDp, double[] LocalCl, double[] Margin)
{
    /// <summary>Degrees left at each station before its section stalls.</summary>
    public double[] Left { get; init; } = [];
    public double CD => CDi + CDp;
    public double LD => CL / CD;
}

/// <param name="Y">Station positions as fractions of the half span.</param>
/// <param name="Stall">The angle at which the first station reaches its section's stall, or the last point if none does.</param>
public sealed record WingPolar(double[] Y, double[] Chord, IReadOnlyList<WingPoint> Points, WingPoint Stall)
{
    /// <summary>The points up to the stall, ending with it.</summary>
    public IEnumerable<WingPoint> Flying => Points.TakeWhile(q => q.Alpha < Stall.Alpha - 1e-9).Append(Stall);
    public double StallAt => Y[Array.IndexOf(Stall.Left, Stall.Left.Min())];
    public double Efficiency(double ar) => Points.MinBy(p => Math.Abs(p.CL - 0.6)) is { CDi: > 1e-9 } p ? p.CL * p.CL / (Math.PI * ar * p.CDi) : 1;
    public WingPoint AtCL(double cl)
    {
        for (int i = 1; i < Points.Count; i++)
            if (Points[i - 1].CL <= cl && Points[i].CL >= cl)
            {
                var a = Points[i - 1]; var b = Points[i]; double t = (cl - a.CL) / Math.Max(1e-9, b.CL - a.CL);
                double L(double u, double v) => u + (v - u) * t;
                return new(L(a.Alpha, b.Alpha), cl, L(a.CDi, b.CDi), L(a.CDp, b.CDp), a.LocalCl.Zip(b.LocalCl, L).ToArray(), a.Margin.Zip(b.Margin, L).ToArray());
            }
        return cl < Points[0].CL ? Points[0] : Points[^1];
    }
}

/// <summary>Conditions at one place along the wing. Alpha is the angle at which the section alone gives this lift.</summary>
public sealed record LocalFlow(Station Station, double At, double Speed, double Re, double CL, double Alpha);

/// <summary>
/// Lifting line with section data from NeuralFoil, solved by Newton's method so it runs up to the stall.
/// At every angle the section data belong to the speed at which that lift carries the model level.
/// Sweep and wing-tail effects are not modelled: trust it for aspect ratios above about 5 and sweep under about 15 degrees.
/// </summary>
public static class LiftingLine
{
    /// <summary>Below this Reynolds number the section data make no sense, so it is used in place of anything lower.</summary>
    public const double LowestRe = 20_000;

    /// <summary>Speed for level flight at a lift coefficient, m/s.</summary>
    public static double LevelSpeed(Project p, double cl) => Math.Sqrt(2 * p.Flight.MassG / 1000 * 9.80665 / (p.Flight.Density * p.Stats().Area / 1e6 * Math.Max(cl, 1e-4)));

    /// <summary>What the section at a fraction of the half span sees in one state of the wing.</summary>
    public static LocalFlow Local(Project p, WingPolar w, WingPoint q, double at)
    {
        int i = Math.Clamp(Array.FindIndex(w.Y, v => v > at), 1, w.Y.Length - 1); if (at >= w.Y[^1]) i = w.Y.Length - 1;
        double t = Math.Clamp((at - w.Y[i - 1]) / (w.Y[i] - w.Y[i - 1]), 0, 1), cl = q.LocalCl[i - 1] + (q.LocalCl[i] - q.LocalCl[i - 1]) * t, speed = LevelSpeed(p, q.CL); var s = p.At(at * p.HalfSpan);
        var pts = NeuralFoil.Fast.Sweep(s.Foil, Math.Max(LowestRe, p.Flight.Re(s.Chord, speed)), p.Flight.NCrit, -12, 20, 0.25).Points; int top = Peak([.. pts.Select(v => v.CL)], 48);
        return new(s, at, speed, p.Flight.Re(s.Chord, speed), cl, pts.Take(top + 1).MinBy(v => Math.Abs(v.CL - cl))!.Alpha);
    }

    /// <summary>Where lift first falls by 0.05 after a peak. At low speeds many sections climb again far past the stall, so the highest value is not the stall.</summary>
    static int Peak(double[] cl, int from)
    {
        int best = from; for (int i = from + 1; i < cl.Length && cl[best] - cl[i] < 0.05; i++) if (cl[i] > cl[best]) best = i;
        return best;
    }

    public static WingPolar Solve(Project p, int n = 24, double from = -4, double to = 16, double step = 1)
    {
        double half = p.HalfSpan;
        var edge = Enumerable.Range(0, n + 1).Select(i => half * Math.Sin(Math.PI / 2 * i / n)).ToArray();
        var y = Enumerable.Range(0, n).Select(i => half * Math.Sin(Math.PI / 2 * (i + 0.5) / n)).ToArray();
        var st = y.Select(p.At).ToArray();
        // Section data at four speeds from the stall upwards; in between, straight lines over the logarithm of speed.
        double level = LevelSpeed(p, 1), slowest = level / Math.Sqrt(1.8), ratio = 1.6; const int speeds = 4;
        var grid = Enumerable.Range(0, n * speeds).AsParallel().AsOrdered().Select(q => NeuralFoil.Fast.Sweep(st[q / speeds].Foil, Math.Max(LowestRe, p.Flight.Re(st[q / speeds].Chord, slowest * Math.Pow(ratio, q % speeds))), p.Flight.NCrit, -12, 20, 1)).ToArray();
        int lo = 0; double mix = 0;
        void At(double lift) { double at = Math.Clamp(Math.Log(level / Math.Sqrt(Math.Max(Math.Abs(lift), 1e-4)) / slowest) / Math.Log(ratio), 0, speeds - 1); lo = Math.Min((int)at, speeds - 2); mix = at - lo; }
        (double CL, double CD) Section(int i, double a) { var u = grid[i * speeds + lo].At(a); var v = grid[i * speeds + lo + 1].At(a); return (u.CL + (v.CL - u.CL) * mix, u.CD + (v.CD - u.CD) * mix); }
        (double Alpha, double CL) Most(int i) { var u = grid[i * speeds + lo].Points; var v = grid[i * speeds + lo + 1].Points; double[] c = [.. u.Zip(v, (a, b) => a.CL + (b.CL - a.CL) * mix)]; int k = Peak(c, 12); return (u[k].Alpha, c[k]); } // 12: zero degrees

        // Induced angle at i from a horseshoe vortex of unit strength over strip j and its mirror image.
        var k = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                k[i, j] = (1 / (y[i] - edge[j]) - 1 / (y[i] - edge[j + 1]) + 1 / (y[i] + edge[j + 1]) - 1 / (y[i] + edge[j])) / (4 * Math.PI);

        double area = 0;
        for (int i = 0; i < n; i++) area += st[i].Chord * (edge[i + 1] - edge[i]);
        var g = new double[n]; var pts = new List<WingPoint>();
        WingPoint Point(double alpha)
        {
            var ind = new double[n]; var cl = new double[n]; double whole = 0.5;
            for (int it = 0; it < 60; it++)
            {
                if (it < 30) At(whole); // then held, so the last steps settle
                var a = new double[n, n + 1]; double change = 0;
                for (int i = 0; i < n; i++)
                {
                    double w = 0;
                    for (int j = 0; j < n; j++) w += k[i, j] * g[j];
                    ind[i] = w * 180 / Math.PI;
                    double eff = alpha + st[i].Twist - ind[i], h = st[i].Chord / 2;
                    cl[i] = Section(i, eff).CL;
                    // Past the stall the slope turns negative and would send the step the wrong way.
                    double slope = Math.Max(0, Section(i, eff + 0.5).CL - Section(i, eff - 0.5).CL) * 180 / Math.PI;
                    for (int j = 0; j < n; j++) a[i, j] = h * slope * k[i, j];
                    a[i, i] += 1; a[i, n] = h * cl[i] - g[i];
                }
                PanelFlow.Eliminate(a);
                for (int i = 0; i < n; i++) { g[i] += (it < 8 ? 1 : 0.3) * a[i, n]; change = Math.Max(change, Math.Abs(a[i, n])); }
                double now = 0; for (int i = 0; i < n; i++) now += st[i].Chord * (edge[i + 1] - edge[i]) / area * cl[i];
                if (change < 1e-4 * st[0].Chord && (it >= 30 || Math.Abs(now - whole) < 1e-3)) break;
                whole = now;
            }
            double CL = 0, cdi = 0, cdp = 0;
            for (int i = 0; i < n; i++)
            {
                double f = st[i].Chord * (edge[i + 1] - edge[i]) / area;
                CL += f * cl[i]; cdi += f * cl[i] * ind[i] * Math.PI / 180; cdp += f * Section(i, alpha + st[i].Twist - ind[i]).CD;
            }
            var peak = Enumerable.Range(0, n).Select(Most).ToArray();
            return new(alpha, CL, cdi, cdp, cl, cl.Select((c, i) => peak[i].CL - c - 0.01).ToArray()) { Left = peak.Select((q, i) => q.Alpha - (alpha + st[i].Twist - ind[i])).ToArray() };
        }
        WingPoint? stall = null;
        for (double alpha = from; alpha <= to + 1e-9; alpha += step)
        {
            var before = (double[])g.Clone(); var q = Point(alpha); pts.Add(q); if (stall != null || pts.Count < 2 || q.Left.Min() > 0) continue;
            var after = g; g = before; stall = pts[^2]; double under = alpha - step, over = alpha; // halve the step until the stall angle is known to 0.03 degrees
            while (over - under > 0.03) { var safe = (double[])g.Clone(); double m = (under + over) / 2; var t = Point(m); if (t.Left.Min() > 0) (under, stall) = (m, t); else { over = m; g = safe; } }
            g = after;
        }
        return new(y.Select(v => v / half).ToArray(), st.Select(s => s.Chord).ToArray(), pts, stall ?? pts[^1]);
    }
}
