namespace WingProfiler.Core;

/// <summary>
/// Vortex lattice for the wing and a flat tail, solved together, so sweep, taper and downwash on the tail count.
/// Each wing strip is a flat plate at its own zero-lift angle, with the section's own moment, both from NeuralFoil.
/// Linear: it holds below the stall. The fuselage is not modelled.
/// </summary>
public sealed class Lattice
{
    readonly record struct Horseshoe(P A, P B, P Control, bool Tail) { public double Dy => B.Y - A.Y; public double X => (A.X + B.X) / 2; }

    /// <summary>One answer per unit of a cause: lift of the wing, lift of the tail, and moment about the root leading edge (nose up positive).</summary>
    public readonly record struct Effect(double Wing, double Tail, double Moment)
    {
        public double Lift => Wing + Tail;
        public double MomentAt(double x, double mac) => Moment + Lift * x / mac;
        public static Effect operator +(Effect a, Effect b) => new(a.Wing + b.Wing, a.Tail + b.Tail, a.Moment + b.Moment);
        public static Effect operator *(Effect a, double k) => new(a.Wing * k, a.Tail * k, a.Moment * k);
    }

    /// <summary>At zero angle, per radian of angle of attack, per radian of tail angle, and per unit of pitch rate / speed (1/m) about the balance point.</summary>
    public Effect Zero { get; }
    public Effect Alpha { get; }
    public Effect TailAngle { get; }
    public Effect Pitch { get; }
    /// <summary>Metres: mean chord, balance point and neutral point behind the root leading edge.</summary>
    public double Mac { get; }
    public double Cg { get; }
    public double Neutral => -Alpha.Moment / Alpha.Lift * Mac;
    public double Margin => (Neutral - Cg) / Mac;
    /// <summary>Roll rate per unit of airspeed (rad/m) at the set aileron throw. 0 without ailerons.</summary>
    public double RollPerSpeed { get; }

    public Lattice(Project p, int nx = 6, int ny = 18)
    {
        var w = p.Stats(); double half = p.HalfSpan, area = w.Area / 1e6, span = w.Span / 1000;
        Mac = w.Mac / 1000; Cg = w.CgX / 1000;
        var h = new List<Horseshoe>();
        void Surface(P[] nose, double[] chord, int n, bool tail)
        {
            for (int i = 0; i + 1 < nose.Length; i++)
                for (int k = 0; k < n; k++)
                {
                    P At(double along, double f) => P.Lerp(nose[i], nose[i + 1], along) + new P((chord[i] + (chord[i + 1] - chord[i]) * along) * (k + f) / n, 0);
                    h.Add(new(At(0, 0.25), At(1, 0.25), At(0.5, 0.75), tail));
                }
        }
        var ys = Enumerable.Range(0, ny + 1).Select(i => half * Math.Sin(Math.PI / 2 * i / ny)).ToArray(); var edge = ys.Select(p.At).ToArray();
        Surface([.. edge.Select(s => new P(s.LeX, p.Lift(s.Y).X) * 0.001)], [.. edge.Select(s => s.Chord / 1000)], nx, false);
        int wing = h.Count; var m = p.Model;
        if (m.TailSpan > 0 && m.TailChord > 0)
            Surface([.. Enumerable.Range(0, 9).Select(i => new P(m.TailBack, m.TailSpan / 2 * Math.Sin(Math.PI / 2 * i / 8)) * 0.001)], [.. Enumerable.Repeat(m.TailChord / 1000, 9)], 4, true);

        // Zero-lift angle and moment of each strip, from a straight line through the working range.
        var strip = Enumerable.Range(0, ny).AsParallel().AsOrdered().Select(i =>
        {
            var s = p.At((ys[i] + ys[i + 1]) / 2); double re = p.Flight.Re(s.Chord); var polar = NeuralFoil.Fast.Sweep(s.Foil, re, p.Flight.NCrit, -3, 5, 1).Points;
            double ma = polar.Average(q => q.Alpha), mc = polar.Average(q => q.CL), slope = polar.Sum(q => (q.Alpha - ma) * (q.CL - mc)) / polar.Sum(q => (q.Alpha - ma) * (q.Alpha - ma));
            double cm = polar.Average(q => q.CM), a0 = ma - mc / slope;
            // An aileron counts as the change of angle that gives the same section lift.
            var f = p.Structure.Surfaces.Where(q => PartMaker.Covers(p, q.From, q.To, s.Y)).OrderByDescending(q => q.To).FirstOrDefault(); double ail = 0;
            if (f != null && f == p.Structure.Surfaces.MaxBy(q => q.To) && m.AileronThrow > 0)
            {
                double t = f.To <= f.From ? 0 : (s.Y / half * 100 - f.From) / (f.To - f.From), hinge = (f.HingeRoot + (f.HingeTip - f.HingeRoot) * t) / 100;
                double Cl(double deg) => NeuralFoil.Fast.Analyze(s.Foil.WithFlap(hinge, deg).Kulfan, a0 + 3, re, p.Flight.NCrit).CL;
                ail = (Cl(m.AileronThrow) - Cl(-m.AileronThrow)) / 2 / slope;
            }
            double dy = (p.Lift(ys[i + 1]).X - p.Lift(ys[i]).X) / 1000, c = s.Chord / 1000;
            return (Angle: (s.Twist - a0) * Math.PI / 180, Moment: 2 * cm * c * c * dy / (area * Mac), Aileron: ail * Math.PI / 180);
        }).ToArray();

        // Wakes of one surface passing near another are smeared a little, or the answer would depend on how the strips line up.
        double core = Math.Pow(0.04 * span / 2, 2); int count = h.Count;
        double[,] Matrix(int sign, params Func<int, double>[] angle)
        {
            var a = new double[count, count + angle.Length];
            Parallel.For(0, count, i =>
            {
                var c = h[i].Control; var mirror = new P(c.X, -c.Y);
                for (int j = 0; j < count; j++) { double k = h[i].Tail != h[j].Tail ? core : 0; a[i, j] = Wash(h[j], c, k) + sign * Wash(h[j], mirror, k); }
                for (int k = 0; k < angle.Length; k++) a[i, count + k] = -angle[k](i);
            });
            PanelFlow.Eliminate(a); return a;
        }
        var sym = Matrix(1, i => i < wing ? strip[i / nx].Angle : 0, _ => 1, i => i < wing ? 0 : 1, i => h[i].Control.X - Cg);
        Effect Sum(int col)
        {
            double lw = 0, lt = 0, mo = 0;
            for (int i = 0; i < count; i++) { double l = 4 * sym[i, count + col] * h[i].Dy / area; if (i < wing) lw += l; else lt += l; mo -= l * h[i].X / Mac; }
            return new(lw, lt, mo);
        }
        Zero = Sum(0); Zero = Zero with { Moment = Zero.Moment + strip.Sum(s => s.Moment) }; Alpha = Sum(1); TailAngle = Sum(2); Pitch = Sum(3);

        if (strip.Any(s => s.Aileron != 0))
        {
            var anti = Matrix(-1, i => i < wing ? strip[i / nx].Aileron : 0, i => h[i].Control.Y);
            double Roll(int col) { double r = 0; for (int i = 0; i < count; i++) r += anti[i, count + col] * h[i].Dy * (h[i].A.Y + h[i].B.Y) / 2; return r; }
            RollPerSpeed = Roll(0) / Roll(1); // steady: the ailerons' push equals the damping
        }
    }

    /// <summary>Upward air speed at c from a horseshoe vortex of unit strength whose legs trail straight back.</summary>
    static double Wash(Horseshoe h, P c, double core)
    {
        double Leg(P s) { var d = c - s; return (1 + d.X / Math.Max(1e-12, d.Length)) * d.Y / (d.Y * d.Y + core); }
        P r1 = c - h.A, r2 = c - h.B, r0 = h.B - h.A; double cross = r1.X * r2.Y - r1.Y * r2.X;
        double bound = r0.Dot(r1.Unit - r2.Unit) * cross / (cross * cross + core * r0.Dot(r0) + 1e-18);
        return (Leg(h.B) - Leg(h.A) + bound) / (4 * Math.PI);
    }
}
