using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace WingProfiler.Core;

/// <summary>
/// CST (Kulfan) shape: 8 weights per side, a nose term and the trailing-edge gap. This is what NeuralFoil reads.
/// Rotation (degrees), Origin and Chord say how the section was moved to put its nose at (0,0) and its tail at (1,0).
/// </summary>
public sealed record Kulfan(double[] Lower, double[] Upper, double Nose, double TeGap, double Rotation = 0, P Origin = default, double Chord = 1)
{
    static readonly double[] Binomial = [1, 7, 21, 35, 35, 21, 7, 1];

    static double Basis(int i, double x) => Math.Sqrt(x) * (1 - x) * Binomial[i] * Math.Pow(x, i) * Math.Pow(1 - x, 7 - i);

    public static Kulfan Fit(IReadOnlyList<P> pts)
    {
        // Same normalisation as AeroSandbox: nose = the given point farthest from the trailing edge.
        var te = P.Lerp(pts[0], pts[^1], 0.5);
        int le = 0;
        for (int i = 0; i < pts.Count; i++) if ((pts[i] - te).Length > (pts[le] - te).Length) le = i;
        double chord = (pts[le] - te).Length, rot = -Math.Atan2(te.Y - pts[le].Y, te.X - pts[le].X) * 180 / Math.PI;
        var origin = pts[le];
        var q = pts.Select(p => ((p - origin) * (1 / chord)).Rotate(rot)).ToArray();
        le = 0;
        for (int i = 0; i < q.Length; i++) if (q[i].X < q[le].X) le = i;

        double[] Solve(int cols)
        {
            var a = new double[q.Length, cols]; var b = new double[q.Length];
            for (int r = 0; r < q.Length; r++)
            {
                double x = Math.Clamp(q[r].X, 0, 1); bool up = r <= le;
                for (int i = 0; i < 8; i++) a[r, up ? 8 + i : i] = Basis(i, x);
                a[r, 16] = x * Math.Pow(1 - x, 8.5);
                if (cols > 17) a[r, 17] = up ? x / 2 : -x / 2;
                b[r] = q[r].Y;
            }
            return LeastSquares(a, b);
        }
        var w = Solve(18);
        double gap = w[17];
        if (gap < 0) { w = Solve(17); gap = 0; }
        return new(w[..8], w[8..16], w[16], gap, rot, origin, chord);
    }

    /// <summary>Householder QR. Columns with no information get weight zero.</summary>
    static double[] LeastSquares(double[,] a, double[] b)
    {
        int m = a.GetLength(0), n = a.GetLength(1);
        var x = new double[n]; var diag = new double[n];
        for (int k = 0; k < n && k < m; k++)
        {
            double norm = 0;
            for (int i = k; i < m; i++) norm += a[i, k] * a[i, k];
            norm = Math.Sqrt(norm);
            if (norm < 1e-10) continue;
            if (a[k, k] > 0) norm = -norm;
            diag[k] = norm; a[k, k] -= norm;
            double vv = 0;
            for (int i = k; i < m; i++) vv += a[i, k] * a[i, k];
            for (int j = k + 1; j <= n; j++)
            {
                double dot = 0;
                for (int i = k; i < m; i++) dot += a[i, k] * (j < n ? a[i, j] : b[i]);
                dot *= 2 / vv;
                for (int i = k; i < m; i++) if (j < n) a[i, j] -= dot * a[i, k]; else b[i] -= dot * a[i, k];
            }
        }
        for (int k = Math.Min(n, m) - 1; k >= 0; k--)
        {
            if (diag[k] == 0) continue;
            double s = b[k];
            for (int j = k + 1; j < n; j++) s -= a[k, j] * x[j];
            x[k] = s / diag[k];
        }
        return x;
    }

    public double Y(double x, bool upper)
    {
        x = Math.Clamp(x, 0, 1);
        var w = upper ? Upper : Lower;
        double y = Nose * x * Math.Pow(1 - x, 8.5) + (upper ? 1 : -1) * x * TeGap / 2;
        for (int i = 0; i < 8; i++) y += w[i] * Basis(i, x);
        return y;
    }

    public P[] ToPoints(int n = 80)
    {
        var x = Enumerable.Range(0, n + 1).Select(i => (1 - Math.Cos(Math.PI * i / n)) / 2).ToArray();
P Back(double v, bool upper) => new P(v, Y(v, upper)).Rotate(-Rotation) * Chord + Origin;
        return [.. x.Reverse().Select(v => Back(v, true)), .. x.Skip(1).Select(v => Back(v, false))];
    }
}

/// <summary>One operating point. Arrays hold 32 stations per side at x = (i + 0.5) / 32.</summary>
public sealed record Aero(double Alpha, double Re, double CL, double CD, double CM, double XtrTop, double XtrBottom, double Confidence)
{
    public double[] UpperUe { get; init; } = [];
    public double[] LowerUe { get; init; } = [];
    public double[] UpperTheta { get; init; } = [];
    public double[] LowerTheta { get; init; } = [];
    public double[] UpperH { get; init; } = [];
    public double[] LowerH { get; init; } = [];
    public double LD => CL / CD;
}

public sealed record Polar(string Label, double Re, double NCrit, IReadOnlyList<Aero> Points, string Source)
{
    public Aero? BestLD => Points.MaxBy(p => p.LD);
    public Aero? MaxCL => Points.MaxBy(p => p.CL);

    /// <summary>Interpolates over angle of attack; clamps at the ends.</summary>
    public Aero At(double alpha)
    {
        if (Points.Count == 0) return new(alpha, Re, 0, 0.02, 0, 1, 1, 0);
        int i = 1;
        while (i < Points.Count - 1 && Points[i].Alpha < alpha) i++;
        if (Points.Count == 1) return Points[0];
        var a = Points[i - 1]; var b = Points[i];
        double t = Math.Clamp((alpha - a.Alpha) / Math.Max(1e-9, b.Alpha - a.Alpha), 0, 1);
        double L(double u, double v) => u + (v - u) * t;
        return new(L(a.Alpha, b.Alpha), Re, L(a.CL, b.CL), L(a.CD, b.CD), L(a.CM, b.CM), L(a.XtrTop, b.XtrTop), L(a.XtrBottom, b.XtrBottom), L(a.Confidence, b.Confidence));
    }

    public string ToCsv() => "alpha,CL,CD,CM,Top_Xtr,Bot_Xtr,confidence\n" + string.Join("\n", Points.Select(p =>
        string.Create(CultureInfo.InvariantCulture, $"{p.Alpha:F3},{p.CL:F5},{p.CD:F6},{p.CM:F5},{p.XtrTop:F4},{p.XtrBottom:F4},{p.Confidence:F3}"))) + "\n";

    /// <summary>Reads XFOIL and XFLR5 polar files and CSV exports (airfoiltools.com, wind-tunnel tables).</summary>
    public static Polar Parse(string text, string label)
    {
        var pts = new List<Aero>(); int[] col = [0, 1, 2, -1]; double re = 0;
        foreach (var line in text.Split('\n'))
        {
            var f = line.Split([' ', '\t', ',', ';', '\r'], StringSplitOptions.RemoveEmptyEntries);
            int Find(params string[] names) => Array.FindIndex(f, c => names.Contains(c.Trim('"').ToLowerInvariant()));
            if (Find("alpha", "aoa") is >= 0 and var ia && Find("cl") is >= 0 and var il) { col = [ia, il, Find("cd"), Find("cm")]; continue; }
            if (line.Contains("Re =") && System.Text.RegularExpressions.Regex.Match(line, @"Re =\s*([\d.]+)\s*e\s*(\d+)") is { Success: true } m)
                re = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * Math.Pow(10, int.Parse(m.Groups[2].Value));
            double V(int c) => c >= 0 && c < f.Length && double.TryParse(f[c], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
            double a = V(col[0]), cl = V(col[1]), cd = V(col[2]), cm = V(col[3]);
            if (double.IsFinite(a) && double.IsFinite(cl) && double.IsFinite(cd) && cd > 0) pts.Add(new(a, re, cl, cd, double.IsNaN(cm) ? 0 : cm, 1, 1, 1));
        }
        if (pts.Count < 2) throw new FormatException("No polar table found. The file needs columns for alpha, CL and CD.");
        return new(label, re, 9, pts.OrderBy(p => p.Alpha).ToList(), "file");
    }
}

/// <summary>
/// C# evaluation of NeuralFoil (Peter Sharpe, MIT licence): a network trained on millions of XFOIL runs.
/// Weights are the originals. See https://github.com/peterdsharpe/NeuralFoil
/// </summary>
public sealed class NeuralFoil
{
    public static readonly NeuralFoil Fast = new("nn-medium.npz");
    public static readonly NeuralFoil Accurate = new("nn-xlarge.npz");

    const int In = 25, N = 32;
    readonly List<(float[] W, float[] B)> _layers = [];
    static readonly float[] Mean;
    static readonly double[] InvCov;

    static NeuralFoil()
    {
        var d = LoadNpz("scaled_input_distribution.npz");
        Mean = MemoryMarshal.Cast<byte, float>(d["mean_inputs_scaled"]).ToArray();
        InvCov = MemoryMarshal.Cast<byte, double>(d["inv_cov_inputs_scaled"]).ToArray();
    }

    NeuralFoil(string file)
    {
        var d = LoadNpz(file);
        for (int i = 0; d.ContainsKey($"net.{i}.weight"); i += 2)
            _layers.Add((MemoryMarshal.Cast<byte, float>(d[$"net.{i}.weight"]).ToArray(), MemoryMarshal.Cast<byte, float>(d[$"net.{i}.bias"]).ToArray()));
    }

    /// <summary>npz = a zip of .npy files; each is a short text header and then raw little-endian numbers in C order.</summary>
    static Dictionary<string, byte[]> LoadNpz(string file)
    {
        using var zip = new ZipArchive(typeof(NeuralFoil).Assembly.GetManifestResourceStream(file)!);
        return zip.Entries.ToDictionary(e => e.Name[..^4], e =>
        {
            using var s = e.Open(); var m = new MemoryStream(); s.CopyTo(m);
            var b = m.ToArray();
            return b[(10 + BitConverter.ToUInt16(b, 8))..];
        });
    }

    float[] Net(float[] x)
    {
        for (int l = 0; l < _layers.Count; l++)
        {
            var (w, b) = _layers[l];
            var y = new float[b.Length];
            for (int r = 0; r < y.Length; r++)
            {
                float v = Dot(w.AsSpan(r * x.Length, x.Length), x) + b[r];
                y[r] = l == _layers.Count - 1 ? v : v / (1 + MathF.Exp(-v)); // swish on hidden layers
            }
            x = y;
        }
        return x;
    }

    static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a); var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        var s = Vector<float>.Zero;
        for (int i = 0; i < va.Length; i++) s += va[i] * vb[i];
        float r = Vector.Sum(s);
        for (int i = va.Length * Vector<float>.Count; i < a.Length; i++) r += a[i] * b[i];
        return r;
    }

    static double Mahalanobis(float[] x)
    {
        double s = 0;
        for (int i = 0; i < In; i++)
            for (int j = 0; j < In; j++) s += (x[i] - Mean[i]) * InvCov[i * In + j] * (x[j] - Mean[j]);
        return s;
    }

    public Aero Analyze(Kulfan k, double alpha, double re, double nCrit = 9, double xtrTop = 1, double xtrBottom = 1)
    {
        double a = (alpha + k.Rotation) * Math.PI / 180;
        var x = new float[In];
        for (int i = 0; i < 8; i++) { x[i] = (float)k.Upper[i]; x[8 + i] = (float)k.Lower[i]; }
        x[16] = (float)k.Nose; x[17] = (float)(k.TeGap * 50);
        x[18] = (float)Math.Sin(2 * a); x[19] = (float)Math.Cos(a); x[20] = (float)(1 - Math.Cos(a) * Math.Cos(a));
        x[21] = (float)((Math.Log(re) - 12.5) / 3.5); x[22] = (float)((nCrit - 9) / 4.5);
        x[23] = (float)xtrTop; x[24] = (float)xtrBottom;

        // The network is evaluated for the section and for its mirror image, and the two are averaged.
        var f = (float[])x.Clone();
        for (int i = 0; i < 8; i++) { f[i] = -x[8 + i]; f[8 + i] = -x[i]; }
        f[16] = -x[16]; f[18] = -x[18]; f[23] = x[24]; f[24] = x[23];
        float[] y = Net(x), z = Net(f);
        double conf = (y[0] - Mahalanobis(x) / (2 * In) + z[0] - Mahalanobis(f) / (2 * In)) / 2;

        double Avg(int i, int j, double sign = 1) => (y[i] + sign * z[j]) / 2;
        double[] Row(int i, int j, double sign = 1) => Enumerable.Range(0, N).Select(n => Avg(6 + N * i + n, 6 + N * j + n, sign)).ToArray();
        double[] uu = Row(2, 5, -1), lu = Row(5, 2, -1);
        double[] Theta(double[] t, double[] ue) => t.Zip(ue, (v, u) => (Math.Pow(10, v) - 0.1) / (Math.Abs(u) * re)).ToArray();
        return new(alpha, re,
            Avg(1, 1, -1) / 2, Math.Exp((Avg(2, 2) - 2) * 2), Avg(3, 3, -1) / 20,
            Math.Clamp(Avg(4, 5), 0, 1), Math.Clamp(Avg(5, 4), 0, 1), 1 / (1 + Math.Exp(-conf)))
        {
            UpperUe = uu, LowerUe = lu,
            UpperTheta = Theta(Row(0, 3), uu), LowerTheta = Theta(Row(3, 0), lu),
            UpperH = Row(1, 4).Select(v => 2.6 * Math.Exp(v)).ToArray(), LowerH = Row(4, 1).Select(v => 2.6 * Math.Exp(v)).ToArray(),
        };
    }

    public Polar Sweep(Airfoil foil, double re, double nCrit = 9, double from = -8, double to = 16, double step = 0.5, double xtrTop = 1, double xtrBottom = 1)
    {
        var k = foil.Kulfan; int n = (int)Math.Round((to - from) / step) + 1;
        var pts = Enumerable.Range(0, n).AsParallel().AsOrdered().Select(i => Analyze(k, from + i * step, re, nCrit, xtrTop, xtrBottom)).ToList();
        return new(foil.Name, re, nCrit, pts, "NeuralFoil");
    }
}
