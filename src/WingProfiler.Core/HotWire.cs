using System.Text;

namespace WingProfiler.Core;

/// <summary>How the controller reads F when four axes move together.</summary>
public enum FeedMode
{
    /// <summary>G93: each line says how long it takes. Exact on every controller that supports it (LinuxCNC, FluidNC, grbl).</summary>
    InverseTime,
    /// <summary>G94 where F covers the combined four-axis distance (grbl forks).</summary>
    AllAxes,
    /// <summary>G94 where F covers the X and Y distance only (LinuxCNC, Mach3).</summary>
    XyDistance,
}

/// <summary>Settings for a 4-axis hot-wire foam cutter.</summary>
public sealed class HotWire
{
    /// <summary>Distance between the two towers, mm.</summary>
    public double Towers { get; set; } = 1000;
    public double TravelX { get; set; } = 500;
    public double TravelY { get; set; } = 250;
    /// <summary>From the X/Y tower to the near face of the block, mm.</summary>
    public double BlockGap { get; set; } = 150;
    /// <summary>From the wire's home position to the block, mm.</summary>
    public double BlockX { get; set; } = 60;
    /// <summary>Height of the underside of the block above wire home, mm.</summary>
    public double BlockY { get; set; } = 10;
    public double BlockThickness { get; set; } = 50;
    /// <summary>Foam left in front of and behind the panel, mm.</summary>
    public double Margin { get; set; } = 10;
    /// <summary>Speed of the faster wire end inside the foam, mm/min.</summary>
    public double Feed { get; set; } = 300;
    public double TravelFeed { get; set; } = 800;
    public double MaxFeed { get; set; } = 1500;
    /// <summary>Width of foam melted at KerfFeed, mm.</summary>
    public double Kerf { get; set; } = 1.2;
    public double KerfFeed { get; set; } = 300;
    /// <summary>How strongly kerf grows as the wire slows: kerf = Kerf * (KerfFeed / speed) ^ this. Measure it with the test cut.</summary>
    public double KerfPower { get; set; } = 0.5;
    /// <summary>Wire heat as an S word. 0 = heat is set by hand.</summary>
    public double Heat { get; set; }
    public double WarmUp { get; set; } = 5;
    public Controller Controller { get; set; }
    public string Axes { get; set; } = "XYUV";
    public FeedMode FeedMode { get; set; } = FeedMode.InverseTime;
    /// <summary>Foam removed for sheeting, mm.</summary>
    public double SkinTop { get; set; }
    public double SkinBottom { get; set; }
    /// <summary>Foam cut away square for a wooden leading or trailing edge, mm.</summary>
    public double CutLe { get; set; }
    public double CutTe { get; set; }
    public bool CutSpars { get; set; } = true;
    /// <summary>Extra places to divide the foam, mm from the root, for example "250 600". The wing itself does not change.</summary>
    public string Cuts { get; set; } = "";
    public string Header { get; set; } = "";
    public string Footer { get; set; } = "";
}

/// <summary>Near = the block face on the X/Y tower side. Outlines are the finished foam core in machine coordinates.</summary>
public sealed record HotWireJob(string GCode, List<GMove> Moves, P[] NearCore, P[] FarCore, Box Block, double PanelLength, double NearKerf, double FarKerf, Check Check, double Minutes)
{
    public CoreShape? Shape { get; init; }
}

/// <summary>The core part-way between its ends, where a straight wire can only cut a straight line. Wing coordinates, before kerf.</summary>
/// <param name="At">Distance from the root, mm.</param>
/// <param name="Off">Largest distance from the design, mm.</param>
public sealed record CoreShape(double At, double Off, P[] Want, P[] Cut);

/// <summary>Drawing for setting up the machine, seen from above. Kind 0 is the machine, 1 the block, 2 the core, 3 a dimension, 4 the size on an upright one.</summary>
public sealed record SetupDrawing(List<(P[] Line, int Kind)> Lines, List<(P At, string Text, double Align, int Kind)> Labels);

public static class HotWireCam
{
    /// <param name="mirror">False: the panel's inboard end faces the X/Y tower. True: the outboard end does, which makes the other wing half.</param>
    public static HotWireJob Generate(Project p, int panel, bool mirror)
    {
        var m = p.HotWire; var chk = Check.New(); var panels = p.Problems().Count == 0 ? p.FoamPanels() : [(0, 0)]; panel = Math.Clamp(panel, 0, panels.Count - 1); var (y0, y1) = panels[panel]; double len = y1 - y0;
        HotWireJob Fail(string e) { chk.Errors.Add(e); return new("", [], [], [], default, len, 0, 0, chk, 0); }
        if (p.Problems() is { Count: > 0 } pr) return Fail(pr[0]);
        if (!Axes(m)) return Fail("Axis names must be four different letters, for example XYUV or XYZA.");
        if (!(m.Feed > 0 && m.TravelFeed > 0 && m.KerfFeed > 0 && m.MaxFeed > 0 && m.Kerf >= 0)) return Fail("Speeds must be above zero and kerf cannot be negative.");
        if (m.BlockGap < 0 || m.BlockGap + len > m.Towers) return Fail($"The {len:0} mm panel does not fit between the towers with a {m.BlockGap:0} mm gap.");

        Station ra = p.At(y0), rb = p.At(y1); // on a section, At() gives the outboard panel, whose values are the same at that point
        var root = Core(p, ra, rb, true, chk); var tip = Core(p, ra, rb, false, chk);
        if (!chk.Ok) return new("", [], [], [], default, len, 0, 0, chk, 0);
        var shape = new[] { 0.25, 0.5, 0.75 }.Select(f => Between(p, ra, rb, root.Line, tip.Line, f)).MaxBy(q => q.Off)!;
        if (shape.Off > ShapeLimit) chk.Warnings.Add($"Between its ends the core is up to {shape.Off:0.0} mm off the design, because the wire is straight. Split the panel.");

        // Machine X runs from the trailing edge forwards, because the wire enters at the trailing edge.
        var all = root.Line.Concat(tip.Line).ToList(); var box = Geo.Bounds(all);
        double skin = Math.Max(m.SkinTop, m.SkinBottom), blockL = box.W + 2 * m.Margin;
        double x1 = m.BlockX + m.Margin + box.X1, yc = m.BlockY + m.BlockThickness / 2 - (box.Y0 + box.Y1) / 2;
        P Place(P q) => new(x1 - q.X, q.Y + yc);
        var block = new Box(m.BlockX, m.BlockY, m.BlockX + blockL, m.BlockY + m.BlockThickness);
        if (box.H + 2 * skin + 4 > m.BlockThickness) chk.Errors.Add($"The block is too thin: the panel needs at least {box.H + 2 * skin + 4:0} mm.");

        // Where one end moves slower than the other it melts more foam and needs a larger offset. That is decided for each
        // smooth stretch: a skin that tapers 2:1 is cut at two speeds, the floor of a spar slot of constant width at one.
        P[] coreA = root.Line.Select(Place).ToArray(), coreB = tip.Line.Select(Place).ToArray();
        double z0 = m.BlockGap, z1 = m.BlockGap + len; int count = coreA.Length; double[] ka = new double[count], kb = new double[count];
        for (int from = 1, i = 1; i < count; i++)
        {
            if (i < count - 1 && !Corner(coreA, i) && !Corner(coreB, i)) continue;
            double min = 0, sa = 0, sb = 0;
            for (int k = from; k <= i; k++) { P da = coreA[k] - coreA[k - 1], db = coreB[k] - coreB[k - 1]; min += Minutes(m, da, db, mirror ? z1 : z0, mirror ? z0 : z1); sa += da.Length; sb += db.Length; }
            for (int k = from; k <= i; k++) (ka[k], kb[k]) = (KerfAt(m, sa / min), KerfAt(m, sb / min));
            from = i + 1;
        }
        List<P> oa = OffsetLine(coreA, ka, 0.5, true), ob = OffsetLine(coreB, kb, 0.5, true);
        double Mean(P[] c, double[] k) => Enumerable.Range(1, count - 1).Sum(i => (c[i] - c[i - 1]).Length * k[i]) / Math.Max(1e-9, Geo.Length(c));
        double ma = Mean(coreA, ka), mb = Mean(coreB, kb);
        if (Math.Max(ma, mb) > 2 * m.Kerf + 1e-9) chk.Warnings.Add("One end moves so slowly that it melts more than twice the measured kerf. Split the panel or use less taper.");

        P[] Wire(List<P> o, List<(int At, P Centre, double R)> tubes)
        {
            var w = new List<P>(); double kerf = KerfAt(m, m.Feed); // a tube is as large at both ends, so both run at full speed
            for (int i = 0; i < o.Count; i++)
            {
                w.Add(o[i]);
                foreach (var (at, ctr, rad) in tubes.Where(t => t.At == i))
                {
                    var q = Place(ctr); var dir = (o[i] - q).Unit; double a0 = Math.Atan2(dir.Y, dir.X), rr = Math.Max(0.05, rad - kerf / 2);
                    for (int k = 0; k <= 48; k++) w.Add(q + new P(Math.Cos(a0 + 2 * Math.PI * k / 48), Math.Sin(a0 + 2 * Math.PI * k / 48)) * rr);
                    w.Add(o[i]);
                }
            }
            double lead = Math.Max(0, m.BlockX - 5);
            return [new(0, 0), new(0, w[0].Y), new(lead, w[0].Y), .. w, new(lead, w[^1].Y), new(0, w[^1].Y), new(0, 0)];
        }
        P[] wa = Wire(oa, root.Tubes), wb = Wire(ob, tip.Tubes);
        var (near, far, kn, kf) = mirror ? (wb, wa, mb, ma) : (wa, wb, ma, mb);

        P Tower(int i, double z) => near[i] + (far[i] - near[i]) * ((z - z0) / (z1 - z0));
        var b = new StringBuilder(); void L(string s) => b.Append(s).Append('\n');
        string N(double v) => GCode.N(v);
        void Say(string s) => L(GCode.Comment(m.Controller, s));
        Say($"Wing Profiler - {GCode.Safe(p.Name)} - panel {panel + 1} {(mirror ? "outboard" : "inboard")} end at the {m.Axes[..2]} tower");
        Say($"Block {N(blockL)} x {N(len)} x {N(m.BlockThickness)} mm, trailing edge towards home");
        Say($"Block starts {N(m.BlockX)} mm from wire home, {N(m.BlockY)} mm up, {N(m.BlockGap)} mm from the {m.Axes[..2]} tower");
        Say($"Kerf {N(kn)} mm near, {N(kf)} mm far. Towers {N(m.Towers)} mm apart");
        Say($"Units: mm and {(m.FeedMode == FeedMode.InverseTime ? "1/min, G93" : "mm/min")}");
        GCode.Start(b, m.Controller); GCode.Custom(b, m.Header);
        if (m.Heat > 0) { L($"M3 S{N(m.Heat)}"); GCode.Dwell(b, m.Controller, m.WarmUp, chk); }
        if (m.FeedMode == FeedMode.InverseTime) L("G93");
        P ta = default, tb = default; double fastest = 0;
        for (int i = 1; i < near.Length; i++)
        {
            P a = Tower(i, 0), c = Tower(i, m.Towers); bool cut = i > 3 && i < near.Length - 2 || i == 3;
            double da = (a - ta).Length, dc = (c - tb).Length;
            if (Math.Max(da, dc) < 5e-4) continue;
            double min = cut ? Minutes(m, near[i] - near[i - 1], far[i] - far[i - 1], z0, z1) : Math.Max(da, dc) / Math.Min(m.TravelFeed, m.MaxFeed);
            if (cut) fastest = Math.Max(fastest, Math.Max(da, dc) / (Math.Max((near[i] - near[i - 1]).Length, (far[i] - far[i - 1]).Length) / m.Feed + 1e-12));
            double f = m.FeedMode == FeedMode.InverseTime ? 1 / min : GCode.FeedLength(m.Axes, a.X - ta.X, a.Y - ta.Y, c.X - tb.X, c.Y - tb.Y, 0, m.FeedMode) / min;
            L($"G1 {m.Axes[0]}{N(a.X)} {m.Axes[1]}{N(a.Y)} {m.Axes[2]}{N(c.X)} {m.Axes[3]}{N(c.Y)} F{N(f)}");
            (ta, tb) = (a, c);
        }
        if (m.FeedMode == FeedMode.InverseTime) L("G94");
        if (m.Heat > 0) L("M5");
        GCode.Custom(b, m.Footer); GCode.End(b, m.Controller);

        if (NoG93(m)) chk.Errors.Add(NeedsG94);
        if (fastest > m.MaxFeed) chk.Warnings.Add($"A tower would need {fastest:0} mm/min. It is held to {m.MaxFeed:0}, and the wider kerf there is allowed for.");
        // Beyond the small end the profile keeps shrinking; past zero it would come out inside out.
        int nose = Enumerable.Range(0, near.Length).MaxBy(i => near[i].X);
        foreach (double z in new[] { 0, m.Towers })
            if ((Tower(nose, z) - Tower(3, z)).X < 0.05 * Math.Max((near[nose] - near[3]).X, (far[nose] - far[3]).X)) chk.Errors.Add("One tower would run backwards: the panel tapers to a point before the tower. Move the block closer to the tower at the small end.");
        var code = b.ToString();
        var (nc, fc) = mirror ? (coreB, coreA) : (coreA, coreB);
        List<GMove> moves;
        try { moves = GCode.Read(code, m.Axes, m.FeedMode); } catch (FormatException e) { return Fail(e.Message); }
        var slitA = root.Tubes.Select(t => (coreA[t.At], Place(t.Centre), t.R)).ToArray(); var slitB = tip.Tubes.Select(t => (coreB[t.At], Place(t.Centre), t.R)).ToArray();
        Verify(m, moves, nc, fc, mirror ? slitB : slitA, mirror ? slitA : slitB, z0, z1, block, chk);
        return new(code, moves, nc, fc, block, len, kn, kf, chk, moves.Sum(q => q.Seconds) / 60) { Shape = shape };
    }

    /// <summary>Difference from the design, mm, that is worth another cut.</summary>
    public const double ShapeLimit = 0.3;

    static CoreShape Between(Project p, Station ra, Station rb, List<P> a, List<P> b, double f)
    {
        var s = p.At(ra.Y + (rb.Y - ra.Y) * f); var want = Core(p, ra, rb, true, Check.New(), s).Line; var cut = a.Zip(b, (u, v) => P.Lerp(u, v, f)).ToArray();
        return new(s.Y, want.Count == 0 ? 0 : want.Max(q => Geo.Distance(q, cut)), [.. want], cut);
    }

    /// <summary>Fewest extra cuts with which every core fits between the towers and keeps its shape. Other problems stay for the checks to report. Null if six pieces are not enough.</summary>
    public static string? SuggestCuts(Project p)
    {
        var y = p.Sections.Select(s => s.Y).ToList(); var cuts = new List<double>(); var q = Project.FromJson(p.ToJson());
        foreach (var (a, b) in y.Zip(y.Skip(1)))
        {
            bool Good(int n)
            {
                var mine = Enumerable.Range(1, n - 1).Select(i => Math.Round(a + (b - a) * i / n, 1)).ToList(); q.HotWire.Cuts = string.Join(' ', mine.Select(GCode.N)); var panels = q.FoamPanels();
                if (!Enumerable.Range(0, panels.Count).Where(i => panels[i].From >= a - 1e-6 && panels[i].To <= b + 1e-6).SelectMany(i => new[] { (i, false), (i, true) }).AsParallel().All(t => Generate(q, t.i, t.Item2) is { Shape.Off: <= ShapeLimit })) return false;
                cuts.AddRange(mine); return true;
            }
            if (!Enumerable.Range(1, 6).Where(n => (b - a) / n >= 20).Any(Good)) return null;
        }
        return string.Join(' ', cuts.Select(GCode.N));
    }

    /// <summary>Angle from square, degrees, at which the ends of a core are trimmed so that two panels share the bend between them.</summary>
    public static (double Inner, double Outer) Bevels(Project p, int panel)
    {
        var (a, b) = p.FoamPanels()[panel];
        double At(double y) { int i = p.Sections.FindIndex(s => Math.Abs(s.Y - y) < 1e-6); return i < 0 || i == p.Sections.Count - 1 ? 0 : i == 0 ? p.Sections[0].Dihedral : (p.Sections[i].Dihedral - p.Sections[i - 1].Dihedral) / 2; }
        return (At(a), At(b));
    }

    public static SetupDrawing Setup(Project p, HotWireJob j, bool mirror)
    {
        var h = p.HotWire; var b = j.Block; double z0 = h.BlockGap, z1 = z0 + j.PanelLength, deep = Math.Max(b.X1, 1) + 40, step = Math.Max(h.Towers, deep) * 0.035; var lines = new List<(P[], int)>(); var text = new List<(P, string, double, int)>();
        P[] Closed(params P[] q) => [.. q, q[0]]; Box n = Geo.Bounds(j.NearCore), f = Geo.Bounds(j.FarCore); string near = mirror ? "OUTER END" : "INNER END", far = mirror ? "INNER END" : "OUTER END";
        lines.Add(([new(0, step), new(0, -deep)], 0)); lines.Add(([new(h.Towers, step), new(h.Towers, -deep)], 0)); lines.Add(([new(0, 0), new(h.Towers, 0)], 0));
        lines.Add((Closed(new(z0, -b.X0), new(z1, -b.X0), new(z1, -b.X1), new(z0, -b.X1)), 1)); lines.Add((Closed(new(z0, -n.X0), new(z0, -n.X1), new(z1, -f.X1), new(z1, -f.X0)), 2));
        void Size(P a, P c, string s) { var u = (c - a).Unit * (step * 0.35); lines.Add(([a, c], 3)); foreach (var (q, d) in new[] { (a, u), (c, u * -1) }) lines.Add(([q + d + d.Left * 0.4, q, q + d - d.Left * 0.4], 3)); text.Add(a.X == c.X ? (P.Lerp(a, c, 0.5) + new P(step * 0.4, 0), s, 0, 4) : (P.Lerp(a, c, 0.5), s, 0.5, 3)); }
        double low = -b.X1 - step; Size(new(0, low), new(z0, low), $"{z0:0.#} mm"); Size(new(z0, low), new(z1, low), $"{j.PanelLength:0.#} mm"); Size(new(z1, low), new(h.Towers, low), $"{h.Towers - z1:0.#} mm");
        double side = z1 + step * 0.8; Size(new(side, 0), new(side, -b.X0), $"{b.X0:0.#} mm"); Size(new(side, -b.X0), new(side, -b.X1), $"{b.W:0.#} mm");
        text.Add((new(z0 + step * 0.4, -(n.X0 * 0.65 + n.X1 * 0.35)), near, 0, 2)); text.Add((new(z1 - step * 0.4, -(f.X0 * 0.35 + f.X1 * 0.65)), far, 1, 2));
        text.Add((new((z0 + z1) / 2, -(n.X0 + f.X0) / 2 - step), "TRAILING EDGE", 0.5, 2)); text.Add((new((z0 + z1) / 2, -(n.X1 + f.X1) / 2 + step), "LEADING EDGE", 0.5, 2));
        text.Add((new(0, step * 1.5), h.Axes[..2] + " tower", 0, 0)); text.Add((new(h.Towers, step * 1.5), h.Axes[2..] + " tower", 1, 0)); text.Add((new(h.Towers / 2, step * 0.6), "wire home", 0.5, 0));
        return new(lines, text);
    }

    const string NeedsG94 = "Marlin has no G93. Set Feed words to one of the G94 choices.";
    static bool NoG93(HotWire m) => m.Controller == Controller.Marlin && m.FeedMode == FeedMode.InverseTime;

    static bool Axes(HotWire m) => m.Axes.Length == 4 && m.Axes.Distinct().Count() == 4 && m.Axes.All(c => "XYZABCUVW".Contains(c));

    /// <summary>Width of foam melted by wire moving at this speed. Limited to three times the measured width, where the rule no longer holds.</summary>
    static double KerfAt(HotWire m, double speed) => m.Kerf * Math.Min(3, Math.Pow(m.KerfFeed / Math.Max(speed, 1e-6), m.KerfPower));

    /// <summary>True where the outline turns by more than about 30 degrees.</summary>
    static bool Corner(IReadOnlyList<P> s, int i) => (s[i] - s[i - 1]).Unit.Dot((s[i + 1] - s[i]).Unit) < 0.87;

    /// <summary>Time for one cutting step: the faster wire end keeps the feed, unless a tower would exceed its top speed.</summary>
    static double Minutes(HotWire m, P da, P db, double za, double zb)
    {
        P At(double z) => da + (db - da) * ((z - za) / (zb - za));
        return Math.Max(1e-9, Math.Max(Math.Max(da.Length, db.Length) / m.Feed, Math.Max(At(0).Length, At(m.Towers).Length) / m.MaxFeed));
    }

    /// <summary>
    /// The finished core outline of one end, from the upper trailing edge around the nose. Both ends are built from the same
    /// list of pieces with the same number of points, so point i is the same feature at both ends and the wire stays in step.
    /// </summary>
    static (List<P> Line, List<(int At, P Centre, double R)> Tubes) Core(Project p, Station ra, Station rb, bool inboard, Check chk, Station? between = null)
    {
        var m = p.HotWire; var r = between ?? (inboard ? ra : rb); var o = r.Outline(); int nose = o.Length / 2; double c = r.Chord;
        double x0 = m.CutLe, x1 = c - m.CutTe;
        if (x1 - x0 < c * 0.2) { chk.Errors.Add("The leading and trailing-edge cuts leave too little foam."); return ([], []); }
        P[] top = Shift(o[..(nose + 1)], m.SkinTop), low = Shift(o[nose..], m.SkinBottom); // upper runs tail to nose
        if (Math.Max(m.SkinTop, m.SkinBottom) > r.Foil.Stats.LeRadius * c && m.CutLe <= 0) chk.Warnings.Add("The sheeting is thicker than the nose radius. Use a separate leading edge.");
        var line = new List<P>(); var tubes = new List<(int, P, double)>();
        var spars = m.CutSpars ? p.Structure.Spars.Where(s => s.Kind is SparKind.TopStrip or SparKind.BottomStrip or SparKind.TopAndBottom or SparKind.Tube
            && ra.Y >= p.HalfSpan * s.From / 100 - 1 && rb.Y <= p.HalfSpan * s.To / 100 + 1).ToList() : [];
        if (m.CutSpars && p.Structure.Spars.Any(s => !spars.Contains(s) && s.Kind is not (SparKind.SlottedWeb or SparKind.FullHeight or SparKind.BoxHole)) && inboard) chk.Warnings.Add("A spar that ends inside this panel is not cut. Add a wing section where the spar stops.");

        void Side(P[] s, bool upper)
        {
            // Work in increasing distance along the cut: tail to nose on top, nose to tail below.
            double from = upper ? x1 : x0, to = upper ? x0 : x1; int dir = upper ? -1 : 1;
            var stops = spars.Where(q => q.Kind == SparKind.TopAndBottom || q.Kind == (upper ? SparKind.TopStrip : SparKind.BottomStrip) || (!upper && q.Kind == SparKind.Tube))
                .Select(q => (Spar: q, X: PartMaker.SparX(p, q, r), Order: PartMaker.SparX(p, q, ra))).OrderBy(q => q.Order * dir).ToList();
            if (stops.Zip(stops.Skip(1)).Any(z => (z.Second.X - z.First.X) * dir <= 0)) { chk.Errors.Add("Two spars cross inside this panel. The wire cannot cut both."); return; }
            double at = from;
            foreach (var (q, x, _) in stops)
            {
                double w = q.Kind == SparKind.Tube ? 0 : (q.Width + p.Structure.Clearance) / 2;
                if (x - w < x0 + 1 || x + w > x1 - 1) { chk.Errors.Add("A spar slot is outside the foam core."); return; }
                Run(s, at, x - dir * w, 60);
                if (q.Kind == SparKind.Tube)
                {
                    double mid = (Y(o[..(nose + 1)], x) + Y(o[nose..], x)) / 2 + q.Offset;
                    tubes.Add((line.Count - 1, World(new(x, mid)), (q.Width + p.Structure.Clearance) / 2)); at = x;
                }
                else
                {
                    if (q.Kind == SparKind.TopAndBottom && upper && Y(top, x) - Y(low, x) - 2 * q.Height - p.Structure.Clearance is var web && web < 2) { if (web < 0.5) { chk.Errors.Add($"The top and bottom spar slots meet at the {(inboard ? "inboard" : "outboard")} end."); return; } chk.Warnings.Add($"Only {web:0.0} mm of foam is left between the spar slots at the {(inboard ? "inboard" : "outboard")} end."); }
                    double d = (upper ? -1 : 1) * (q.Height + p.Structure.Clearance / 2), y = Y(s, x);
                    line.Add(World(new(x - dir * w, y + d))); line.Add(World(new(x + dir * w, y + d)));
                    at = x + dir * w; line.Add(World(new(at, Y(s, at))));
                }
            }
            Run(s, at, to, 160);
        }

        void Run(P[] s, double a, double b, int n)
        {
            var part = Clip(s, Math.Min(a, b), Math.Max(a, b)); var cum = new double[part.Length];
            for (int i = 1; i < part.Length; i++) cum[i] = cum[i - 1] + (part[i] - part[i - 1]).Length;
            var xs = part.Select(q => q.X).ToArray(); var ys = part.Select(q => q.Y).ToArray();
            for (int i = line.Count == 0 ? 0 : 1; i <= n; i++)
            {
                double d = cum[^1] * (1 - Math.Cos(Math.PI * i / n)) / 2;
                line.Add(World(new(Geo.Interp(cum, xs, d), Geo.Interp(cum, ys, d))));
            }
        }
        P World(P q) { var w = r.ToWing(q); return new(w.X + r.LeX, w.Y); }
        Side(top, true);
        if (x0 > 0) line.Add(World(new(x0, Y(low, x0)))); // square front face for a wooden leading edge
        Side(low, false);
        string end = inboard ? "inboard" : "outboard";
        foreach (var (_, ctr, rad) in tubes)
        {
            double skin = Geo.Distance(ctr, line) - rad;
            if (skin < 0.3) chk.Errors.Add($"The tube hole breaks through the surface at the {end} end."); else if (skin < 1.5) chk.Warnings.Add($"Only {skin:0.0} mm of foam is left beside the tube at the {end} end.");
        }
        // Cut up the back face as well, or the core stays joined to the waste behind it.
        double Gap(Station q) => q.Foil.Stats.TeGap * q.Chord;
        if (line.Count > 0 && (m.CutTe > 0 || Math.Min(Gap(ra), Gap(rb)) > 0.5)) line.Add(line[0]);
        return (line, tubes);
    }

    static double Y(P[] s, double x)
    {
        for (int i = 1; i < s.Length; i++)
            if ((s[i - 1].X - x) * (s[i].X - x) <= 0 && Math.Abs(s[i].X - s[i - 1].X) > 1e-12) return s[i - 1].Y + (s[i].Y - s[i - 1].Y) * (x - s[i - 1].X) / (s[i].X - s[i - 1].X);
        return x > Math.Max(s[0].X, s[^1].X) ? (s[0].X > s[^1].X ? s[0].Y : s[^1].Y) : (s[0].X > s[^1].X ? s[^1].Y : s[0].Y);
    }

    static P[] Clip(P[] s, double a, double b)
    {
        bool rising = s[^1].X > s[0].X; double lo = s.Min(q => q.X), hi = s.Max(q => q.X);
        var mid = s.Where(q => (q.X > a + 1e-9 || a <= lo + 1e-9) && (q.X < b - 1e-9 || b >= hi - 1e-9)).ToList();
        if (a > lo + 1e-9) mid.Insert(rising ? 0 : mid.Count, new(a, Y(s, a)));
        if (b < hi - 1e-9) mid.Insert(rising ? mid.Count : 0, new(b, Y(s, b)));
        return [.. mid];
    }

    static P[] Shift(P[] s, double inward) => inward <= 0 ? s : OffsetLine(s, Enumerable.Repeat(-inward, s.Length).ToArray(), 1, false).ToArray();

    /// <summary>
    /// Moves a core outline outwards, keeping its point count, with mitred corners. Segment i ends at point i and moves by
    /// d[i] * scale. The outside is on the right of an outline that runs from the upper tail around the nose, and on the left
    /// once X has been mirrored for the machine. An outline that ends where it began is treated as a loop.
    /// </summary>
    static List<P> OffsetLine(IReadOnlyList<P> s, double[] d, double scale, bool mirrored)
    {
        var r = new List<P>(s.Count); double sign = mirrored ? 1 : -1; int n = s.Count; bool loop = (s[0] - s[n - 1]).Length < 1e-7; bool Same(int k, int i) => (s[k] - s[i]).Length < 1e-7;
        for (int i = 0; i < n; i++)
        {
            int a = i, b = i;
            while (a >= 0 && Same(a, i)) a--; if (a < 0 && loop) { a = n - 1; while (a > 0 && Same(a, i)) a--; }
            while (b < n && Same(b, i)) b++; if (b >= n && loop) { b = 0; while (b < n - 1 && Same(b, i)) b++; }
            if (a < 0 && b >= n) { r.Add(s[i]); continue; }
            P v = b < n ? (s[b] - s[i]).Unit : default, u = a >= 0 ? (s[i] - s[a]).Unit : v; if (b >= n) v = u;
            double du = scale * (a >= 0 ? d[a + 1] : d[b]), dv = scale * (b < n ? d[b] : d[a + 1]); P nu = u.Left * sign, nv = v.Left * sign, q;
            if (Math.Abs(u.Cross(v)) < 0.05 && u.Dot(v) > 0) q = (nu + nv).Unit * ((du + dv) / 2);
            else if (Math.Abs(u.Cross(v)) < 1e-6) q = nu * du;
            else q = nu * du + u * ((dv - du * nu.Dot(nv)) / u.Dot(nv)); // where the two moved edges meet
            double far = Math.Max(Math.Abs(du), Math.Abs(dv)) / 0.35; if (q.Length > far) q = q.Unit * far;
            r.Add(s[i] + q);
        }
        return r;
    }

    /// <summary>Both towers must stay inside their travel, and never move at full speed with a hot wire.</summary>
    static void Travel(HotWire m, List<GMove> moves, Check chk)
    {
        var a = Geo.Bounds(moves.Select(q => q.A1)); var b = Geo.Bounds(moves.Select(q => q.B1));
        foreach (var (t, name) in new[] { (a, m.Axes[..2]), (b, m.Axes[2..]) })
            if (t.X0 < -0.01 || t.Y0 < -0.01 || t.X1 > m.TravelX || t.Y1 > m.TravelY)
                chk.Errors.Add($"The {name} tower would go to {(t.X0 < -0.01 ? t.X0 : t.X1):0.0}, {(t.Y0 < -0.01 ? t.Y0 : t.Y1):0.0} mm. Its travel is 0 to {m.TravelX:0} and 0 to {m.TravelY:0}."
                    + (t.X0 < -0.01 ? $" Set the block at least {Math.Ceiling(-t.X0):0} mm further from wire home." : ""));
        if (moves.Any(q => q.Rapid)) chk.Errors.Add("The file has a fast move with the wire on.");
    }

    internal static void Verify(HotWire m, List<GMove> moves, P[] near, P[] far, (P Slit, P Centre, double R)[] nearTubes, (P Slit, P Centre, double R)[] farTubes, double z0, double z1, Box block, Check chk)
    {
        Travel(m, moves, chk);
        double stretch = moves.Max(q => Math.Sqrt(m.Towers * m.Towers + Math.Pow((q.A1 - q.B1).Length, 2))) - m.Towers;
        if (stretch > 15) chk.Warnings.Add($"The wire must pay out {stretch:0} mm. Check that the tensioner has that much travel.");

        // Rebuild where the wire crosses each face of the block, and how fast, and compare what that melts with the wanted core.
        P Face(GMove q, double z) => q.A1 + (q.B1 - q.A1) * (z / m.Towers);
        double worst = 0;
        foreach (var (core, tubes, z) in new[] { (near, nearTubes, z0), (far, farTubes, z1) })
        {
            var wire = moves.Select(q => Face(q, z)).ToArray(); double kerf = m.Kerf;
            // Melting follows the speed over a few millimetres, not over one tiny move, but a corner starts afresh.
            var half = new double[wire.Length]; double tail = core.Min(q => q.X) - 2 * m.Kerf; bool Joins(int k, int at) => Math.Min(wire[k - 1].X, wire[k].X) > tail && !Corner(wire, at); // the run-in through waste has its own speed
            for (int i = 1; i < wire.Length; i++)
            {
                int lo = i, hi = i;
                double dist = (wire[i] - wire[i - 1]).Length, sec = moves[i].Seconds;
                for (bool more = true; more && dist < 6;)
                {
                    more = false;
                    if (lo > 1 && Joins(lo - 1, lo - 1)) { lo--; dist += (wire[lo] - wire[lo - 1]).Length; sec += moves[lo].Seconds; more = true; }
                    if (hi < wire.Length - 1 && Joins(hi + 1, hi)) { hi++; dist += (wire[hi] - wire[hi - 1]).Length; sec += moves[hi].Seconds; more = true; }
                }
                half[i] = KerfAt(m, dist / Math.Max(sec / 60, 1e-9)) / 2;
            }
            for (int i = 2; i < core.Length - 2; i++)
            {
                P u = (core[i] - core[i - 1]).Unit, v = (core[i + 1] - core[i]).Unit;
                if (u.Dot(v) < 0.98 || (core[i] - core[i - 1]).Dot(core[i + 1] - core[i]) == 0) continue; // slot corners keep the wire's radius
                if (tubes.Any(q => (q.Slit - core[i]).Length < 2 * kerf)) continue;       // the entry slit to a tube hole crosses the skin here
                // Judge by the move that passes closest. Beside a corner the width changes over to that of the next stretch.
                double d = double.MaxValue; int by = 1;
                for (int k = 1; k < wire.Length; k++) if (Geo.DistanceToSegment(core[i], wire[k - 1], wire[k]) is var e && e < d) (d, by) = (e, k);
                var around = half[Math.Max(1, by - 1)..Math.Min(half.Length, by + 2)]; worst = Math.Max(worst, Math.Max(around.Min() - d, d - around.Max()));
            }
            // The right distance on the wrong side is still wrong: no wire position may lie inside the core.
            foreach (var q in wire) if (Geo.Contains(core, q) && !tubes.Any(t => (t.Centre - q).Length < t.R)) worst = Math.Max(worst, Geo.Distance(q, core, true) + kerf / 2);
            var w = Geo.Bounds(wire.Where(q => q.X > block.X0));
            if (w.Y0 - kerf < block.Y0 || w.Y1 + kerf > block.Y1) chk.Errors.Add("The wire leaves the top or bottom of the block.");
        }
        // Around a tight nose the two ends change speed within a few tenths of a millimetre, which leaves up to 0.1 mm with steep taper.
        if (worst > 0.1) chk.Errors.Add($"Replaying the file gives a core that is {worst:0.00} mm off.");
        chk.Notes.Add($"Replayed {moves.Count} moves. Largest calculated difference from the wanted core at the block faces: {worst:0.000} mm.");
    }

    /// <summary>Distance between the two equal cuts on either side of a test strip, mm.</summary>
    const double Pitch = 10;

    /// <summary>
    /// Six straight cuts through scrap foam at least 50 mm thick, two at each of three speeds. Measure the three strips
    /// between equal cuts and pass their thicknesses to <see cref="FitKerf"/>.
    /// </summary>
    public static (string GCode, double[] Feeds, Check Check) Coupon(HotWire m, double depth = 60)
    {
        double top = Math.Min(m.Feed, m.MaxFeed), travel = Math.Min(m.TravelFeed, m.MaxFeed); double[] feeds = [top * 0.5, top, Math.Min(m.MaxFeed, top * 1.6)]; var chk = Check.New();
        if (!Axes(m) || !(top > 0 && travel > 0)) { chk.Errors.Add("Set the axis letters and speeds first."); return ("", feeds, chk); }
        if (NoG93(m)) { chk.Errors.Add(NeedsG94); return ("", feeds, chk); }
        var b = new StringBuilder(GCode.Comment(m.Controller, "Wing Profiler - foam kerf test. Block at least 50 mm thick. Measure the strips between cuts 1-2, 3-4 and 5-6") + "\n"); GCode.Start(b, m.Controller);
        GCode.Custom(b, m.Header);
        if (m.Heat > 0) { b.Append($"M3 S{GCode.N(m.Heat)}\n"); GCode.Dwell(b, m.Controller, m.WarmUp, chk); }
        double x0 = Math.Max(0, m.BlockX - 5), x1 = m.BlockX + depth + 5, x = 0, y = 0;
        void To(double nx, double ny, double feed)
        {
            double dx = nx - x, dy = ny - y, d = Math.Sqrt(dx * dx + dy * dy); if (d < 1e-9) return;
            double f = feed * GCode.FeedLength(m.Axes, dx, dy, dx, dy, 0, m.FeedMode == FeedMode.InverseTime ? FeedMode.XyDistance : m.FeedMode) / d;
            b.Append($"G1 {m.Axes[0]}{GCode.N(nx)} {m.Axes[1]}{GCode.N(ny)} {m.Axes[2]}{GCode.N(nx)} {m.Axes[3]}{GCode.N(ny)} F{GCode.N(f)}\n"); x = nx; y = ny;
        }
        To(0, m.BlockY + 5, travel); To(x0, y, travel);
        for (int i = 0; i < 6; i++) { To(i % 2 == 0 ? x1 : x0, y, feeds[i / 2]); if (i < 5) To(x, y + (i % 2 == 0 ? Pitch : 5), travel); }
        To(0, y, travel); To(0, 0, travel);
        if (m.Heat > 0) b.Append("M5\n");
        GCode.Custom(b, m.Footer); GCode.End(b, m.Controller);
        try { Travel(m, GCode.Read(b.ToString(), m.Axes, m.FeedMode), chk); } catch (FormatException e) { chk.Errors.Add(e.Message); }
        return (b.ToString(), feeds, chk);
    }

    /// <summary>Least-squares fit of kerf against speed on log axes.</summary>
    public static (double Kerf, double Power) FitKerf(HotWire m, double[] feeds, double[] stripThickness)
    {
        var k = stripThickness.Select(t => Pitch - t).ToArray();
        if (k.Any(v => !(v > 0 && v < 8))) throw new FormatException("Each strip must be thinner than 10 mm and thicker than 2 mm.");
        double[] x = feeds.Select(f => Math.Log(m.KerfFeed / f)).ToArray(), y = k.Select(v => Math.Log(v)).ToArray();
        double mx = x.Average(), my = y.Average(), sxx = x.Sum(v => (v - mx) * (v - mx)), n = sxx < 1e-9 ? 0 : x.Zip(y, (u, v) => (u - mx) * (v - my)).Sum() / sxx;
        return (Math.Exp(my - n * mx), n);
    }
}
