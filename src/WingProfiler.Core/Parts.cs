namespace WingProfiler.Core;

/// <summary>A flat part to cut. Outer runs counter-clockwise, holes clockwise. Millimetres.</summary>
public sealed record Part(string Name, P[] Outer, List<P[]> Holes, List<P[]> Engrave, double Thickness, int Quantity = 1)
{
    /// <summary>Set where it differs from the rest of the wood. Parts of one material and thickness share a sheet.</summary>
    public string Material { get; init; } = "";
    /// <summary>kg/m3, or 0 for the project's wood.</summary>
    public double Density { get; init; }
    public IEnumerable<P[]> Rings => Holes.Prepend(Outer);
    public double Area => Geo.Area(Rings);
    public Box Bounds => Geo.Bounds(Outer);
}

/// <summary>A spar's place in a rib, mm: centre behind the nose, size of the slot, and the wood left there.</summary>
public sealed record SlotMark(int Spar, double X, double Y, double Width, double Depth, double Left);

public sealed record RibResult(Station Station, string Name, List<Part> Parts, P[] Outline) { public List<SlotMark> Slots { get; init; } = []; }

/// <summary>Turns the wing and its structure settings into parts.</summary>
public static class PartMaker
{
    const double Far = 1e4;

    static P[] Slab(double x0, double x1) => Geo.Rect(x0, -Far, x1, Far);

    /// <summary>Chordwise position of a spar centre at a rib, in mm behind that rib's nose.</summary>
    internal static double SparX(Project p, Spar s, Station r)
    {
        double y0 = p.HalfSpan * s.From / 100, y1 = p.HalfSpan * s.To / 100;
        double t = y1 - y0 < 1e-6 ? 0 : (r.Y - y0) / (y1 - y0);
        if (!s.Straight) return (s.Root + (s.Tip - s.Root) * t) / 100 * r.Chord;
        Station a = p.At(y0), b = p.At(y1);
        double xa = a.LeX + a.Chord * s.Root / 100, xb = b.LeX + b.Chord * s.Tip / 100;
        return xa + (xb - xa) * t - r.LeX;
    }

    internal static bool Covers(Project p, double from, double to, double y) => y >= p.HalfSpan * from / 100 - 0.01 && y <= p.HalfSpan * to / 100 + 0.01;

    /// <summary>Slot width for a stick that crosses the rib at an angle: it needs room for its slant through the rib's thickness.</summary>
    internal static double SlotWidth(Project p, Spar s, Station r)
    {
        double k = Slope(p, s, r.Y); return s.Width * Math.Sqrt(1 + k * k) + p.Structure.RibThickness * Math.Abs(k) + p.Structure.Clearance;
    }

    /// <summary>How far aft a spar runs for each millimetre along the span.</summary>
    internal static double Slope(Project p, Spar s, double y)
    {
        double y0 = Math.Max(0, y - 0.5), y1 = Math.Min(p.HalfSpan, y + 0.5); return (Aft(p, s, y1) - Aft(p, s, y0)) / (y1 - y0);
    }
    static double Aft(Project p, Spar s, double y) { var r = p.At(y); return r.LeX + SparX(p, s, r); }

    public static (List<Part> Parts, List<RibResult> Ribs, List<string> Warnings) Build(Project p)
    {
        var warn = p.Problems();
        if (warn.Count > 0) return ([], [], warn);
        var pos = p.RibPositions(); var st = p.Structure;
        var stations = pos.Select(p.At).ToList();
        double board = 0;
        if (st.Tabs) // one flat building board for all ribs, clear of the lowest (or highest) point of any of them
            board = st.TabsOnTop ? stations.Max(r => r.Outline().Max(q => r.ToWing(q).Y)) + st.TabClearance
                                 : stations.Min(r => r.Outline().Min(q => r.ToWing(q).Y)) - st.TabClearance;
        var special = st.Special.Select(q => (Rule: q, Names: q.Names())).ToList(); if (special.Any(q => q.Names == null)) warn.Add("Special ribs: write names such as R1 R2 or R1-R3.");
        RibRule? Rule(string name) => special.LastOrDefault(q => q.Names?.Contains(name) == true).Rule;
        (RibResult Rib, List<string> Warnings) One(Station r, string name, bool half)
        {
            if (Rule(name) is not { } rule) return Rib(p, r, name, board, half);
            var own = st.Copy(); own.RibThickness = Math.Max(0.1, rule.Thickness); if (!rule.Holes) own.Holes = HoleKind.None;
            var made = Rib(p.With(own), r, name, board, half);
            return (made.Rib with { Parts = made.Rib.Parts.Select(q => q with { Quantity = Math.Max(0, rule.Copies), Material = (rule.Material ?? "").Trim(), Density = rule.Density }).ToList() }, made.Warnings);
        }
        var ribs = stations.AsParallel().AsOrdered().Select((r, i) => One(r, $"R{i + 1}", false)).ToList();
        if (st.HalfRibs)
            ribs.AddRange(pos.Zip(pos.Skip(1), (a, b) => p.At((a + b) / 2)).AsParallel().AsOrdered().Select((r, i) => One(r, $"H{i + 1}", true)));
        foreach (var name in special.SelectMany(q => q.Names ?? []).Distinct().Where(n => ribs.All(r => r.Rib.Name != n)).Take(3)) warn.Add($"Special ribs: there is no rib {name}.");
        warn.AddRange(ribs.SelectMany(r => r.Warnings));
        var parts = ribs.SelectMany(r => r.Rib.Parts).ToList();
        int w = 0;
        double Thick(RibResult r) => Rule(r.Name) is { } q ? Math.Max(0.1, q.Thickness) : st.RibThickness;
        var full = ribs.Take(stations.Count).Select(r => (At: r.Rib.Station, Thick: Thick(r.Rib))).ToList(); var halves = ribs.Skip(stations.Count).Select(r => (At: r.Rib.Station, Thick: Thick(r.Rib))).ToList();
        foreach (var s in st.Spars.Where(s => s.Kind == SparKind.SlottedWeb)) parts.Add(Web(p, s, [.. full, .. halves.Where(r => SparX(p, s, r.At) - SlotWidth(p, s, r.At) / 2 < r.At.Chord * st.HalfRibEnd / 100)], $"W{++w}")); // half ribs that reach a web need their slot in it too
        int bay = 0; // B for bay: S looks the same as 5 when engraved
        foreach (var s in st.Spars.Where(s => s.Kind == SparKind.TopAndBottom && s.ShearWeb > 0))
        {
            if (s.ShearWeb > s.Width) warn.Add("The shear webs are thicker than the spar strips are wide.");
            foreach (var (a, b) in full.Zip(full.Skip(1))) if (Covers(p, s.From, s.To, a.At.Y) && Covers(p, s.From, s.To, b.At.Y)) { bay++; if (ShearWeb(p, s, a, b, $"B{bay}") is { } web) parts.Add(web); else warn.Add($"There is no room for shear web B{bay}."); }
        }
        if (st.Gauges) parts.AddRange([Gauge(stations[0], "Nose gauge root", st.RibThickness), Gauge(stations[^1], "Nose gauge tip", st.RibThickness)]);
        return (parts, ribs.Select(r => r.Rib).ToList(), warn.Distinct().ToList());
    }

    /// <summary>Thickness of the sheeting over a point of a rib.</summary>
    internal static double Skin(Project p, Station r, double x, bool top) => p.Structure.Sheets.Where(h => Covers(p, h.From, h.To, r.Y) && h.Side != (top ? SheetSide.Bottom : SheetSide.Top) && x >= h.Start / 100 * r.Chord && x <= h.End / 100 * r.Chord).Select(h => h.Thickness).DefaultIfEmpty(0).Max();

    /// <summary>Sheeting over a spar. Sheets often end halfway over a spar; the whole spar then sits under the sheet.</summary>
    internal static double SkinOver(Project p, Spar s, Station r, bool top)
    {
        double x = SparX(p, s, r), half = SlotWidth(p, s, r) / 2, touch = Math.Min(0.1, half / 2), k = r.Chord / 100;
        return p.Structure.Sheets.Where(h => Covers(p, h.From, h.To, r.Y) && h.Side != (top ? SheetSide.Bottom : SheetSide.Top) && h.End > h.Start && h.Start * k < x + half - touch && h.End * k > x - half + touch).Select(h => h.Thickness).DefaultIfEmpty(0).Max();
    }

    static (RibResult Rib, List<string> Warnings) Rib(Project p, Station r, string name, double board, bool half)
    {
        var s = p.Structure; var warn = new List<string>();
        var outline = r.Outline(); int nose = outline.Length / 2;
        double Up(double x) => Airfoil.Side(outline, x, true);
        double Low(double x) => Airfoil.Side(outline, x, false);
        List<P[]> body = [outline];
        double c = r.Chord, slack = s.Clearance / 2;
        double topSkin(double x) => Skin(x, true); double bottomSkin(double x) => Skin(x, false);
        double Skin(double x, bool top) => PartMaker.Skin(p, r, x, top);

        // Sheeting: remove the band within the sheet's thickness of the covered stretch of surface. Working from the
        // surface curve itself, rather than clipping an offset outline, is what keeps the edge free of dents.
        foreach (var h in s.Sheets.Where(h => Covers(p, h.From, h.To, r.Y) && h.Thickness > 0 && h.End > h.Start))
        {
            double x0 = h.Start / 100 * c, x1 = h.End / 100 * c;
            P[] Run(bool top)
            {
                // Selig order both ways: the top runs tail to nose, the bottom nose to tail.
                double Y(double x) => top ? Up(x) : Low(x);
                var mid = (top ? outline[..(nose + 1)] : outline[nose..]).Where(q => q.X > x0 + 1e-6 && q.X < x1 - 1e-6);
                var a = new P(x1, Y(x1)); var b = x0 <= 0 ? outline[nose] : new P(x0, Y(x0));
                return top ? [a, .. mid, b] : [b, .. mid, a];
            }
            List<P[]> runs = h.Side switch
            {
                SheetSide.Top => [Run(true)],
                SheetSide.Bottom => [Run(false)],
                _ when h.Start <= 0 => [[.. Run(true), .. Run(false)[1..]]], // one sheet wrapped around the nose
                _ => [Run(true), Run(false)],
            };
            body = Geo.Subtract(body, Geo.Stroke(runs, h.Thickness, roundEnds: false));
        }

        var bare = body; // tabs are snapped off later, so holes are placed as if they were not there
        if (s.Tabs && !half)
            foreach (double at in new[] { s.TabFront, s.TabRear })
            {
                double x = at / 100 * c, w = s.TabWidth / 2;
                double edge = s.TabsOnTop ? new[] { x - w, x, x + w }.Min(v => Up(v) - topSkin(v)) - 1.5 : new[] { x - w, x, x + w }.Max(v => Low(v) + bottomSkin(v)) + 1.5;
                double inner = r.ToWing(new(x, edge)).Y;
                var tab = Geo.Rect(x - w, Math.Min(board, inner), x + w, Math.Max(board, inner)).Select(r.FromWing).ToArray();
                body = Geo.Union(body, [tab]);
                foreach (var sp in s.Spars.Where(q => Covers(p, q.From, q.To, r.Y)))
                    if (Math.Abs(SparX(p, sp, r) - x) < (sp.Width + s.TabWidth) / 2 && sp.Kind is not (SparKind.Tube or SparKind.BoxHole)) warn.Add($"A building tab sits on a spar at {at:0}% chord. Move the tab or the spar.");
            }

        var slots = new List<SlotMark>(); var cut = new List<P[]>(); var keep = new List<(double X, double Half)>();
        if (s.LeadingEdge == LeKind.Strip) cut.Add(Slab(-Far, s.LeadingEdgeSize));
        else if (s.LeadingEdge == LeKind.Dowel)
        {
            double rad = s.LeadingEdgeSize / 2; var ctr = new P(rad, (Up(rad) + Low(rad)) / 2);
            cut.Add(Slab(-Far, rad)); cut.Add(Geo.Circle(ctr, rad + slack));
        }
        double te = s.TrailingEdgeRoot + (s.TrailingEdgeTip - s.TrailingEdgeRoot) * r.Y / p.HalfSpan;
        if (te > 0) cut.Add(Slab(c - te, Far));
        if (half) cut.Add(Slab(c * s.HalfRibEnd / 100, Far));

        foreach (var sp in s.Spars.Where(q => Covers(p, q.From, q.To, r.Y)))
        {
            double x = SparX(p, sp, r), w = SlotWidth(p, sp, r) / 2;
            if (x - w < 0 || x + w > c) { warn.Add($"{name}: a spar lies outside the rib."); continue; }
            double top = Up(x) - SkinOver(p, sp, r, true), low = Low(x) + SkinOver(p, sp, r, false), mid = (top + low) / 2 + sp.Offset, depth = sp.Height + slack;
            if (top <= low) { warn.Add($"{name}: the sheeting leaves no wood at the spar near {x / c:P0} chord."); continue; }
            // Slots stand square to the building board even where the rib is twisted, so the spar is not wrung.
            P[] Square(double y0, double y1) => Geo.Rect(x - w, y0, x + w, y1).Select(q => q.Rotate(r.Twist, new(x, Math.Clamp(mid, low, top)))).ToArray();
            double left = top - low;
            switch (sp.Kind)
            {
                case SparKind.TopStrip: cut.Add(Square(top - depth, Far)); left -= depth; break;
                case SparKind.BottomStrip: cut.Add(Square(-Far, low + depth)); left -= depth; break;
                case SparKind.TopAndBottom: cut.Add(Square(top - depth, Far)); cut.Add(Square(-Far, low + depth)); left -= 2 * depth; break;
                case SparKind.Tube: cut.Add(Geo.Circle(new(x, mid), sp.Width / 2 + slack)); left = 2 * Math.Min(top - mid, mid - low) - sp.Width; break;
                case SparKind.BoxHole: cut.Add(Square(mid - sp.Height / 2 - slack, mid + sp.Height / 2 + slack)); left = 2 * Math.Min(top - mid, mid - low) - sp.Height; break;
                case SparKind.SlottedWeb: cut.Add(Square((top + low) / 2, Far)); left /= 2; break;
                case SparKind.FullHeight: cut.Add(Square(-Far, Far)); left = 99; break;
            }
            keep.Add((x, w));
            slots.Add(new(s.Spars.IndexOf(sp), x, sp.Kind switch { SparKind.TopStrip or SparKind.TopAndBottom => top - depth / 2, SparKind.BottomStrip => low + depth / 2, SparKind.SlottedWeb => (top + (top + low) / 2) / 2, SparKind.FullHeight => (top + low) / 2, _ => mid },
                2 * w, sp.Kind switch { SparKind.Tube => sp.Width + s.Clearance, SparKind.BoxHole => sp.Height + s.Clearance, SparKind.SlottedWeb => (top - low) / 2, SparKind.FullHeight => top - low, _ => depth }, sp.Kind == SparKind.FullHeight ? 0 : Math.Max(0, left)));
            if (left < 1.5) warn.Add($"{name}: only {Math.Max(0, left):0.0} mm of wood is left at the spar near {x / c:P0} chord.");
        }

        foreach (var f in s.Surfaces.Where(q => Covers(p, q.From, q.To, r.Y)))
        {
            double t = f.To <= f.From ? 0 : (r.Y / p.HalfSpan * 100 - f.From) / (f.To - f.From), x = (f.HingeRoot + (f.HingeTip - f.HingeRoot) * t) / 100 * c, g = f.Gap / 2;
            // Hinged at the top: the gap opens downwards by the bevel angle.
            double hy = Up(x), k = Math.Tan(f.Bevel * Math.PI / 180) * Far;
            cut.Add([new(x - g, hy), new(x - g, -Far), new(x + g + k, hy - Far), new(x + g, hy), new(x + g, Far), new(x - g, Far)]);
            keep.Add((x, g));
        }
        cut = cut.Select(q => Geo.Area(q) < 0 ? q.Reverse().ToArray() : q).ToList();
        body = Geo.Subtract(body, cut);

        if (s.Holes != HoleKind.None) body = Geo.Subtract(body, Holes(s, Geo.Intersect(body, bare), outline, keep, c));

        var parts = new List<Part>();
        foreach (var (outer, holes) in Geo.Pieces(body).Where(q => Geo.Area(q.Outer) > 4).OrderBy(q => Geo.Bounds(q.Outer).X0))
        {
            var id = parts.Count == 0 ? name : name + (char)('a' + parts.Count);
            var clean = Geo.Simplify(outer, 0.004, true); var ch = holes.Select(h => Geo.Simplify(h, 0.004, true)).ToList();
            parts.Add(new(id, clean, ch, Label(id, clean, ch), s.RibThickness, 2));
        }
        if (parts.Count == 0) warn.Add($"{name}: nothing is left of this rib.");
        return (new(r, name, parts, outline) { Slots = slots }, warn);
    }

    static List<P[]> Holes(Structure s, List<P[]> body, P[] outline, List<(double X, double Half)> keep, double c)
    {
        double m = s.HoleMargin;
        var free = Geo.Offset(body, -m);
        if (free.Count == 0) return [];
        free = Geo.Subtract(free, keep.Select(k => Slab(k.X - k.Half - m, k.X + k.Half + m)));
        var result = new List<P[]>();
        foreach (var (bay, inner) in Geo.Pieces(free))
        {
            var b = Geo.Bounds(bay);
            if (b.W < 4 || b.H < 3) continue;
            if (s.Holes == HoleKind.Round)
            {
                double x = b.X0;
                while (x < b.X1)
                {
                    // Largest circle whose left edge is at x: grow until it touches the bay.
                    double lo = 0, hi = b.W; P ctr = default;
                    for (int i = 0; i < 24; i++)
                    {
                        double rad = (lo + hi) / 2; var q = new P(x + rad, (Airfoil.Side(outline, x + rad, true) + Airfoil.Side(outline, x + rad, false)) / 2);
                        bool ok = Geo.Contains(bay, q) && Geo.Distance(q, bay, true) >= rad - 1e-6 && inner.All(h => !Geo.Contains(h, q) && Geo.Distance(q, h, true) >= rad);
                        if (ok) { lo = rad; ctr = q; } else hi = rad;
                    }
                    if (lo < 2) { x += 1; continue; }
                    result.Add(Geo.Circle(ctr, lo)); x += 2 * lo + m;
                }
                continue;
            }
            List<P[]> shape = [bay, .. inner];
            int n = Math.Max(1, (int)Math.Ceiling((b.W + m) / (s.HoleMaxLength + m)));
            double pitch = (b.W + m) / n;
            shape = Geo.Subtract(shape, Enumerable.Range(1, n - 1).Select(i => Slab(b.X0 + i * pitch - m, b.X0 + i * pitch)));
            if (s.Holes == HoleKind.Truss)
                shape = Geo.Subtract(shape, Enumerable.Range(0, n).SelectMany(i =>
                {
                    double x0 = b.X0 + i * pitch, x1 = x0 + pitch - m; bool up = i % 2 == 0;
                    double Y(double x, bool top) => Airfoil.Side(outline, Math.Clamp(x, 0, c), top);
                    return Geo.Stroke([[new(x0, Y(x0, !up)), new(x1, Y(x1, up))]], m / 2);
                }).ToList());
            double round = Math.Min(3, m / 2); // open the corners so they do not start cracks
            result.AddRange(Geo.Offset(Geo.Offset(shape, -round), round).Where(q => Math.Abs(Geo.Area(q)) > 15));
        }
        return result;
    }

    /// <summary>Spanwise web with slots that interlock with the rib slots (egg-crate). Drawn with its dihedral.</summary>
    static Part Web(Project p, Spar s, List<(Station At, double Thick)> ribs, string name)
    {
        var st = p.Structure; double y0 = p.HalfSpan * s.From / 100, y1 = p.HalfSpan * s.To / 100;
        var ys = ribs.Select(r => r.At.Y).Concat(p.Sections.Select(q => q.Y)).Append(y0).Append(y1).Where(y => y >= y0 - 1e-6 && y <= y1 + 1e-6).Select(y => Math.Round(y, 6)).Distinct().Order().ToArray();
        // A web that also runs aft is longer than its span: add the difference bay by bay.
        var extra = new double[ys.Length];
        for (int i = 1; i < ys.Length; i++) { double span = (p.Lift(ys[i]) - p.Lift(ys[i - 1])).Length, aft = Aft(p, s, ys[i]) - Aft(p, s, ys[i - 1]); extra[i] = extra[i - 1] + Math.Sqrt(span * span + aft * aft) - span; }
        (P Top, P Low) Edge(double y)
        {
            var r = p.At(y); var o = r.Outline(); double x = SparX(p, s, r);
            double lift = r.ToWing(new(x, 0)).Y; double a = p.Sections[p.PanelAt(y)].Dihedral; var at = p.Lift(y) + new P(Geo.Interp(ys, extra, y), 0);
            return (at + new P(0, Airfoil.Side(o, x, true) - SkinOver(p, s, r, true) + lift).Rotate(a), at + new P(0, Airfoil.Side(o, x, false) + SkinOver(p, s, r, false) + lift).Rotate(a));
        }
        var edges = ys.Select(Edge).ToList();
        List<P[]> body = [[.. edges.Select(e => e.Low), .. edges.AsEnumerable().Reverse().Select(e => e.Top)]];
        body = Geo.Subtract(body, ribs.Where(q => Covers(p, s.From, s.To, q.At.Y)).Select(q =>
        {
            var r = q.At; double k = Slope(p, s, r.Y), t = q.Thick * Math.Sqrt(1 + k * k) + s.Width * Math.Abs(k) + st.Clearance;
            var (top, low) = Edge(r.Y); var up = (top - low).Unit; var side = new P(up.Y, -up.X) * (t / 2); var mid = P.Lerp(top, low, 0.5) + up * (st.Clearance / 2);
            return new[] { low - up * 50 - side, low - up * 50 + side, mid + side, mid - side };
        }));
        var outer = Geo.Pieces(body).MaxBy(q => Geo.Area(q.Outer)).Outer;
        return new(name, outer, [], Label(name, outer, []), s.Width, 2);
    }

    /// <summary>One piece of web between the strips, rib to rib. Drawn on its side, so the grain, which runs along the sheet, stands upright in the wing.</summary>
    static Part? ShearWeb(Project p, Spar s, (Station At, double Thick) a, (Station At, double Thick) b, string name)
    {
        double play = p.Structure.Clearance, aft = Aft(p, s, b.At.Y) - Aft(p, s, a.At.Y), span = b.At.Y - a.At.Y, k = Math.Sqrt(1 + aft * aft / (span * span)), run = span * k;
        (double Top, double Low) Edge(Station r)
        {
            double x = SparX(p, s, r), lift = r.ToWing(new(x, 0)).Y; var o = r.Outline();
            return (Airfoil.Side(o, x, true) - SkinOver(p, s, r, true) - s.Height - play / 2 + lift, Airfoil.Side(o, x, false) + SkinOver(p, s, r, false) + s.Height + play / 2 + lift);
        }
        var e = Edge(a.At); var f = Edge(b.At); double x0 = a.Thick * k / 2 + play / 2, x1 = run - b.Thick * k / 2 - play / 2; if (x1 - x0 < 3) return null;
        P On(double x, bool top) { double t = x / run; return new(x, top ? e.Top + (f.Top - e.Top) * t : e.Low + (f.Low - e.Low) * t); }
        if (Math.Min(On(x0, true).Y - On(x0, false).Y, On(x1, true).Y - On(x1, false).Y) < 2) return null;
        P[] o4 = new[] { On(x0, false), On(x1, false), On(x1, true), On(x0, true) }.Select(q => new P(q.Y, -q.X)).ToArray();
        return new(name, o4, [], Label(name, o4, []), s.ShearWeb, 2);
    }

    /// <summary>The slot clearances on a fit test, mm.</summary>
    public static readonly double[] FitSteps = [.. Enumerable.Range(0, 10).Select(i => Math.Round(-0.15 + 0.05 * i, 2))];

    /// <summary>A comb for each size of spar in the project, with the same slot cut at ten clearances. The numbers are hundredths of a millimetre.</summary>
    public static List<Part> FitTest(Project p)
    {
        var r = new List<Part>(); double thick = p.Structure.RibThickness;
        foreach (var (w, h, tube) in p.Structure.Spars.Where(s => s.Kind is not (SparKind.FullHeight or SparKind.BoxHole)).Select(s => (s.Width, s.Kind is SparKind.Tube or SparKind.SlottedWeb ? 10 : s.Height, s.Kind == SparKind.Tube)).Distinct())
        {
            double pitch = Math.Max(w + 6, 13), deep = tube ? w : h, tall = deep + (tube ? 20 : 14); var cuts = new List<P[]>(); var marks = new List<P[]>();
            for (int i = 0; i < FitSteps.Length; i++)
            {
                double x = pitch * (i + 0.5) + 2, c = FitSteps[i]; var text = $"{Math.Round(c * 100):0}";
                cuts.Add(tube ? Geo.Circle(new(x, tall - 5 - w / 2), (w + c) / 2) : Geo.Rect(x - (w + c) / 2, tall - deep - c / 2, x + (w + c) / 2, tall + 5)); marks.AddRange(Stroke.Lines(text, new(x - text.Length * 1.4, 4), 3.5));
            }
            var piece = Geo.Pieces(Geo.Subtract([Geo.Rect(0, 0, pitch * FitSteps.Length + 4, tall)], cuts)).MaxBy(q => Geo.Area(q.Outer)); r.Add(new($"FIT{r.Count + 1}", piece.Outer, piece.Holes, marks, thick));
        }
        return r;
    }

    /// <summary>Template for the slant of a core's end where two panels meet at an angle, degrees from square.</summary>
    public static Part BevelGauge(double deg, string name)
    {
        double lean = Math.Tan(deg * Math.PI / 180) * 80; P[] o = [new(0, 0), new(100 + Math.Max(0, lean), 0), new(100 + Math.Max(0, -lean), 80), new(0, 80)]; return new(name, o, [], Stroke.Lines(name, new(8, 34), 6), 2);
    }

    /// <summary>Negative of the nose, for sanding the leading edge to shape.</summary>
    static Part Gauge(Station r, string name, double thickness)
    {
        var o = r.Outline(); var b = Geo.Bounds(o); double x1 = r.Chord * 0.3;
        var outer = Geo.Pieces(Geo.Subtract([Geo.Rect(-15, b.Y0 - 12, x1, b.Y1 + 12)], [o])).MaxBy(q => Geo.Area(q.Outer)).Outer;
        return new(name, outer, [], Stroke.Lines(name[11..], new(-11, b.Y1 + 4), 4), thickness);
    }

    /// <summary>shortcut: assumed diameter of a hand bow's wire, mm. Make it a setting if anyone uses a much thicker one.</summary>
    const double Wire = 0.4;

    /// <summary>Upper and lower guides for cutting a foam core by hand with a bow, with numbered marks so two people stay in step.</summary>
    public static List<Part> FoamTemplates(Station r, string name, double kerf, double thickness, double run = 30)
    {
        var o = r.Outline(); int n = o.Length / 2; var res = new List<Part>();
        foreach (bool upper in new[] { true, false })
        {
            int sign = upper ? 1 : -1; double d = Math.Max(0, kerf - Wire) / 2; // the wire melts foam beyond the guide it slides on, so the guide is larger than the core
            P[] edge = upper ? o[..(n + 1)].Reverse().ToArray() : o[n..]; // nose to tail
            var line = edge.Select((q, i) => { var t = (edge[Math.Min(i + 1, edge.Length - 1)] - edge[Math.Max(i - 1, 0)]).Unit; return q + t.Left * (sign * d); }).ToArray();
            double back = upper ? line.Min(q => q.Y) - 25 : line.Max(q => q.Y) + 25;
            P[] ring = [new(-run, back), new(-run, line[0].Y), .. line, new(r.Chord + run, line[^1].Y), new(r.Chord + run, back)];
            if (Geo.Area(ring) < 0) ring = ring.Reverse().ToArray();
            var marks = Stroke.Lines($"{name} {(upper ? "TOP" : "BOTTOM")}", new(r.Chord * 0.3, back + (upper ? 4 : -9)), 5);
            for (int i = 0; i <= 10; i++)
            {
                double x = r.Chord * i / 10, y = Airfoil.Side(o, x, upper) + sign * d;
                marks.Add([new(x, y - sign * 1), new(x, y - sign * 5)]); marks.AddRange(Stroke.Lines($"{i}", new(x - 1, y - (upper ? 9.5 : -6.5)), 3));
            }
            res.Add(new($"{name} {(upper ? "top" : "bottom")}", Geo.Simplify(ring, 0.004, true), [], marks, thickness));
        }
        return res;
    }

    static List<P[]> Label(string text, P[] outer, List<P[]> holes)
    {
        // Try sizes and places until the text sits on wood.
        var b = Geo.Bounds(outer);
        foreach (double h in new[] { 5.0, 3.5, 2.5, 1.8 })
        {
            double w = text.Length * h * 0.8;
            for (int i = 1; i < 60; i++)
                for (int j = 1; j < 8; j++)
                {
                    double x = b.X0 + (b.W - w) * i / 60, y = b.Y0 + (b.H - h) * j / 8;
                    var box = Geo.Rect(x - 0.6, y - 0.6, x + w + 0.6, y + h + 0.6);
                    if (box.All(q => Geo.Contains(outer, q)) && Math.Abs(Geo.Area(Geo.Intersect([box], [outer, .. holes])) - Geo.Area(box)) < 0.01) return Stroke.Lines(text, new(x, y), h);
                }
        }
        return [];
    }

    /// <summary>Mass of the cut parts for the whole wing, grams.</summary>
    public static double MassG(IEnumerable<Part> parts, double density) => parts.Sum(q => q.Area * q.Thickness * q.Quantity * (q.Density > 0 ? q.Density : density)) * 1e-6;
}

/// <summary>Single-line letters for engraving. Each letter is drawn on a 3 x 6 grid; "|" lifts the pen.</summary>
public static class Stroke
{
    static readonly Dictionary<char, string> Glyphs = new()
    {
        ['0'] = "00 30 36 06 00", ['1'] = "05 16 10|00 20", ['2'] = "06 36 33 03 00 30", ['3'] = "06 36 30 00|03 33", ['4'] = "06 03 33|36 30",
        ['5'] = "36 06 03 33 30 00", ['6'] = "36 06 00 30 33 03", ['7'] = "06 36 10", ['8'] = "00 30 36 06 00|03 33", ['9'] = "00 30 36 06 03 33",
        ['A'] = "00 04 16 26 34 30|02 32", ['B'] = "00 06 26 35 34 23 03|23 32 31 20 00", ['C'] = "36 06 00 30", ['D'] = "00 06 26 34 32 20 00", ['E'] = "36 06 00 30|03 23",
        ['F'] = "36 06 00|03 23", ['G'] = "36 06 00 30 33 13", ['H'] = "00 06|30 36|03 33", ['I'] = "10 16", ['K'] = "00 06|36 03 30", ['L'] = "06 00 30", ['M'] = "00 06 13 36 30",
        ['N'] = "00 06 30 36", ['O'] = "00 30 36 06 00", ['P'] = "00 06 36 33 03", ['R'] = "00 06 36 33 03 30", ['S'] = "36 06 03 33 30 00", ['T'] = "06 36|16 10",
        ['U'] = "06 00 30 36", ['V'] = "06 10 36", ['W'] = "06 00 13 30 36", ['X'] = "00 36|06 30", ['Y'] = "06 13 36|13 10", ['Z'] = "06 36 00 30", ['-'] = "03 33", ['J'] = "36 30 00 02", ['Q'] = "00 30 36 06 00|12 30",
    };

    public static List<P[]> Lines(string text, P at, double height)
    {
        double k = height / 6; var r = new List<P[]>();
        foreach (var (ch, i) in text.ToUpperInvariant().Select((c, i) => (c, i)))
            if (Glyphs.TryGetValue(ch, out var g))
                r.AddRange(g.Split('|').Select(l => l.Split(' ').Select(q => at + new P((q[0] - '0') * k + i * height * 0.8, (q[1] - '0') * k)).ToArray()));
        return r;
    }
}
