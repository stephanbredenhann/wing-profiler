using System.Text;

namespace WingProfiler.Core;

public enum CutterKind { Laser, Router }

/// <summary>Settings for flat cutting on a laser or a CNC router.</summary>
public sealed class Router
{
    public CutterKind Kind { get; set; } = CutterKind.Laser;
    public Controller Controller { get; set; }
    /// <summary>Tool diameter, or the width of the slit a laser burns, mm.</summary>
    public double Tool { get; set; } = 0.15;
    public double Feed { get; set; } = 600;
    /// <summary>Spindle speed in rpm, or laser power in thousandths of full power like the engraving power.</summary>
    public double Power { get; set; } = 800;
    public double EngraveFeed { get; set; } = 2000;
    public double EngravePower { get; set; } = 150;
    /// <summary>The S number at which the controller gives full laser power: $30 on grbl.</summary>
    public double MaxS { get; set; } = 1000;
    /// <summary>The S number written to the file, rounded as the file rounds it.</summary>
    public double S(double power) => Kind == CutterKind.Laser ? Math.Round(power * MaxS / 1000, 3, MidpointRounding.AwayFromZero) : power;
    public int Passes { get; set; } = 1;
    public double Plunge { get; set; } = 200;
    public double SafeZ { get; set; } = 5;
    public double PassDepth { get; set; } = 1.5;
    /// <summary>How far the router cuts below the sheet, mm.</summary>
    public double Overcut { get; set; } = 0.2;
    public int HoldTabs { get; set; } = 3;
    public double HoldTabWidth { get; set; } = 4;
    public double HoldTabHeight { get; set; } = 0.6;
    /// <summary>Extra bite into inside corners so square stock seats fully (router only).</summary>
    public bool Dogbones { get; set; } = true;
    public double SheetW { get; set; } = 900;
    public double SheetH { get; set; } = 100;
    public double Gap { get; set; } = 3;
    public double Margin { get; set; } = 4;
    public double BedW { get; set; } = 1000;
    public double BedH { get; set; } = 600;
    public string Header { get; set; } = "";
    public string Footer { get; set; } = "";
}

public sealed record RouterJob(string GCode, List<GMove> Moves, Check Check, double Minutes);

public static class RouterCam
{
    public static RouterJob Generate(Router m, IReadOnlyList<Placed> sheet, double thickness, string title)
    {
        double r = m.Tool / 2; bool laser = m.Kind == CutterKind.Laser; var chk = Check.New(); var b = new StringBuilder();
        void L(string s) => b.Append(s).Append('\n');
        string N(double v) => GCode.N(v);
        if (!(m.Tool > 0) || !(m.Feed > 0) || !(m.EngraveFeed > 0)) chk.Errors.Add("Tool size and feed rates must be above zero.");
        if (!laser && (!(m.Plunge > 0) || !(m.PassDepth > 0) || !(m.SafeZ > 0))) chk.Errors.Add("Plunge feed, pass depth and safe height must be above zero.");
        if (laser && !(m.MaxS > 0)) chk.Errors.Add("Maximum S must be above zero.");
        if (laser && m.Power > 1000) chk.Warnings.Add("Cutting power is above 100 %. Set Maximum S to the full scale of your controller, then set the power again.");
        if (!(m.S(m.Power) > 0)) chk.Errors.Add(laser ? "Cutting power must be above zero." : "Spindle speed must be above zero. If you switch the spindle by hand, enter the speed you set.");
        if (laser && m.S(m.Power) <= m.S(m.EngravePower) && sheet.Any(q => q.Part.Engrave.Count > 0)) chk.Errors.Add("Engraving power must be lower than cutting power, or the part numbers would be cut right through.");
        if (m.Controller == Controller.Marlin && (laser ? m.MaxS : m.Power) > 255) chk.Warnings.Add($"Marlin normally takes S from 0 to 255, and anything higher is full power. {(laser ? "Set Maximum S to 255" : "Set the spindle speed on that scale")}, unless your Marlin was built for another range.");
        // shortcut: burn depth taken as proportional to power / speed, replace with a measured engraving test if labels still come out too deep
        double deep = m.EngravePower / m.EngraveFeed / (m.Power / m.Feed * Math.Max(1, m.Passes));
        if (laser && deep > 0.25 && sheet.Any(q => q.Part.Engrave.Count > 0)) chk.Warnings.Add($"Engraving is too strong: each label line gets about {deep * 100:0} % of the energy of a full cut, so it may weaken the part or go through. Lower the engraving power or raise the engraving speed.");
        if (!chk.Ok) return new("", [], chk, 0);

        void Say(string s) => L(GCode.Comment(m.Controller, s));
        Say($"Wing Profiler - {GCode.Safe(title)}");
        Say($"{(laser ? "Laser" : "Router")}, tool {N(m.Tool)} mm, sheet {N(thickness)} mm, origin at the lower left corner{(laser ? "" : ", Z0 on top of the sheet")}");
        Say("Units: mm and mm/min");
        GCode.Start(b, m.Controller); L("M5"); GCode.Custom(b, m.Header);
        if (!laser) { L($"G0 Z{N(m.SafeZ)}"); L($"M3 S{N(m.Power)}"); GCode.Dwell(b, m.Controller, 2, chk); }

        var here = new P(); var allowed = new List<P[]>(); // dogbones bite into the part on purpose
        void Go(P q) { L($"G0 X{N(q.X)} Y{N(q.Y)}"); here = q; }
        void Draw(IEnumerable<P> line, double feed) { bool first = true; foreach (var q in line) { L($"G1 X{N(q.X)} Y{N(q.Y)}{(first ? " F" + N(feed) : "")}"); first = false; here = q; } }

        void Engrave(P[] line)
        {
            Go(line[0]);
            if (laser) { L($"M3 S{N(m.S(m.EngravePower))}"); Draw(line[1..], m.EngraveFeed); L("M5"); }
            else { L($"G1 Z-0.3 F{N(m.Plunge)}"); Draw(line[1..], m.Feed); L($"G0 Z{N(m.SafeZ)}"); }
        }

        void Contour(P[] ring, bool outer)
        {
            // Start on the longest straight run, away from detail.
            int at = Enumerable.Range(0, ring.Length).MaxBy(i => (ring[(i + 1) % ring.Length] - ring[i]).Length);
            var start = P.Lerp(ring[at], ring[(at + 1) % ring.Length], 0.5);
            P[] loop = [start, .. ring[(at + 1)..], .. ring[..(at + 1)], start];
            // Come in from the waste side so the entry mark is not on the part.
            var dir = (loop[1] - loop[0]).Unit; double lead = outer ? Math.Min(2, m.Gap / 2) : Math.Min(1.5, Math.Sqrt(Math.Abs(Geo.Area(ring))) / 6);
            var entry = start + dir.Left * lead; // rings are cut clockwise outside and counter-clockwise inside: waste is on the left
            Go(entry);
            if (laser)
            {
                L($"M3 S{N(m.S(m.Power))}");
                for (int i = 0; i < Math.Max(1, m.Passes); i++) Draw(loop, m.Feed);
                L("M5"); return;
            }
            double bottom = -(thickness + m.Overcut), tabTop = -Math.Max(0, thickness - m.HoldTabHeight), len = Geo.Length(loop);
            var tabs = outer && m.HoldTabs > 0 && len > m.HoldTabs * 3 * (m.HoldTabWidth + m.Tool) ? TabSpots(loop, m.HoldTabs, m.HoldTabWidth + m.Tool) : [];
            int n = Math.Max(1, (int)Math.Ceiling(-bottom / m.PassDepth - 1e-9));
            for (int i = 1; i <= n; i++)
            {
                double z1 = bottom * i / n;
                L($"G1 Z{N(z1)} F{N(m.Plunge)}");
                if (i == 1) Draw([start], m.Feed); // the first plunge is off the part; later ones start on the finished path
                if (z1 >= tabTop || tabs.Count == 0) Draw(loop[1..], m.Feed); else WithTabs(loop, tabs, z1, tabTop);
            }
            L($"G0 Z{N(m.SafeZ)}");
        }

        void WithTabs(P[] loop, List<(double A, double B)> tabs, double z, double up)
        {
            double s = 0;
            for (int i = 1; i < loop.Length; i++)
            {
                double l = (loop[i] - loop[i - 1]).Length;
                foreach (var (at, raise) in tabs.SelectMany(t => new[] { (t.A, true), (t.B, false) }).Where(e => e.Item1 > s && e.Item1 <= s + l).OrderBy(e => e.Item1))
                {
                    Draw([P.Lerp(loop[i - 1], loop[i], (at - s) / l)], m.Feed);
                    L($"G1 Z{N(raise ? up : z)} F{N(m.Plunge)}"); L($"F{N(m.Feed)}");
                }
                Draw([loop[i]], m.Feed); s += l;
            }
        }

        foreach (var e in sheet.SelectMany(q => q.Part.Engrave.Select(q.Map))) Engrave(e);
        var left = sheet.ToList();
        while (left.Count > 0)
        {
            var next = left.MinBy(q => (q.Map(q.Part.Outer[0]) - here).Length)!; left.Remove(next);
            var solid = next.Part.Rings.Select(next.Map).ToList();
            var outer = solid[0]; var holes = solid.Skip(1).ToList();
            foreach (var h in holes)
            {
                var ccw = h.Reverse().ToArray(); var inner = Geo.Offset([ccw], -r).Where(q => Math.Abs(Geo.Area(q)) > 0.01).ToList();
                if (inner.Count == 0) { chk.Errors.Add($"{next.Part.Name}: a hole is smaller than the {N(m.Tool)} mm tool."); continue; }
                foreach (var q in inner) Contour(Bones(Tidy(q), h), false);
            }
            foreach (var q in Geo.Offset([outer], r).Where(q => Geo.Area(q) > 0)) Contour(Bones(Tidy(q), outer).Reverse().ToArray(), true);

            // Whatever a disc of the tool's size cannot reach stays solid: find slots that would not be cut open.
            var lost = Geo.Subtract(Geo.Offset(Geo.Offset(solid, r), -r), solid);
            foreach (var (q, _) in Geo.Pieces(lost).Where(q => Geo.Area(q.Outer) > r * r))
                chk.Errors.Add($"{next.Part.Name}: a slot {GCode.N(Math.Min(Geo.Bounds(q).W, Geo.Bounds(q).H))} mm wide is narrower than the {N(m.Tool)} mm tool.");
        }
        P[] Tidy(P[] q) => Geo.Simplify(q, 0.005, true);

        P[] Bones(P[] path, P[] part)
        {
            if (laser || !m.Dogbones) return path;
            var res = path.ToList();
            for (int i = 0; i < part.Length; i++)
            {
                var c = part[i]; P u = c - part[(i + part.Length - 1) % part.Length], v = part[(i + 1) % part.Length] - c;
                if (u.Length < r / 2 || v.Length < r / 2 || Math.Atan2(u.Cross(v), u.Dot(v)) > -Math.PI / 4) continue; // only sharp inside corners
                int k = Enumerable.Range(0, res.Count).MinBy(j => (res[j] - c).Length); var q = res[k];
                if ((q - c).Length > 2.5 * r || (q - c).Length < r * 1.05) continue;
                var bite = c + (q - c).Unit * r; allowed.Add(Geo.Circle(bite, r + 0.02));
                res.InsertRange(k + 1, [bite, q]);
            }
            return [.. res];
        }

        L("M5"); if (!laser) L($"G0 Z{N(m.SafeZ)}"); L("G0 X0 Y0"); GCode.Custom(b, m.Footer); GCode.End(b, m.Controller);

        var code = b.ToString(); List<GMove> moves;
        try { moves = GCode.Read(code, "XY??"); } catch (FormatException e) { chk.Errors.Add(e.Message); return new(code, [], chk, 0); }
        Verify(m, sheet, thickness, moves, allowed, chk);
        return new(code, moves, chk, moves.Sum(q => q.Seconds) / 60);
    }

    static List<(double A, double B)> TabSpots(P[] loop, int count, double width)
    {
        var s = new double[loop.Length];
        for (int i = 1; i < loop.Length; i++) s[i] = s[i - 1] + (loop[i] - loop[i - 1]).Length;
        double len = s[^1];
        P At(double d) { int i = Math.Clamp(Array.BinarySearch(s, d) is var k && k < 0 ? ~k : k, 1, s.Length - 1); return P.Lerp(loop[i - 1], loop[i], (d - s[i - 1]) / Math.Max(1e-9, s[i] - s[i - 1])); }
        // Straightness of a stretch: how much longer the path is than a straight line across it.
        double Bend(double d) => 2 * width - (At(d + width) - At(d - width)).Length;
        return Enumerable.Range(0, count).Select(i =>
        {
            double mid = len * (i + 0.5) / count, span = len / count / 2 - width;
            double best = Enumerable.Range(-20, 41).Select(k => mid + span * k / 20).Where(d => d > width * 1.1 && d < len - width * 1.1).DefaultIfEmpty(mid).MinBy(d => Bend(d) + 1e-4 * Math.Abs(d - mid));
            return (best - width / 2, best + width / 2);
        }).ToList();
    }

    /// <summary>Replays the finished file and compares the strip it cuts with the parts it is meant to leave.</summary>
    internal static void Verify(Router m, IReadOnlyList<Placed> sheet, double thickness, List<GMove> moves, List<P[]> allowed, Check chk)
    {
        bool laser = m.Kind == CutterKind.Laser; double r = m.Tool / 2;
        var cuts = moves.Where(q => !q.Rapid && (laser ? q.On && q.Power >= m.S(m.Power) - 1e-9 : Math.Max(q.Z0, q.Z1) < -0.31)).ToList();
        if (moves.Any(q => q.Rapid && (laser ? q.On : Math.Min(q.Z0, q.Z1) < 0 && ((q.A1 - q.A0).Length > 0 || q.Z1 < q.Z0)))) chk.Errors.Add("The file has a fast move with the tool in the material.");
        var box = Geo.Bounds(moves.SelectMany(q => new[] { q.A0, q.A1 }));
        if (box.X0 < -r - 0.01 || box.Y0 < -r - 0.01 || box.X1 > m.BedW + 0.01 || box.Y1 > m.BedH + 0.01) chk.Errors.Add($"The path needs {box.X1:0} x {box.Y1:0} mm. The machine has {m.BedW:0} x {m.BedH:0} mm.");
        if (!laser && moves.Any(q => q.Z1 < -1e-6 && !q.Rapid && !(q.On && q.Power > 0))) chk.Errors.Add("The spindle is off while the tool is in the material.");
        if (!laser && moves.Min(q => q.Z1) < -(thickness + m.Overcut) - 0.01) chk.Errors.Add($"The tool goes {-moves.Min(q => q.Z1):0.0} mm down, deeper than the sheet and the cut below it.");
        if (cuts.Count == 0) { chk.Errors.Add("The file cuts nothing."); return; }

        // Join moves into paths and drop repeats, since each depth pass runs over the same ground.
        var paths = new List<List<P>>();
        foreach (var q in cuts)
            if (paths.Count > 0 && (paths[^1][^1] - q.A0).Length < 1e-6) { if ((q.A1 - q.A0).Length > 1e-6) paths[^1].Add(q.A1); }
            else paths.Add([q.A0, q.A1]);
        var runs = paths.SelectMany(q => Passes(q)).DistinctBy(q => string.Join(";", q)).Select(q => (Path: q, Box: Geo.Bounds(q))).ToList();
        var found = sheet.AsParallel().Select(q =>
        {
            var solid = q.Part.Rings.Select(q.Map).ToList(); var pb = Geo.Bounds(solid[0]); double reach = r + 0.1;
            var near = runs.Where(c => c.Box.X0 < pb.X1 + reach && c.Box.X1 > pb.X0 - reach && c.Box.Y0 < pb.Y1 + reach && c.Box.Y1 > pb.Y0 - reach).Select(c => c.Path).ToList();
            if (near.Count == 0) return (Bite: (Box?)null, Missed: true, Uncut: true);
            var swept = Geo.Stroke(near, r);
            var bite = Geo.Subtract(Geo.Intersect(swept, Geo.Offset(solid, -0.03)), allowed.Where(d => { var x = Geo.Bounds(d); return x.X0 < pb.X1 && x.X1 > pb.X0; }));
            // There must be a cut all the way round (holding tabs are raised passes of the same path).
            var rim = Geo.Subtract(Geo.Offset(solid, Math.Min(r, 0.05)), Geo.Offset(solid, 0.01));
            var missed = Geo.Subtract(rim, Geo.Offset(swept, 0.02));
            return (Geo.Area(bite) > 0.05 ? Geo.Bounds(bite[0]) : null, missed.Any(m => Geo.Area(m) > 0.02 * Math.Max(1, 4 * r * r)), Geo.Area(missed) > 0.5 * Geo.Area(rim));
        }).ToList();
        if (found.FirstOrDefault(f => f.Bite != null).Bite is { } hit) chk.Errors.Add($"The cut runs into a part near X{hit.X0:0} Y{hit.Y0:0}.");
        if (found.Any(f => f.Uncut)) chk.Errors.Add("A part is not cut free.");
        else if (found.Any(f => f.Missed)) chk.Warnings.Add("Some inside corners keep a small radius from the tool.");
        chk.Notes.Add($"Replayed {moves.Count} moves: every cut stays outside the parts by the tool radius.");
        if (!laser && m.HoldTabHeight >= thickness) chk.Warnings.Add("Holding tabs are as thick as the sheet.");
        if (!laser && m.HoldTabs == 0) chk.Warnings.Add("There are no holding tabs. Parts can come loose during the last pass.");
    }

    /// <summary>Splits a path that goes round the same loop several times into single laps.</summary>
    static IEnumerable<P[]> Passes(List<P> q)
    {
        int from = 0; var seen = new Dictionary<P, int>();
        for (int i = 0; i < q.Count; i++)
        {
            if (seen.TryGetValue(q[i], out int at) && i - at > 8) { yield return q.GetRange(from, i - from + 1).ToArray(); from = i; seen.Clear(); }
            seen[q[i]] = i;
        }
        if (from < q.Count - 1) yield return q.GetRange(from, q.Count - from).ToArray();
    }

    /// <summary>Ten 20 mm squares cut without compensation. Kerf = 20 - (total width of all ten) / 10.</summary>
    public static RouterJob Coupon(Router m, double thickness)
    {
        var sq = new Part("K", Geo.Rect(0, 0, 20, 20), [], [], thickness);
        var copy = System.Text.Json.JsonSerializer.Deserialize<Router>(System.Text.Json.JsonSerializer.Serialize(m))!; copy.Tool = 0.001; copy.HoldTabs = 0; copy.Dogbones = false;
        return Generate(copy, Enumerable.Range(0, 10).Select(i => new Placed(sq, 0, new(5 + i * 25, 5), false)).ToList(), thickness, "Kerf test: cut, push the ten squares together, measure the total width");
    }
}
