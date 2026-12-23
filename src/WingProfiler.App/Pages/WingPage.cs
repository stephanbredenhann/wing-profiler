using Avalonia.Controls;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

public sealed class WingPage : IPage
{
    readonly ContentControl _left = new(), _right = new(), _facts = new(), _view = new(); readonly View3D _3d = new(); readonly Drawing _plan = new();
    readonly Chart _span = new() { Legend = true, Title = "Lift at the stall", XName = "root to tip", YName = "local CL", XFormat = "0%", YFormat = "0.0#" }, _sink = new() { Title = "Sink rate in a glide", XName = "airspeed, m/s", YName = "m/s", XFormat = "0", YFormat = "0.0#", NearestPoint = true };
    readonly Latest _run = new(), _mesh = new(), _look = new(); int _mode; double? _at; WingPolar? _polar; List<Series> _lines = []; readonly ContentControl _here = new();
    /// <summary>Opens the section at one place on the wing in the airfoil page (false) or the tunnel (true).</summary>
    public Action<LocalFlow, bool> OpenSection = (_, _) => { };
    public Control View { get; }

    public WingPage()
    {
        _plan.Extent = () => { if (Doc.Project.Problems().Count > 0) return default; var b = Geo.Bounds(Doc.Project.Plan().Outer); return new(b.X0 - b.W * 0.02, b.Y0 - 20, b.X1, b.Y1 + 10); }; _plan.Paint = PaintPlan; Ui.TitleTip(_plan, "The half wing from above. The wheel zooms, dragging pans, a double click fits."); Ui.TitleTip(_3d, "Drag to turn, the wheel zooms, a double click resets the view.");
        _span.Clicked = x => { _at = Math.Clamp(x, 0, 1); Here(); };
        var seg = Ui.Segments("wing-view", 0, i => { _mode = i; Show(); }, "Skin", "Structure", "Plan");
        var centre = new Grid { RowDefinitions = [new(GridLength.Auto), new(6, GridUnitType.Star), new(12, GridUnitType.Pixel), new(5, GridUnitType.Star)], Children = { seg, Ui.At(Ui.Sheet(_view), 0, 1), Ui.At(Ui.Sheet(new Grid { ColumnDefinitions = new("*,*"), Children = { _span, Ui.At(_sink, 1) } }), 0, 3) } };
        View = Ui.Page(Ui.Scroll(_left), centre, Ui.Scroll(_right));
    }

    public void Rebuild()
    {
        var p = Doc.Project; var foils = p.Airfoils.Keys.Select(k => (k, k)).ToArray();
        var cards = new StackPanel { Spacing = 12 };
        for (int k = 0; k < p.Sections.Count; k++)
        {
            int i = k; var s = p.Sections[i]; bool last = i == p.Sections.Count - 1; var rows = new List<Control>();
            if (i > 0) rows.Add(Ui.Number("From the root", () => s.Y, v => s.Y = v, Unit.Mm, 1, 1e5, 10));
            rows.Add(Ui.Number("Chord", () => s.Chord, v => s.Chord = v, Unit.Mm, 5, 1e4, 5));
            if (i > 0) rows.Add(Ui.Number("Leading edge back", () => s.LeX, v => s.LeX = v, Unit.Mm, -1e4, 1e4, 5, "How far this leading edge sits behind the one at the root."));
            rows.Add(Ui.Number("Twist", () => s.Twist, v => s.Twist = v, Unit.Deg, -20, 20, 0.5, "Negative at the tip is washout: the tip stalls last."));
            rows.Add(Ui.Choice("Airfoil", () => s.Airfoil, v => s.Airfoil = v, foils, "Send more sections here from the Airfoil page."));
            if (!last)
            {
                rows.Add(Ui.Number("Dihedral outboard", () => s.Dihedral, v => s.Dihedral = v, Unit.Deg, -45, 45, 0.5)); rows.Add(Ui.Number("Rib bays outboard", () => s.Bays, v => s.Bays = (int)Math.Round(v), Unit.None, 1, 200, 1));
                rows.Add(Ui.TextField("Rib positions", () => s.RibPositions, v => s.RibPositions = v, "Optional. Distances in mm from this section, for example: 0 30 90 160"));
            }
            var tools = new List<Control>();
            if (!last) tools.Add(Ui.Button("Add section after", () =>
            {
                if (p.Problems().Count > 0) { Files.Report(p.Problems()[0]); return; }
                var m = p.At((s.Y + p.Sections[i + 1].Y) / 2);
                p.Sections.Insert(i + 1, new() { Y = Math.Round(m.Y, 1), Chord = Math.Round(m.Chord, 1), LeX = Math.Round(m.LeX, 1), Twist = Math.Round(m.Twist, 2), Airfoil = p.Use(m.Foil), Dihedral = s.Dihedral, Bays = Math.Max(1, s.Bays / 2) }); s.Bays = Math.Max(1, s.Bays - s.Bays / 2); Doc.Commit(true);
            }, "link"));
            if (i > 0 && p.Sections.Count > 2) tools.Add(Ui.Button("Remove", () => { p.Sections.RemoveAt(i); Doc.Commit(true); }, "link"));
            rows.Add(Ui.Line(tools)); cards.Children.Add(Ui.Group(i == 0 ? "Root" : last ? "Tip" : $"Section {i + 1}", rows));
        }
        cards.Children.Add(Ui.Wrap(Ui.Button("Make elliptical", () => { if (p.Problems().Count > 0) { Files.Report(p.Problems()[0]); return; } p.MakeElliptical(); Doc.Commit(true); }, tip: "Keeps the span and root chord and replaces the sections with eight elliptical panels. Undo brings the old wing back.")));
        _left.Content = cards; var f = p.Flight;
        _right.Content = new StackPanel { Spacing = 12, Children = { Ui.Group("Flight", Ui.Number("Flying weight", () => f.MassG, v => f.MassG = v, Unit.None, 1, 1e6, 10, suffix: "g"), Ui.Number("Cruise speed", () => f.Speed, v => f.Speed = v, Unit.None, 1, 150, 0.5, suffix: "m/s"), Ui.Number("Field altitude", () => f.Altitude, v => f.Altitude = v, Unit.None, -400, 10000, 100, suffix: "m"),
            Ui.Number("Air smoothness", () => f.NCrit, v => f.NCrit = v, Unit.None, 1, 14, 0.5, "Ncrit. 9 is average, 11 to 13 calm, 4 to 7 rough."), Ui.Number("Balance point", () => f.CgPercent, v => f.CgPercent = v, Unit.Percent, 0, 100, 1, "Percent of the mean chord. 25 to 33 is usual with a tail; 15 to 20 for a flying wing."),
            Ui.Number("Other drag, CD", () => f.RestCD, v => f.RestCD = v, Unit.None, 0, 0.2, 0.001, "Fuselage, tail and undercarriage, on wing area. 0.005 for a clean glider, 0.02 to 0.04 for a trainer.")), _here.Free(), _facts.Free(), Ui.Note("Lifting-line method with section data from the neural model. Good for slender wings with little sweep.") } };
        Show(); Refresh();
    }

    void Show()
    {
        _view.Content = _mode == 2 ? _plan : _3d; _plan.InvalidateVisual(); var p = Doc.Snapshot(); _mesh.Cancel(); if (_mode == 2 || p.Problems().Count > 0) return; int mode = _mode;
        _mesh.Run(() => View3D.Build(p, mode == 0, mode == 1 ? PartMaker.Build(p).Ribs : null), m => _3d.Mesh = m);
    }

    public void Refresh()
    {
        var p = Doc.Snapshot(); Show(); _run.Cancel(); _polar = null; _here.Content = null;
        if (p.Problems() is { Count: > 0 } bad) { _facts.Content = Ui.Group("Fix first", bad.Select(b => (Control)Ui.Text(b, "bad", TextWrapping.Wrap))); return; }
        var w = p.Stats(); Facts(null);
        _run.Run(() => LiftingLine.Solve(p, step: 0.5), r =>
        {
            _polar = r; Facts(r); var st = r.Stall; double wt = p.Flight.MassG / 1000 * 9.80665, k = 2 * wt / (p.Flight.Density * w.Area / 1e6);
            _lines = [new("wing", r.Y.Zip(st.LocalCl, (y, c) => new P(y, c)).ToList(), Look.Series[0]), new("section limit", r.Y.Zip(st.LocalCl.Zip(st.Margin, (c, m) => c + m + 0.01), (y, c) => new P(y, c)).ToList(), Look.Series[1])]; _span.Series = _lines; Here();
            _span.YRange = (0, st.LocalCl.Zip(st.Margin, (c, m) => c + m).Max() * 1.15); _span.Marker = (r.StallAt, "stalls here first");
            _sink.XRange = (Math.Floor(Math.Sqrt(k / st.CL)), Math.Ceiling(Math.Sqrt(k / st.CL) * 3));
            _sink.Series = [new("Whole model", r.Flying.Where(q => q.CL > st.CL / 12).Select(q => { double v = Math.Sqrt(k / q.CL); return new P(v, v * (q.CD + p.Flight.RestCD) / q.CL); }).ToList(), Look.Series[0])];
        });
        void Facts(WingPolar? r)
        {
            var rows = new List<(string, string)> { ("Span", Ui.Len(w.Span, 0)), ("Area", Doc.Settings.Inches ? $"{w.Area / 645.16:0} sq in" : $"{w.Area / 1e4:0.0} dm²"), ("Aspect ratio", $"{w.AspectRatio:0.0}"), ("Mean chord", Ui.Len(w.Mac)), ("Wing loading", Doc.Settings.Inches ? $"{w.Loading * 0.3277:0.0} oz/sq ft" : $"{w.Loading:0.0} g/dm²"), ("Balance point", Ui.Len(w.CgX) + " back"), ("Quarter chord", Ui.Len(w.NeutralX) + " back"), ("Re root / tip", $"{Ui.Re(w.ReRoot)} / {Ui.Re(w.ReTip)}"), ("Cruise CL", $"{w.CruiseCL:0.00}") };
            if (r != null)
            {
                double k = 2 * p.Flight.MassG / 1000 * 9.80665 / (p.Flight.Density * w.Area / 1e6), rest = p.Flight.RestCD; var fly = r.Flying.Where(q => q.CL > 0.05).ToList(); var cr = r.AtCL(w.CruiseCL);
                rows.AddRange([("Cruise angle", $"{cr.Alpha + p.Sections[0].Twist:0.0}°"), ("Stall speed", $"{Math.Sqrt(k / r.Stall.CL):0.0} m/s"), ("Stalls first at", $"{r.StallAt:0%} span"), ("Span efficiency", $"{r.Efficiency(w.AspectRatio):0.00}")]);
                if (fly.Count > 0) { var best = fly.MaxBy(q => q.CL / (q.CD + rest))!; var sink = fly.MinBy(q => Math.Sqrt(k / q.CL) * (q.CD + rest) / q.CL)!; rows.AddRange([("Best glide", $"{best.CL / (best.CD + rest):0.0} at {Math.Sqrt(k / best.CL):0.0} m/s"), ("Least sink", $"{Math.Sqrt(k / sink.CL) * (sink.CD + rest) / sink.CL:0.00} at {Math.Sqrt(k / sink.CL):0.0} m/s")]); }
            }
            var say = new List<Control> { Ui.Group("Wing", Ui.Facts(rows)) }; if (r == null) { _facts.Content = Ui.Stack(say); return; }
            if (r.StallAt > 0.7) say.Add(Ui.Text("The wing stalls near the tip first and may drop a wing. Add washout or widen the tip.", "bad", TextWrapping.Wrap));
            double slow = p.Sections.Min(s => p.Flight.Re(s.Chord, LiftingLine.LevelSpeed(p, r.Stall.CL))); if (slow < 40_000) say.Add(Ui.Text($"The narrowest section stalls at Re {Ui.Re(slow)}. Section data are weak below about 40 k, so take the stall and sink figures as rough.", "bad", TextWrapping.Wrap));
            _facts.Content = Ui.Stack(say);
        }
    }

    /// <summary>What the section sees at the place clicked on the stall chart.</summary>
    void Here()
    {
        if (_at is not { } at || _polar is not { } w) return; var p = Doc.Snapshot();
        _look.Run(() => LiftingLine.Local(p, w, w.Stall, at), q => { _span.Series = [.. _lines, new($"{at:0%}", [new(at, q.CL)], Look.Ink, Dots: true)]; _here.Content = Ui.Group($"At {at:0%} of the half span, at the stall", Ui.Facts(("Section", q.Station.Foil.Name), ("Local chord", Ui.Len(q.Station.Chord)), ("Local speed", $"{q.Speed:0.0} m/s"), ("Local Re", Ui.Re(q.Re)), ("Local CL", $"{q.CL:0.00}"), ("Local angle", $"{q.Alpha:0.0}°")),
            Ui.Wrap(Ui.Button("Open in Airfoil", () => OpenSection(q, false)), Ui.Button("Open in Tunnel", () => OpenSection(q, true)))); });
    }

    void PaintPlan(Painter g)
    {
        var p = Doc.Project; if (p.Problems().Count > 0) return; var w = p.Stats(); var part = p.Plan(); g.Poly([part.Outer], Look.Bone, Look.Pen(Look.Ink, 1.4)); foreach (var m in part.Engrave) g.Line(m, Look.Pen(Look.Ash, 0.8));
        double cg = -w.CgX, nx = -w.NeutralX, len = p.HalfSpan * 0.05; g.Line(new(0, cg), new(len, cg), Look.Pen(Look.Series[0], 2)); g.Text(new(len, cg), "balance point", 6, 0, 12, Look.Ink);
        if (Math.Abs(cg - nx) * g.Scale > 14) { g.Line(new(0, nx), new(len, nx), Look.Pen(Look.Series[1], 2)); g.Text(new(len, nx), "quarter chord", 6, 0, 12, Look.Ink); }
        foreach (var s in p.Sections) g.Text(new(s.Y, -(s.LeX)), Ui.Len(s.Chord), 0, -10, 11, Look.Ash, 0.5, true);
    }
}
