namespace WingProfiler.Core;

/// <param name="Y">Fraction of the half span.</param>
/// <param name="Moment">Bending moment, N m, at the design load.</param>
/// <param name="Use">Share of the spar's strength in use at the design load.</param>
/// <param name="Bend">Upward deflection, mm, at the design load.</param>
public sealed record Strength(double[] Y, double[] Moment, double[] Shear, double[] Use, double[] Bend)
{
    public double Worst => Use.Max();
    public double WorstAt => Y[Array.IndexOf(Use, Worst)];
}

public readonly record struct Trim(double Alpha, double TailAngle, double Speed);

/// <summary>One instant of a glide. Angles in degrees, distances in metres.</summary>
public readonly record struct Frame(double T, double X, double H, double Speed, double Pitch, double Alpha);

/// <summary>The whole model in flight: balance, spar strength, launch and power. Estimates for design choices, not proof of safety.</summary>
public sealed class Sim
{
    const double G = 9.80665, Rad = Math.PI / 180;
    readonly Project _p; readonly double _q1, _s, _weight; // dynamic pressure at 1 m/s, area in m2, weight in N
    public WingStats Wing { get; }
    public WingPolar Polar { get; }
    public Lattice Lattice { get; }
    public double StallSpeed => Math.Sqrt(_weight / (_q1 * _s * Polar.Stall.CL));

    public Sim(Project p)
    {
        _p = p; Wing = p.Stats(); Polar = LiftingLine.Solve(p, from: -8, to: 18); Lattice = new(p);
        _q1 = 0.5 * p.Flight.Density; _s = Wing.Area / 1e6; _weight = p.Flight.MassG / 1000 * G;
    }

    /// <summary>Handbook figures: stiffness in MPa and the weaker of tension and compression along the grain or fibre, MPa.</summary>
    public static (double E, double Strength) Of(Material m) => m switch
    {
        Material.Balsa => (3400, 14.9), Material.Basswood => (10100, 32.6), Material.Spruce => (10800, 38.7), Material.Plywood => (9000, 40),
        Material.Glass => (38000, 400), Material.Carbon => (120000, 600), _ => (69000, 240),
    };

    // ---- Strength ----

    /// <summary>Spars only. Strips are taken to work together, which needs shear webs between them. Sheeting and joints are not counted.</summary>
    public Strength Strength(int n = 80)
    {
        double half = _p.HalfSpan, dy = half / n; var y = Enumerable.Range(0, n + 1).Select(i => i * dy).ToArray();
        // The highest loads come at the stall angle, so that is the spread of lift used.
        var load = y.Select(v => Lerp(Polar.Y, Polar.Stall.LocalCl, v / half) * Lerp(Polar.Y, Polar.Chord, v / half)).ToArray();
        double sum = 0; for (int i = 0; i < n; i++) sum += (load[i] + load[i + 1]) / 2 * dy;
        double k = _p.Model.DesignG * _weight / 2 / sum; double[] shear = new double[n + 1], mo = new double[n + 1], bend = new double[n + 1];
        for (int i = n - 1; i >= 0; i--) { shear[i] = shear[i + 1] + k * (load[i] + load[i + 1]) / 2 * dy; mo[i] = mo[i + 1] + (shear[i] + shear[i + 1]) / 2 * dy; } // N mm
        var beam = y.AsParallel().AsOrdered().Select(v => Beam(_p, _p.At(v))).ToArray(); double slope = 0;
        for (int i = 1; i <= n; i++)
        {
            double Curve(int j) => mo[j] < 1e-9 ? 0 : mo[j] / Math.Max(1e-9, beam[j].EI);
            double step = (Curve(i - 1) + Curve(i)) / 2 * dy;
            bend[i] = bend[i - 1] + (slope + step / 2) * dy; slope += step;
        }
        // The last few percent of the span carry almost nothing, so a spar that stops short of the tip is fine.
        var use = mo.Select((v, i) => v < 0.005 * mo[0] ? 0 : beam[i].EI <= 0 ? double.PositiveInfinity : v * beam[i].Peak / beam[i].EI).ToArray();
        return new(y.Select(v => v / half).ToArray(), mo.Select(v => v / 1000).ToArray(), shear, use, bend);
    }

    /// <summary>Bending stiffness, N mm2, and the largest of stiffness x distance / strength over the parts, mm.</summary>
    internal static (double EI, double Peak) Beam(Project p, Station r)
    {
        var bits = new List<(double Area, double Own, double Z, double Reach, Material M)>(); var o = r.Outline();
        foreach (var s in p.Structure.Spars.Where(q => PartMaker.Covers(p, q.From, q.To, r.Y)))
        {
            double x = PartMaker.SparX(p, s, r); if (x <= 0 || x >= r.Chord) continue;
            double b = s.Width, top = Airfoil.Side(o, x, true) - PartMaker.SkinOver(p, r, x, b / 2, true), low = Airfoil.Side(o, x, false) + PartMaker.SkinOver(p, r, x, b / 2, false); if (top <= low) continue;
            void Block(double z0, double z1) { double h = z1 - z0; if (h > 0) bits.Add((b * h, b * h * h * h / 12, (z0 + z1) / 2, h / 2, s.Material)); }
            if (s.Kind is SparKind.TopStrip or SparKind.TopAndBottom) Block(top - s.Height, top);
            if (s.Kind is SparKind.BottomStrip or SparKind.TopAndBottom) Block(low, low + s.Height);
            if (s.Kind == SparKind.FullHeight) Block(low, top);
            if (s.Kind == SparKind.SlottedWeb) Block(low, (low + top) / 2); // what is left at a rib slot
            if (s.Kind == SparKind.Tube) { double R = b / 2, i = Math.Max(0, R - s.Wall); bits.Add((Math.PI * (R * R - i * i), Math.PI / 4 * (R * R * R * R - i * i * i * i), (top + low) / 2 + s.Offset, R, s.Material)); }
        }
        if (bits.Count == 0) return (0, 0);
        double ea = bits.Sum(q => Of(q.M).E * q.Area), axis = bits.Sum(q => Of(q.M).E * q.Area * q.Z) / ea;
        return (bits.Sum(q => Of(q.M).E * (q.Own + q.Area * (q.Z - axis) * (q.Z - axis))), bits.Max(q => Of(q.M).E / Of(q.M).Strength * (Math.Abs(q.Z - axis) + q.Reach)));
    }

    /// <summary>Load, in g, from flying at a speed into a rising gust, both m/s. Sharp-edged, so on the high side, but never more than the wing can lift before it stalls.</summary>
    public double GustG(double speed, double gust) => Math.Min(1 + _q1 * speed * _s * Lattice.Alpha.Lift * gust / _weight, _q1 * (speed * speed + gust * gust) * _s * Polar.Stall.CL / _weight);

    // ---- Balance and glide ----

    /// <summary>Lift and drag of the wing at any angle. Past the calculated range it fades into a flat plate.</summary>
    (double CL, double CD) WingAt(double deg)
    {
        var q = Polar.Points; double a = Math.Clamp(deg, q[0].Alpha, q[^1].Alpha), f = (a - q[0].Alpha) / (q[1].Alpha - q[0].Alpha); int i = Math.Min((int)f, q.Count - 2); f -= i;
        double cl = q[i].CL + (q[i + 1].CL - q[i].CL) * f, cd = q[i].CD + (q[i + 1].CD - q[i].CD) * f, t = Math.Min(1, Math.Abs(deg - a) / 10), s = Math.Sin(deg * Rad);
        return (cl + (Math.Sin(2 * deg * Rad) - cl) * t, cd + (1.8 * s * s + 0.02 - cd) * t);
    }

    double Cm(double deg, double tail, double pitchRate = 0) => (Lattice.Zero + Lattice.Alpha * (deg * Rad) + Lattice.TailAngle * (tail * Rad) + Lattice.Pitch * pitchRate).MomentAt(Lattice.Cg, Lattice.Mac);
    double TailLift(double deg, double tail, double pitchRate = 0) => Math.Clamp((Lattice.Zero + Lattice.Alpha * (deg * Rad) + Lattice.TailAngle * (tail * Rad) + Lattice.Pitch * pitchRate).Tail, -0.9 * TailShare, 0.9 * TailShare);
    double TailShare => _p.Model.TailSpan * _p.Model.TailChord / Wing.Area;

    /// <summary>CM about the balance point against angle of attack, with the tail set for cruise.</summary>
    public List<P> MomentCurve() { double t = TrimAt(_p.Flight.Speed)?.TailAngle ?? 0; return Enumerable.Range(-4, 17).Select(a => new P(a, Cm(a, t))).ToList(); }

    /// <summary>Angle and tail setting for steady flight at a speed. Without a tail the balance point sets the speed. Null if it cannot fly so.</summary>
    public Trim? TrimAt(double speed)
    {
        double lo = Polar.Points[0].Alpha, hi = Polar.Stall.Alpha;
        if (Lattice.TailAngle.Lift == 0)
        {
            double a = -Cm(0, 0) / (Cm(1, 0) - Cm(0, 0)), cl = WingAt(a).CL;
            return Lattice.Margin > 0 && a > lo && a <= hi && cl > 0.02 ? new(a, 0, Math.Sqrt(_weight / (_q1 * _s * cl))) : null;
        }
        double need = _weight / (_q1 * speed * speed * _s), per = Cm(0, 1) - Cm(0, 0);
        double Tail(double a) => -Cm(a, 0) / per;
        double Over(double a) => WingAt(a).CL + TailLift(a, Tail(a)) - need;
        if (Over(lo) > 0 || Over(hi) < 0) return null;
        for (int i = 0; i < 50; i++) { double m = (lo + hi) / 2; if (Over(m) > 0) hi = m; else lo = m; }
        return new(lo, Tail(lo), speed);
    }

    /// <summary>Motor off, tail fixed at its cruise setting, until the ground or a minute has passed.</summary>
    public List<Frame> Launch()
    {
        var m = _p.Model; if (TrimAt(_p.Flight.Speed) is not { } trim) return [];
        double mass = _weight / G, g = m.LaunchAngle * Rad, dt = 0.01;
        // shortcut: pitch inertia is guessed from the tail length, ask for it if anyone measures theirs.
        double ky = m.TailSpan > 0 ? Math.Max(0.35 * Math.Abs(m.TailBack / 1000 - Lattice.Cg), 0.3 * Lattice.Mac) : 0.5 * Lattice.Mac, inertia = mass * ky * ky;
        double[] s = [0, m.LaunchHeight, m.LaunchSpeed * Math.Cos(g), m.LaunchSpeed * Math.Sin(g), g + trim.Alpha * Rad, 0]; // x, h, vx, vh, pitch, pitch rate
        double Attack(double[] q) => Math.IEEERemainder(q[4] - Math.Atan2(q[3], q[2]), 2 * Math.PI) / Rad;
        double[] Rate(double[] q)
        {
            double v = Math.Max(0.3, Math.Sqrt(q[2] * q[2] + q[3] * q[3])), a = Attack(q), d = _q1 * v * v * _s, turn = q[5] / v, held = Math.Clamp(a, -25, 25);
            var (cl, cd) = WingAt(a); double lift = d * (cl + TailLift(held, trim.TailAngle, turn)), drag = d * (cd + _p.Flight.RestCD), c = q[2] / v, n = q[3] / v;
            return [q[2], q[3], (-drag * c - lift * n) / mass, (-drag * n + lift * c) / mass - G, q[5], d * Lattice.Mac * Cm(held, trim.TailAngle, turn) / inertia];
        }
        double[] Step(double[] q, double[] r, double h) => q.Zip(r, (a, b) => a + b * h).ToArray();
        var path = new List<Frame>();
        for (int i = 0; ; i++)
        {
            if (i % 5 == 0 || s[1] <= 0) path.Add(new(i * dt, s[0], Math.Max(0, s[1]), Math.Sqrt(s[2] * s[2] + s[3] * s[3]), s[4] / Rad, Attack(s)));
            if (s[1] <= 0 || i >= 6000 || !s.All(double.IsFinite)) return path;
            var k1 = Rate(s); var k2 = Rate(Step(s, k1, dt / 2)); var k3 = Rate(Step(s, k2, dt / 2)); var k4 = Rate(Step(s, k3, dt));
            s = s.Select((v, j) => v + dt / 6 * (k1[j] + 2 * k2[j] + 2 * k3[j] + k4[j])).ToArray();
        }
    }

    // ---- Power ----

    /// <summary>Drag power in level flight, W, at the airspeeds the wing can hold.</summary>
    public List<P> DragPower() => Enumerable.Range(0, 241).Select(i => WingAt(Polar.Points[0].Alpha + (Polar.Stall.Alpha - Polar.Points[0].Alpha) * i / 240)).Where(q => q.CL > 0.02).Select(q => { double v = Math.Sqrt(_weight / (_q1 * _s * q.CL)); return new P(v, _weight * (q.CD + _p.Flight.RestCD) / q.CL * v); }).OrderBy(q => q.X).ToList();

    /// <summary>Highest speed at which the drag power does not exceed what the motor gives. 0 if there is none.</summary>
    public double TopSpeed(List<P> need, double watts)
    {
        int i = need.FindLastIndex(q => q.Y <= watts); if (i < 0) return 0; if (i == need.Count - 1) return need[i].X;
        return P.Lerp(need[i], need[i + 1], (watts - need[i].Y) / (need[i + 1].Y - need[i].Y)).X;
    }

    static double Lerp(double[] x, double[] y, double at)
    {
        if (at <= x[0]) return y[0]; if (at >= x[^1]) return y[^1] * Math.Sqrt(Math.Max(0, (1 - at) / (1 - x[^1]))); // lift falls to nothing at the tip
        int i = Array.FindIndex(x, v => v > at); return y[i - 1] + (y[i] - y[i - 1]) * (at - x[i - 1]) / (x[i] - x[i - 1]);
    }
}
