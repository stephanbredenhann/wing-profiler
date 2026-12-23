using Clipper2Lib;

namespace WingProfiler.Core;

/// <summary>A 2D point. Millimetres in part space, fractions of chord in airfoil space.</summary>
public readonly record struct P(double X, double Y)
{
    public static P operator +(P a, P b) => new(a.X + b.X, a.Y + b.Y);
    public static P operator -(P a, P b) => new(a.X - b.X, a.Y - b.Y);
    public static P operator *(P a, double k) => new(a.X * k, a.Y * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double Dot(P b) => X * b.X + Y * b.Y;
    public double Cross(P b) => X * b.Y - Y * b.X;
    public P Unit => Length is var l && l > 1e-12 ? new(X / l, Y / l) : new(0, 0);
    public P Left => new(-Y, X);
    public static P Lerp(P a, P b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    // The generated ToString would follow Unit for ever.
    public override string ToString() => FormattableString.Invariant($"({X:0.####}, {Y:0.####})");

    /// <summary>Rotates counter-clockwise by <paramref name="deg"/> about <paramref name="c"/>.</summary>
    public P Rotate(double deg, P c = default)
    {
        var (s, k) = Math.SinCos(deg * Math.PI / 180);
        double x = X - c.X, y = Y - c.Y;
        return new(c.X + x * k - y * s, c.Y + x * s + y * k);
    }
}

public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public double W => X1 - X0;
    public double H => Y1 - Y0;
}

/// <summary>Polygon helpers. Boolean and offset work is done by Clipper2.</summary>
public static class Geo
{
    const int Digits = 5;              // 0.01 micron grid
    const double ArcTolerance = 0.002; // mm

    static PathsD ToD(IEnumerable<P[]> ps) => new(ps.Select(p => new PathD(p.Select(q => new PointD(q.X, q.Y)))));
    static List<P[]> FromD(PathsD ps) => ps.Select(p => p.Select(q => new P(q.x, q.y)).ToArray()).ToList();

    public static List<P[]> Union(IEnumerable<P[]> a, IEnumerable<P[]> b) => FromD(Clipper.BooleanOp(ClipType.Union, ToD(a), ToD(b), FillRule.NonZero, Digits));
    public static List<P[]> Subtract(IEnumerable<P[]> a, IEnumerable<P[]> b) => FromD(Clipper.BooleanOp(ClipType.Difference, ToD(a), ToD(b), FillRule.NonZero, Digits));
    public static List<P[]> Intersect(IEnumerable<P[]> a, IEnumerable<P[]> b) => FromD(Clipper.BooleanOp(ClipType.Intersection, ToD(a), ToD(b), FillRule.NonZero, Digits));

    /// <summary>Offsets closed polygons; positive grows. Outer rings must be CCW, holes CW.</summary>
    public static List<P[]> Offset(IEnumerable<P[]> a, double d, bool sharp = false) =>
        FromD(Clipper.InflatePaths(ToD(a), d, sharp ? JoinType.Miter : JoinType.Round, EndType.Polygon, 4, Digits, ArcTolerance));

    /// <summary>The band within <paramref name="d"/> of an open polyline.</summary>
    public static List<P[]> Stroke(IEnumerable<P[]> open, double d, bool roundEnds = true) =>
        FromD(Clipper.InflatePaths(ToD(open), d, JoinType.Round, roundEnds ? EndType.Round : EndType.Butt, 2, Digits, ArcTolerance));

    /// <summary>Splits a boolean result into separate pieces, each with its holes.</summary>
    public static List<(P[] Outer, List<P[]> Holes)> Pieces(List<P[]> rings)
    {
        var outers = rings.Where(r => Area(r) > 0).Select(r => (Outer: r, Holes: new List<P[]>())).ToList();
        foreach (var h in rings.Where(r => Area(r) < 0))
        {
            var home = outers.Where(o => Contains(o.Outer, h[0])).OrderBy(o => Area(o.Outer)).FirstOrDefault();
            home.Holes?.Add(h);
        }
        return outers;
    }

    /// <summary>Signed area: positive when counter-clockwise.</summary>
    public static double Area(IReadOnlyList<P> p)
    {
        double a = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) a += p[j].Cross(p[i]);
        return a / 2;
    }

    public static double Area(IEnumerable<P[]> rings) => rings.Sum(r => Area(r));

    public static double Length(IReadOnlyList<P> p, bool closed = false)
    {
        double l = closed && p.Count > 1 ? (p[0] - p[^1]).Length : 0;
        for (int i = 1; i < p.Count; i++) l += (p[i] - p[i - 1]).Length;
        return l;
    }

    public static bool Contains(IReadOnlyList<P> poly, P q)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if (poly[i].Y > q.Y != poly[j].Y > q.Y &&
                q.X < (poly[j].X - poly[i].X) * (q.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
        return inside;
    }

    public static Box Bounds(IEnumerable<P> p)
    {
        double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1;
        foreach (var q in p)
        {
            x0 = Math.Min(x0, q.X); x1 = Math.Max(x1, q.X);
            y0 = Math.Min(y0, q.Y); y1 = Math.Max(y1, q.Y);
        }
        return x0 > x1 ? default : new(x0, y0, x1, y1);
    }

    public static P[] Rect(double x0, double y0, double x1, double y1) => [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    public static P[] Circle(P c, double r, int n = 0)
    {
        if (n == 0) n = Math.Max(24, (int)Math.Ceiling(Math.PI / Math.Acos(Math.Max(0, 1 - ArcTolerance / Math.Max(r, 0.01)))));
        return Enumerable.Range(0, n).Select(i => c + new P(Math.Cos(2 * Math.PI * i / n), Math.Sin(2 * Math.PI * i / n)) * r).ToArray();
    }

    public static double DistanceToSegment(P q, P a, P b)
    {
        var d = b - a;
        double l2 = d.Dot(d), t = l2 < 1e-18 ? 0 : Math.Clamp((q - a).Dot(d) / l2, 0, 1);
        return (q - (a + d * t)).Length;
    }

    public static double Distance(P q, IReadOnlyList<P> line, bool closed = false)
    {
        double best = closed && line.Count > 1 ? DistanceToSegment(q, line[^1], line[0]) : line.Count == 1 ? (q - line[0]).Length : double.MaxValue;
        for (int i = 1; i < line.Count; i++) best = Math.Min(best, DistanceToSegment(q, line[i - 1], line[i]));
        return best;
    }

    /// <summary>Ramer-Douglas-Peucker: drops points that lie within <paramref name="tol"/> of the kept line.</summary>
    public static P[] Simplify(P[] p, double tol, bool closed = false)
    {
        if (p.Length < 4) return p;
        if (closed)
        {
            // Split at the point farthest from p[0], so the ring's two halves are simplified as open lines.
            int far = 0; double best = -1;
            for (int i = 1; i < p.Length; i++) if ((p[i] - p[0]).Length > best) { best = (p[i] - p[0]).Length; far = i; }
            var a = Simplify(p[..(far + 1)], tol);
            var b = Simplify([.. p[far..], p[0]], tol);
            return [.. a, .. b[1..^1]];
        }
        var keep = new bool[p.Length];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>([(0, p.Length - 1)]);
        while (stack.TryPop(out var s))
        {
            double max = tol; int at = -1;
            for (int i = s.Item1 + 1; i < s.Item2; i++)
                if (DistanceToSegment(p[i], p[s.Item1], p[s.Item2]) is var d && d > max) { max = d; at = i; }
            if (at < 0) continue;
            keep[at] = true;
            stack.Push((s.Item1, at)); stack.Push((at, s.Item2));
        }
        return p.Where((_, i) => keep[i]).ToArray();
    }

    /// <summary>Linear interpolation of y at x along a table with increasing x.</summary>
    public static double Interp(IReadOnlyList<double> xs, IReadOnlyList<double> ys, double x)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int lo = 0, hi = xs.Count - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (xs[m] <= x) lo = m; else hi = m; }
        double w = xs[hi] - xs[lo];
        return w < 1e-15 ? ys[lo] : ys[lo] + (ys[hi] - ys[lo]) * (x - xs[lo]) / w;
    }
}

/// <summary>Natural cubic spline through points, parameterised by chord length.</summary>
public sealed class Spline
{
    readonly double[] _s, _x, _y, _mx, _my;
    public double Length => _s[^1];
    public IReadOnlyList<double> Knots => _s;

    public Spline(P[] p)
    {
        int n = p.Length;
        _s = new double[n];
        for (int i = 1; i < n; i++) _s[i] = _s[i - 1] + (p[i] - p[i - 1]).Length;
        _x = p.Select(q => q.X).ToArray(); _y = p.Select(q => q.Y).ToArray();
        _mx = Moments(_x); _my = Moments(_y);
    }

    double[] Moments(double[] v)
    {
        int n = v.Length;
        double[] m = new double[n], c = new double[n], d = new double[n];
        for (int i = 1; i < n - 1; i++)
        {
            double h0 = _s[i] - _s[i - 1], h1 = _s[i + 1] - _s[i];
            double r = 6 * ((v[i + 1] - v[i]) / h1 - (v[i] - v[i - 1]) / h0);
            double k = 2 * (h0 + h1) - h0 * c[i - 1];
            c[i] = h1 / k; d[i] = (r - h0 * d[i - 1]) / k;
        }
        for (int i = n - 2; i > 0; i--) m[i] = d[i] - c[i] * m[i + 1];
        return m;
    }

    int Seg(double s)
    {
        int lo = 0, hi = _s.Length - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (_s[m] <= s) lo = m; else hi = m; }
        return lo;
    }

    public P At(double s)
    {
        int i = Seg(s); double h = _s[i + 1] - _s[i], a = (_s[i + 1] - s) / h, b = 1 - a;
        double F(double[] v, double[] m) => a * v[i] + b * v[i + 1] + ((a * a * a - a) * m[i] + (b * b * b - b) * m[i + 1]) * h * h / 6;
        return new(F(_x, _mx), F(_y, _my));
    }

    public P Tangent(double s)
    {
        int i = Seg(s); double h = _s[i + 1] - _s[i], a = (_s[i + 1] - s) / h, b = 1 - a;
        double F(double[] v, double[] m) => (v[i + 1] - v[i]) / h + ((1 - 3 * a * a) * m[i] + (3 * b * b - 1) * m[i + 1]) * h / 6;
        return new(F(_x, _mx), F(_y, _my));
    }
}
