namespace WingProfiler.Core;

public sealed record WingPoint(double Alpha, double CL, double CDi, double CDp, double[] LocalCl, double[] Margin)
{
    public double CD => CDi + CDp;
    public double LD => CL / CD;
}

/// <param name="Y">Station positions as fractions of the half span.</param>
public sealed record WingPolar(double[] Y, double[] Chord, IReadOnlyList<WingPoint> Points)
{
    /// <summary>First angle at which some station is at its maximum lift.</summary>
    public WingPoint Stall => Points.FirstOrDefault(p => p.Margin.Min() <= 0) ?? Points[^1];
    public double StallAt => Y[Array.IndexOf(Stall.Margin, Stall.Margin.Min())];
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

/// <summary>
/// Lifting line with section data from NeuralFoil, solved by Newton's method so it runs up to the stall.
/// Sweep and wing-tail effects are not modelled: trust it for aspect ratios above about 5 and sweep under about 15 degrees.
/// </summary>
public static class LiftingLine
{
    public static WingPolar Solve(Project p, int n = 24, double from = -4, double to = 16, double step = 1)
    {
        double half = p.HalfSpan;
        var edge = Enumerable.Range(0, n + 1).Select(i => half * Math.Sin(Math.PI / 2 * i / n)).ToArray();
        var y = Enumerable.Range(0, n).Select(i => half * Math.Sin(Math.PI / 2 * (i + 0.5) / n)).ToArray();
        var st = y.Select(p.At).ToArray();
        var polar = st.AsParallel().AsOrdered().Select(s => NeuralFoil.Fast.Sweep(s.Foil, p.Flight.Re(s.Chord), p.Flight.NCrit, -12, 20, 1)).ToArray();
        var clmax = polar.Select(q => q.MaxCL!.CL).ToArray();

        // Induced angle at i from a horseshoe vortex of unit strength over strip j and its mirror image.
        var k = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                k[i, j] = (1 / (y[i] - edge[j]) - 1 / (y[i] - edge[j + 1]) + 1 / (y[i] + edge[j + 1]) - 1 / (y[i] + edge[j])) / (4 * Math.PI);

        double area = 0;
        for (int i = 0; i < n; i++) area += st[i].Chord * (edge[i + 1] - edge[i]);
        var g = new double[n]; var pts = new List<WingPoint>();
        for (double alpha = from; alpha <= to + 1e-9; alpha += step)
        {
            var ind = new double[n]; var cl = new double[n];
            for (int it = 0; it < 60; it++)
            {
                var a = new double[n, n + 1]; double change = 0;
                for (int i = 0; i < n; i++)
                {
                    double w = 0;
                    for (int j = 0; j < n; j++) w += k[i, j] * g[j];
                    ind[i] = w * 180 / Math.PI;
                    double eff = alpha + st[i].Twist - ind[i], h = st[i].Chord / 2;
                    cl[i] = polar[i].At(eff).CL;
                    // Past the stall the slope turns negative and would send the step the wrong way.
                    double slope = Math.Max(0, polar[i].At(eff + 0.5).CL - polar[i].At(eff - 0.5).CL) * 180 / Math.PI;
                    for (int j = 0; j < n; j++) a[i, j] = h * slope * k[i, j];
                    a[i, i] += 1; a[i, n] = h * cl[i] - g[i];
                }
                PanelFlow.Eliminate(a);
                for (int i = 0; i < n; i++) { g[i] += (it < 8 ? 1 : 0.3) * a[i, n]; change = Math.Max(change, Math.Abs(a[i, n])); }
                if (change < 1e-4 * st[0].Chord) break;
            }
            double CL = 0, cdi = 0, cdp = 0;
            for (int i = 0; i < n; i++)
            {
                double f = st[i].Chord * (edge[i + 1] - edge[i]) / area;
                CL += f * cl[i]; cdi += f * cl[i] * ind[i] * Math.PI / 180; cdp += f * polar[i].At(alpha + st[i].Twist - ind[i]).CD;
            }
            pts.Add(new(alpha, CL, cdi, cdp, cl, cl.Select((c, i) => clmax[i] - c - 0.01).ToArray()));
        }
        return new(y.Select(v => v / half).ToArray(), st.Select(s => s.Chord).ToArray(), pts);
    }
}
