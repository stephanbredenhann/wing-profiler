using System.Globalization;
using System.IO.Compression;

namespace WingProfiler.Core;

public sealed record AirfoilStats(double Thickness, double ThicknessX, double Camber, double CamberX, double LeRadius, double TeGap, double TeAngle);

/// <summary>
/// An airfoil with unit chord: foremost point at x = 0, trailing-edge midpoint at (1,0).
/// Points run in Selig order: upper trailing edge, leading edge, lower trailing edge.
/// </summary>
public sealed class Airfoil
{
    public string Name { get; init; }
    public P[] Points { get; }
    readonly Spline _spline;
    readonly double _sLe;
    AirfoilStats? _stats;
    P[]? _sampled;
    Kulfan? _kulfan;

    /// <param name="straighten">For files from elsewhere. A section changed here keeps its frame, or a flap past 12 degrees would tilt it.</param>
    public Airfoil(string name, IEnumerable<P> raw, bool straighten = false)
    {
        Name = name;
        var p = new List<P>();
        foreach (var q in raw)
        {
            if (!double.IsFinite(q.X) || !double.IsFinite(q.Y)) throw new FormatException($"{name}: a coordinate is not a number.");
            if (p.Count == 0 || (q - p[^1]).Length > 1e-7) p.Add(q);
        }
        if (p.Count < 7) throw new FormatException($"{name}: needs at least 7 distinct points.");
        if (Geo.Area(p) < 0) p.Reverse();

        // Keep the angle the file was drawn at, as XFOIL does, so published polars line up. Only straighten
        // outlines that are clearly tilted (more than 3 degrees between nose, tail and the x axis).
        var te = P.Lerp(p[0], p[^1], 0.5);
        var le = p.MaxBy(q => (q - te).Length);
        double tilt = Math.Atan2(te.Y - le.Y, te.X - le.X) * 180 / Math.PI;
        if (straighten && Math.Abs(tilt) > 3) p = p.Select(q => q.Rotate(-tilt)).ToList();

        var sp = new Spline([.. p]);
        double s = Foremost(sp), nose = sp.At(s).X;
        te = P.Lerp(p[0], p[^1], 0.5);
        double chord = te.X - nose;
        if (chord < 1e-6) throw new FormatException($"{name}: chord is zero.");
        Points = p.Select(q => new P((q.X - nose) / chord, (q.Y - te.Y) / chord)).ToArray();
        _spline = new Spline(Points);
        _sLe = s / chord;
    }

    /// <summary>Spline position of the smallest x.</summary>
    static double Foremost(Spline sp)
    {
        int best = 0;
        for (int i = 0; i < sp.Knots.Count; i++) if (sp.At(sp.Knots[i]).X < sp.At(sp.Knots[best]).X) best = i;
        double a = sp.Knots[Math.Max(0, best - 1)], b = sp.Knots[Math.Min(sp.Knots.Count - 1, best + 1)];
        for (int i = 0; i < 60; i++) // ternary search inside the two neighbouring segments
        {
            double m1 = a + (b - a) / 3, m2 = b - (b - a) / 3;
            if (sp.At(m1).X > sp.At(m2).X) a = m1; else b = m2;
        }
        return (a + b) / 2;
    }

    /// <summary>
    /// 2n+1 points with the leading edge exactly at index n. Index i is the same relative surface position on
    /// every airfoil, which is what lets two airfoils be blended and two wire ends stay in step.
    /// </summary>
    public P[] Sample(int n = 100)
    {
        if (n == 100 && _sampled != null) return _sampled;
        var r = new P[2 * n + 1];
        for (int i = 0; i <= n; i++)
        {
            double f = (1 - Math.Cos(Math.PI * i / n)) / 2;
            r[i] = _spline.At(_sLe * f);
            r[n + i] = _spline.At(_sLe + (_spline.Length - _sLe) * f);
        }
        if (n == 100) _sampled = r;
        return r;
    }

    public Kulfan Kulfan => _kulfan ??= Kulfan.Fit(Points.Length >= 60 ? Points : Sample());

    /// <summary>Upper and lower surface heights at a chord fraction.</summary>
    public (double Upper, double Lower) At(double x)
    {
        var p = Sample();
        return (Side(p, x, true), Side(p, x, false));
    }

    /// <summary>Surface height at x for a Selig-ordered point list with an odd count and the leading edge in the middle.</summary>
    public static double Side(IReadOnlyList<P> p, double x, bool upper)
    {
        int n = p.Count / 2, step = upper ? -1 : 1;
        for (int i = n; i != (upper ? 0 : p.Count - 1); i += step)
        {
            var a = p[i]; var b = p[i + step];
            if (b.X >= x && b.X > a.X) return a.X >= x ? a.Y : a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
        }
        return p[upper ? 0 : ^1].Y;
    }

    static double[] CosX(int n) => Enumerable.Range(0, n + 1).Select(i => (1 - Math.Cos(Math.PI * i / n)) / 2).ToArray();

    public AirfoilStats Stats => _stats ??= ComputeStats();

    AirfoilStats ComputeStats()
    {
        double t = 0, tx = 0, c = 0, cx = 0;
        for (int i = 1; i < 200; i++)
        {
            double x = i / 200.0; var (u, l) = At(x);
            if (u - l > t) { t = u - l; tx = x; }
            if (Math.Abs(u + l) / 2 > Math.Abs(c)) { c = (u + l) / 2; cx = x; }
        }
        // Nose radius from the circle through three points around the leading edge.
        double h = _spline.Length * 0.004;
        P a = _spline.At(_sLe - h), b = _spline.At(_sLe), d = _spline.At(_sLe + h);
        double cross = Math.Abs((b - a).Cross(d - a));
        double radius = cross < 1e-12 ? 0 : (b - a).Length * (d - b).Length * (d - a).Length / (2 * cross);
        var (u9, l9) = At(0.9);
        double angle = (Math.Atan2(u9 - Points[0].Y, 0.1) - Math.Atan2(l9 - Points[^1].Y, 0.1)) * 180 / Math.PI;
        return new(t, tx, c, cx, radius, (Points[0] - Points[^1]).Length, angle);
    }

    // ---- Shape edits -------------------------------------------------------------------------------------------

    static Airfoil FromCamberThickness(string name, Func<double, double> camber, Func<double, double> thickness, int n = 80)
    {
        var x = CosX(n);
        var up = x.Reverse().Select(v => new P(v, camber(v) + thickness(v) / 2));
        var lo = x.Skip(1).Select(v => new P(v, camber(v) - thickness(v) / 2));
        return new Airfoil(name, up.Concat(lo));
    }

    double CamberAt(double x) { var (u, l) = At(x); return (u + l) / 2; }
    double ThicknessAt(double x) { var (u, l) = At(x); return u - l; }

    /// <summary>Changes thickness, camber and their positions (fractions of chord). Null keeps a value.</summary>
    public Airfoil Reshape(double? thickness = null, double? thicknessX = null, double? camber = null, double? camberX = null)
    {
        var s = Stats;
        double kt = thickness is { } t ? t / s.Thickness : 1;
        // A symmetric section has no camber line to scale, so give it a parabolic one.
        bool flat = Math.Abs(s.Camber) < 1e-4;
        double kc = camber is { } c && !flat ? c / s.Camber : 1, add = flat ? camber ?? 0 : 0;
        // Quadratic x-warp: keeps both ends fixed and the nose round, and stays monotonic while |a| < 1.
        static Func<double, double> Warp(double from, double? to)
        {
            if (to is not { } n) return x => x;
            double a = Math.Clamp((from - n) / (n * (1 - n)), -0.9, 0.9);
            return x => x + a * x * (1 - x);
        }
        var wt = Warp(s.ThicknessX, thicknessX); var wc = Warp(flat ? 0.5 : s.CamberX, camberX);
        return FromCamberThickness(Name, x => kc * CamberAt(wc(x)) + add * 4 * wc(x) * (1 - wc(x)), x => kt * ThicknessAt(wt(x)));
    }

    /// <summary>Sets the trailing-edge gap (fraction of chord), blended into the rear of the section as XFOIL's TGAP does.</summary>
    public Airfoil WithTeGap(double gap, double blend = 0.5)
    {
        double d = gap - Stats.TeGap;
        double Add(double x) => x <= 0 ? 0 : d * x * Math.Exp(-(1 - x) / x * (1 / blend - 1));
        return FromCamberThickness(Name, CamberAt, x => Math.Max(0, ThicknessAt(x) + Add(x)));
    }

    /// <summary>Deflects a plain flap. Positive is trailing edge down.</summary>
    public Airfoil WithFlap(double hingeX, double deg)
    {
        double k = Math.Tan(deg * Math.PI / 180);
        const double r = 0.01; // rounds the corner so the panel and CST fits stay well behaved
        double Drop(double x) => k * (Math.Sqrt((x - hingeX) * (x - hingeX) + r * r) + x - hingeX) / 2;
        return new Airfoil(Name, Sample().Select(p => new P(p.X, p.Y - Drop(p.X))));
    }

    public static Airfoil Blend(Airfoil a, Airfoil b, double t, string? name = null)
    {
        if (t <= 0 || ReferenceEquals(a, b)) return a;
        if (t >= 1) return b;
        return new Airfoil(name ?? $"{a.Name} / {b.Name} {t:P0}", a.Sample().Zip(b.Sample(), (p, q) => P.Lerp(p, q, t)));
    }

    /// <summary>Camber line of one section wrapped with the thickness of another.</summary>
    public static Airfoil CamberOfThicknessOf(Airfoil camber, Airfoil thickness, string name) => FromCamberThickness(name, camber.CamberAt, thickness.ThicknessAt);

    public static Airfoil UpperOfLowerOf(Airfoil upper, Airfoil lower, string name) =>
        new(name, upper.Sample()[..101].Concat(lower.Sample()[101..]));

    /// <summary>Removes digitising noise by refitting the outline with a 16-weight CST curve.</summary>
    public Airfoil Smooth() => new(Name, Kulfan.ToPoints(80));

    /// <summary>Largest distance between the outline and its smooth CST fit, as a fraction of chord.</summary>
    public double Roughness()
    {
        var fit = Kulfan.ToPoints(150);
        return Points.Max(p => Geo.Distance(p, fit));
    }

    public Airfoil Rename(string name) => new(name, Points);

    // ---- Generators and files ----------------------------------------------------------------------------------

    /// <summary>NACA 4-digit (2412) or 5-digit (23012) section, or null when the code is neither.</summary>
    public static Airfoil? Naca(string code)
    {
        code = code.Trim().ToUpperInvariant().Replace("NACA", "").Trim();
        if (code.Length is not (4 or 5) || !code.All(char.IsAsciiDigit)) return null;
        double t = int.Parse(code[^2..]) / 100.0;
        if (t == 0) return null;
        Func<double, (double Y, double Slope)> camber;
        if (code.Length == 4)
        {
            double m = (code[0] - '0') / 100.0, q = (code[1] - '0') / 10.0;
            if (m == 0 || q == 0) camber = _ => (0, 0);
            else camber = x => x < q
                ? (m / (q * q) * (2 * q * x - x * x), 2 * m / (q * q) * (q - x))
                : (m / ((1 - q) * (1 - q)) * (1 - 2 * q + 2 * q * x - x * x), 2 * m / ((1 - q) * (1 - q)) * (q - x));
        }
        else
        {
            if (code[2] != '0') return null; // reflexed 5-digit sections are not generated
            double cl = (code[0] - '0') * 0.15, q = (code[1] - '0') * 0.05;
            if (q is <= 0 or > 0.25) return null;
            double r = q; // solve r(1 - sqrt(r/3)) = q
            for (int i = 0; i < 50; i++) r = q / (1 - Math.Sqrt(r / 3));
            double qq = (3 * r - 7 * r * r + 8 * r * r * r - 4 * r * r * r * r) / Math.Sqrt(r * (1 - r)) - 1.5 * (1 - 2 * r) * (Math.PI / 2 - Math.Asin(1 - 2 * r));
            double k = 6 * cl / qq;
            camber = x => x < r
                ? (k / 6 * (x * x * x - 3 * r * x * x + r * r * (3 - r) * x), k / 6 * (3 * x * x - 6 * r * x + r * r * (3 - r)))
                : (k * r * r * r / 6 * (1 - x), -k * r * r * r / 6);
        }
        P Pt(double x, int side)
        {
            double yt = 5 * t * (0.2969 * Math.Sqrt(x) - 0.1260 * x - 0.3516 * x * x + 0.2843 * x * x * x - 0.1015 * x * x * x * x);
            var (yc, dy) = camber(x); double th = Math.Atan(dy);
            return new(x - side * yt * Math.Sin(th), yc + side * yt * Math.Cos(th));
        }
        var xs = CosX(100);
        return new Airfoil("NACA " + code, xs.Reverse().Select(x => Pt(x, 1)).Concat(xs.Skip(1).Select(x => Pt(x, -1))));
    }

    /// <summary>Reads Selig and Lednicer .dat files and .cor files (percent or unit chord).</summary>
    public static Airfoil Parse(string text, string fallbackName, bool straighten = true)
    {
        string? name = null;
        var pts = new List<P>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;
            var parts = line.Split([' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && Num(parts[0], out var x) && Num(parts[1], out var y)) pts.Add(new(x, y));
            else if (pts.Count == 0) name ??= line;
        }
        if (pts.Count > 2 && pts[0].X >= 2 && pts[0].Y >= 2 && (int)pts[0].X + (int)pts[0].Y is var n && n == pts.Count - 1)
        {
            // Lednicer: point counts, then upper surface nose to tail, then lower surface nose to tail.
            int up = (int)pts[0].X;
            var u = pts.GetRange(1, up); u.Reverse();
            pts = [.. u, .. pts.GetRange(1 + up, n - up)];
        }
        if (pts.Count < 7) throw new FormatException($"{fallbackName}: no airfoil coordinates found.");
        var b = Geo.Bounds(pts);
        if (Math.Min(pts[0].X, pts[^1].X) < b.X0 + 0.7 * b.W) throw new FormatException($"{fallbackName}: the outline must start and end at the trailing edge.");
        return new Airfoil(string.IsNullOrWhiteSpace(name) ? fallbackName : name.Trim(), pts, straighten);

        static bool Num(string s, out double v) => double.TryParse(s.Trim('(', ')'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    public string ToDat() => Name + "\n" + string.Join("\n", Points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.X,10:F6} {p.Y,10:F6}"))) + "\n";
}

/// <summary>The bundled UIUC database plus the user's own .dat files.</summary>
public static class Library
{
    public static List<(string Id, Airfoil Foil)> LoadBundled()
    {
        using var zip = new ZipArchive(typeof(Library).Assembly.GetManifestResourceStream("uiuc.zip")!);
        var texts = zip.Entries.Where(e => e.Name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)).Select(e =>
        {
            using var r = new StreamReader(e.Open(), System.Text.Encoding.Latin1);
            return (Id: Path.GetFileNameWithoutExtension(e.Name), Text: r.ReadToEnd());
        }).ToList();
        return texts.AsParallel().AsOrdered().Select(t => (t.Id, Foil: Try(t.Text, t.Id, true))).Where(t => t.Foil != null).Select(t => (t.Id, t.Foil!)).ToList();
    }

    public static List<(string Id, Airfoil Foil)> LoadFolder(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dat" or ".cor" or ".txt")
            .Select(f => (Id: Path.GetFileNameWithoutExtension(f), Foil: Try(File.ReadAllText(f), Path.GetFileNameWithoutExtension(f), false)))
            .Where(t => t.Foil != null).Select(t => (t.Id, t.Foil!)).ToList();

    static Airfoil? Try(string text, string id, bool straighten)
    {
        try { return Airfoil.Parse(text, id, straighten); }
        catch (FormatException) { return null; } // multi-element sections and broken files are left out of the list
    }
}
