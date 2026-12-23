using System.Text;
using netDxf;
using netDxf.Entities;
using netDxf.Header;
using netDxf.Tables;

namespace WingProfiler.Core;

public static class Export
{
    static string F(FormattableString s) => FormattableString.Invariant(s);

    /// <summary>Closed polylines in mm on CUT and ENGRAVE layers. No splines, no blocks, no duplicates.</summary>
    public static void Dxf(string file, IEnumerable<Placed> parts, double sheetW = 0, double sheetH = 0)
    {
        var doc = new DxfDocument(DxfVersion.AutoCad2000); doc.DrawingVariables.InsUnits = netDxf.Units.DrawingUnits.Millimeters;
        Layer cut = new("CUT") { Color = AciColor.Red }, engrave = new("ENGRAVE") { Color = AciColor.Blue }, sheet = new("SHEET") { Color = AciColor.LightGray, Plot = false };
        void Add(P[] p, bool closed, Layer l) => doc.Entities.Add(new Polyline2D(p.Select(q => new Polyline2DVertex(q.X, q.Y)), closed) { Layer = l });
        foreach (var q in parts)
        {
            foreach (var r in q.Part.Rings) Add(q.Map(r), true, cut);
            foreach (var e in q.Part.Engrave) Add(q.Map(e), false, engrave);
        }
        if (sheetW > 0) Add(Geo.Rect(0, 0, sheetW, sheetH), true, sheet);
        doc.Save(file);
    }

    public static string Svg(IEnumerable<Placed> parts, double w, double h)
    {
        var b = new StringBuilder(F($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{w}mm\" height=\"{h}mm\" viewBox=\"0 0 {w} {h}\" fill=\"none\" stroke-width=\"0.1\">\n"));
        string Path(P[] p, bool closed) => "M" + string.Join("L", p.Select(q => F($"{q.X:0.###} {h - q.Y:0.###}"))) + (closed ? "Z" : "");
        foreach (var q in parts)
        {
            b.Append($"<g id=\"{System.Security.SecurityElement.Escape(q.Part.Name)}\"><path stroke=\"#ff0000\" d=\"{string.Concat(q.Part.Rings.Select(r => Path(q.Map(r), true)))}\"/>");
            if (q.Part.Engrave.Count > 0) b.Append($"<path stroke=\"#0000ff\" d=\"{string.Concat(q.Part.Engrave.Select(r => Path(q.Map(r), false)))}\"/>");
            b.Append("</g>\n");
        }
        return b.Append("</svg>\n").ToString();
    }

    /// <summary>HPGL for plotters and older laser cutters: 40 units per mm, pen 1 cuts, pen 2 engraves.</summary>
    public static string Hpgl(IEnumerable<Placed> parts)
    {
        var b = new StringBuilder("IN;PA;\n");
        void Line(int pen, P[] p, bool closed)
        {
            string C(P q) => $"{Math.Round(q.X * 40):0},{Math.Round(q.Y * 40):0}";
            b.Append($"SP{pen};PU{C(p[0])};PD{string.Join(",", p.Skip(1).Concat(closed ? [p[0]] : []).Select(C))};PU;\n");
        }
        var all = parts.ToList();
        foreach (var q in all) foreach (var e in q.Part.Engrave) Line(2, q.Map(e), false);
        foreach (var q in all) foreach (var r in q.Part.Rings.Reverse()) Line(1, q.Map(r), true);
        return b.Append("SP0;\n").ToString();
    }

    /// <summary>Watertight binary STL of the solid wing, mm.</summary>
    public static byte[] Stl(Project p, bool bothHalves)
    {
        var tri = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        var ys = p.Sections.Select(s => s.Y).ToList(); const int n = 60;
        Vector3[] Ring(double y)
        {
            var r = p.At(y); var at = p.Lift(y);
            double a = p.Sections[p.PanelAt(y)].Dihedral * Math.PI / 180, prev = y > 0 ? p.Sections[p.PanelAt(y - 1e-6)].Dihedral * Math.PI / 180 : 0;
            double mid = y <= 0 ? 0 : y >= p.HalfSpan ? prev : (a + prev) / 2; // mitre the joint between panels
            var o = r.Outline(n);
            if ((o[0] - o[^1]).Length < 0.02) { o[0] += new P(0, 0.05); o[^1] -= new P(0, 0.05); } // a knife edge has no volume to close
            return o.Select(q => { var w = r.ToWing(q); return new Vector3(w.X + r.LeX, at.X - w.Y * Math.Sin(mid), at.Y + w.Y * Math.Cos(mid)); }).ToArray();
        }
        var rings = ys.Select(Ring).ToList(); int m = rings[0].Length;
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { tri.Add((a, b, c)); tri.Add((a, c, d)); }
        for (int k = 0; k + 1 < rings.Count; k++)
            for (int i = 0; i < m; i++) { int j = (i + 1) % m; Quad(rings[k][i], rings[k][j], rings[k + 1][j], rings[k + 1][i]); }
        void Cap(Vector3[] r, bool flip) { for (int i = 0; i < m / 2; i++) { var q = (r[i], r[i + 1], r[m - 2 - i], r[m - 1 - i]); if (i + 1 >= m - 2 - i) { var t = (r[i], r[i + 1], r[m - 1 - i]); tri.Add(flip ? (t.Item1, t.Item3, t.Item2) : t); break; } if (flip) Quad(q.Item1, q.Item4, q.Item3, q.Item2); else Quad(q.Item1, q.Item2, q.Item3, q.Item4); } }
        if (!bothHalves) Cap(rings[0], true);
        Cap(rings[^1], false);
        if (bothHalves) tri.AddRange(tri.ToList().Select(t => (Mir(t.A), Mir(t.C), Mir(t.B))));
        static Vector3 Mir(Vector3 v) => new(v.X, -v.Y, v.Z);

        // Point the faces outwards whatever the ring direction was.
        if (tri.Sum(t => Vector3.DotProduct(t.A, Vector3.CrossProduct(t.B, t.C))) < 0) tri = tri.Select(t => (t.A, t.C, t.B)).ToList();
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write(new byte[80]); w.Write(tri.Count);
        foreach (var (a, b, c) in tri)
        {
            var nrm = Vector3.CrossProduct(b - a, c - a); if (nrm.Modulus() > 0) nrm.Normalize();
            foreach (var v in new[] { nrm, a, b, c }) { w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z); }
            w.Write((ushort)0);
        }
        return ms.ToArray();
    }

    /// <summary>Airfoil outline from a DXF: the longest polyline, or lines and arcs joined end to end.</summary>
    public static Airfoil AirfoilFromDxf(string file)
    {
        var doc = DxfDocument.Load(file) ?? throw new FormatException("This DXF version cannot be read. Save it as AutoCAD 2000 or newer.");
        var runs = doc.Entities.Polylines2D.Select(l => l.Vertexes.Select(v => new P(v.Position.X, v.Position.Y)).ToList())
            .Concat(doc.Entities.Splines.Select(s => s.PolygonalVertexes(200).Select(v => new P(v.X, v.Y)).ToList()))
            .Concat(doc.Entities.Lines.Select(l => new List<P> { new(l.StartPoint.X, l.StartPoint.Y), new(l.EndPoint.X, l.EndPoint.Y) }))
            .Where(r => r.Count > 1).OrderByDescending(r => Geo.Length(r)).ToList();
        if (runs.Count == 0) throw new FormatException("The DXF has no polylines, splines or lines.");
        var o = runs[0]; runs.RemoveAt(0);
        double tol = Geo.Bounds(o).W * 1e-3;
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var r in runs)
            {
                if ((r[0] - o[^1]).Length < tol) o.AddRange(r.Skip(1));
                else if ((r[^1] - o[^1]).Length < tol) o.AddRange(r.AsEnumerable().Reverse().Skip(1));
                else if ((r[^1] - o[0]).Length < tol) o.InsertRange(0, r.SkipLast(1));
                else if ((r[0] - o[0]).Length < tol) o.InsertRange(0, r.AsEnumerable().Reverse().SkipLast(1));
                else continue;
                runs.Remove(r); grew = true; break;
            }
        }
        // A closed outline can start anywhere; begin at the point furthest aft.
        if ((o[0] - o[^1]).Length < tol) { o.RemoveAt(o.Count - 1); int te = Enumerable.Range(0, o.Count).MaxBy(i => o[i].X); o = [.. o[te..], .. o[..(te + 1)]]; }
        return new Airfoil(Path.GetFileNameWithoutExtension(file), o, true);
    }
}
