using WingProfiler.Core;

public class AirfoilTests
{
    [Theory]
    [InlineData("0012", 0.12, 0.30, 0.0, 0.0)]
    [InlineData("4412", 0.12, 0.30, 0.04, 0.40)]
    [InlineData("23012", 0.12, 0.30, 0.0184, 0.15)]
    public void Naca_sections_have_their_nominal_shape(string code, double t, double tx, double c, double cx)
    {
        var s = Airfoil.Naca(code)!.Stats;
        Assert.Equal(t, s.Thickness, 0.001); Assert.Equal(tx, s.ThicknessX, 0.02);
        Assert.Equal(c, s.Camber, 0.0007); if (c > 0) Assert.Equal(cx, s.CamberX, 0.03);
        Assert.Equal(1.1019 * t * t, s.LeRadius, 0.004);
    }

    [Theory] [InlineData("12")] [InlineData("abcd")] [InlineData("2400")] [InlineData("23112")]
    public void Naca_rejects_codes_it_cannot_make(string code) => Assert.Null(Airfoil.Naca(code));

    [Fact]
    public void Reads_selig_lednicer_percent_and_reversed_files()
    {
        var a = Airfoil.Naca("2412")!;
        var up = a.Points[..101].Reverse().ToArray(); var lo = a.Points[100..];
        string Lines(IEnumerable<P> p, double k = 1) => string.Join("\n", p.Select(q => FormattableString.Invariant($"{q.X * k:F6} {q.Y * k:F6}")));
        string[] files = [a.ToDat(), $"X\n 101. 101.\n\n{Lines(up)}\n\n{Lines(lo)}\n", "X\r\n" + Lines(a.Points, 100).Replace("\n", "\r\n"), "X\n" + Lines(a.Points.Reverse())];
        foreach (var f in files)
        {
            var b = Airfoil.Parse(f, "x");
            Assert.Equal(0.12, b.Stats.Thickness, 0.001); Assert.Equal(0.02, b.Stats.Camber, 0.001);
        }
        Assert.Throws<FormatException>(() => Airfoil.Parse("hello\n1 2\n", "x"));
        Assert.Throws<FormatException>(() => Airfoil.Parse("", "x"));
    }

    [Fact]
    public void Bundled_library_loads()
    {
        var lib = Library.LoadBundled();
        Assert.True(lib.Count > 1550, $"{lib.Count} sections");
        Assert.Contains(lib, f => f.Id.Equals("ag35", StringComparison.OrdinalIgnoreCase));
        Assert.All(lib, f => Assert.InRange(f.Foil.Stats.Thickness, 0.005, 0.8));
    }

    [Fact]
    public void Edits_hit_their_targets()
    {
        var a = Airfoil.Naca("2412")!;
        var s = a.Reshape(thickness: 0.09, thicknessX: 0.35, camber: 0.03, camberX: 0.45).Stats;
        Assert.Equal(0.09, s.Thickness, 0.001); Assert.Equal(0.35, s.ThicknessX, 0.02);
        Assert.Equal(0.03, s.Camber, 0.001); Assert.Equal(0.45, s.CamberX, 0.02);
        Assert.Equal(0.02, Airfoil.Naca("0010")!.Reshape(camber: 0.02).Stats.Camber, 0.001);
        Assert.Equal(0.01, a.WithTeGap(0.01).Stats.TeGap, 0.0005);
        Assert.InRange(a.Smooth().Roughness(), 0, 3e-4);
        Assert.True(a.WithFlap(0.7, 10).Stats.Camber > 0.03);
        Assert.Equal(0.06, Airfoil.Blend(Airfoil.Naca("0004")!, Airfoil.Naca("0008")!, 0.5).Stats.Thickness, 0.001);
    }
}

public class AeroTests
{
    static readonly Kulfan Golden = new([-0.10, -0.05, -0.10, 0.00, 0.05, 0.05, 0.10, 0.10], [0.20, 0.25, 0.20, 0.27, 0.20, 0.25, 0.20, 0.20], 0.15, 0.002);

    [Fact] // values from NeuralFoil's own tests/test_golden_values.py
    public void Network_matches_neuralfoil_golden_values()
    {
        var a = NeuralFoil.Fast.Analyze(Golden, 5, 1e6);
        Assert.Equal(1.10332809679, a.CL, 5e-5); Assert.Equal(0.00919882438456, a.CD, 1e-6); Assert.Equal(-0.110598030451, a.CM, 1e-5);
        Assert.Equal(0.250543496781, a.XtrTop, 1e-4); Assert.Equal(0.964878409058, a.XtrBottom, 1e-4); Assert.Equal(0.955711837783, a.Confidence, 1e-4);
    }

    [Fact]
    public void Whole_pipeline_matches_neuralfoil_golden_values()
    {
        var a = NeuralFoil.Accurate.Analyze(Airfoil.Naca("4412")!.Kulfan, 5, 1e6);
        Assert.Equal(1.02508809111, a.CL, 2e-3); Assert.Equal(0.00791137686241, a.CD, 3e-5); Assert.Equal(-0.0992982374935, a.CM, 5e-4);
        Assert.Equal(0.402283708087, a.XtrTop, 5e-3); Assert.Equal(1.0, a.XtrBottom, 1e-3);
    }

    [Theory] // XFOIL 6.99, NACA 4412, Re 1e6, Ncrit 9
    [InlineData(0, 0.4739, 0.00689)] [InlineData(4, 0.9137, 0.00720)] [InlineData(8, 1.3058, 0.01175)]
    public void Close_to_xfoil(double alpha, double cl, double cd)
    {
        var a = NeuralFoil.Accurate.Analyze(Airfoil.Naca("4412")!.Kulfan, alpha, 1e6);
        Assert.Equal(cl, a.CL, 0.03); Assert.InRange(a.CD / cd, 0.9, 1.1);
    }

    [Fact]
    public void Panel_flow_is_tangent_to_the_surface_and_uniform_far_away()
    {
        var f = Airfoil.Naca("2412")!; var flow = new PanelFlow(f); var (wx, wy, wg) = flow.Weights(4, 0.7);
        P V(P q) { var (x, y, g) = flow.Basis(q); return x * wx + y * wy + g * wg; }
        var far = V(new(-40, 0));
        Assert.Equal(1, far.Length, 0.01);
        var p = f.Sample(50);
        foreach (int i in new[] { 15, 30, 70, 85 })
        {
            var t = (p[i + 1] - p[i]).Unit; var q = P.Lerp(p[i], p[i + 1], 0.5) + new P(t.Y, -t.X) * 1e-5;
            Assert.True(Math.Abs(V(q).Unit.Dot(new(t.Y, -t.X))) < 0.01);
        }
        Assert.True(V(new(0.3, 0.1)).Length > 1.1);  // faster above
        Assert.True(V(new(0.3, -0.1)).Length < 1.0 + 0.1);
    }

    [Fact]
    public void Polar_files_round_trip()
    {
        var p = NeuralFoil.Fast.Sweep(Airfoil.Naca("2412")!, 2e5);
        var q = Polar.Parse(p.ToCsv(), "x");
        Assert.Equal(p.Points.Count, q.Points.Count); Assert.Equal(p.At(3.2).CL, q.At(3.2).CL, 1e-4);
        Assert.Throws<FormatException>(() => Polar.Parse("nothing here", "x"));
    }

    [Fact]
    public void Optimiser_lowers_drag_and_respects_limits()
    {
        var goal = new SectionGoal { MinThickness = 0.10, MaxThickness = 0.13 }; var start = Airfoil.Naca("2412")!;
        var best = Search.Optimize(start, goal, generations: 60);
        var r = Search.Rank([("a", start), ("b", best)], goal);
        Assert.Equal("b", r[0].Id); Assert.InRange(best.Stats.Thickness, 0.098, 0.132);
        double Cd(Airfoil f) { var p = NeuralFoil.Accurate.Sweep(f, goal.Re); return p.Points.MinBy(a => Math.Abs(a.CL - goal.CruiseCL))!.CD; }
        Assert.True(Cd(best) < Cd(start), $"{Cd(best)} vs {Cd(start)}"); // judged by the larger network, not the one it optimised on
    }

    [SkippableXfoilFact]
    public async Task Xfoil_runs()
    {
        var p = await Xfoil.SweepAsync(Xfoil.Find(Environment.GetEnvironmentVariable("XFOIL"))!, Airfoil.Naca("4412")!, 1e6, from: -2, to: 8, step: 1);
        Assert.True(p.Points.Count > 8); Assert.Equal(0.9137, p.At(4).CL, 0.01); Assert.Equal(1e6, p.Re);
    }
}

public sealed class SkippableXfoilFactAttribute : FactAttribute
{
    public SkippableXfoilFactAttribute() { if (Xfoil.Find(Environment.GetEnvironmentVariable("XFOIL")) == null) Skip = "XFOIL is not installed"; }
}
