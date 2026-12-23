using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

/// <summary>Everything drawn here is read back from the G-code that will be saved, not from the design.</summary>
public sealed class CutPage : IPage
{
    sealed record SheetJob(List<Placed> Parts, double Thickness, RouterJob Job, string Name);
    readonly ContentControl _left = new(), _right = new(), _centre = new(), _pick = new(); readonly Drawing _flat = new(), _side = new(), _top = new() { Pad = 18 }; readonly Slider _time = new() { Minimum = 0, Maximum = 1, Value = 1, SmallChange = 0.005 };
    readonly Latest _run = new(); int _mode, _sheet, _panel; bool _mirror; List<SheetJob> _sheets = []; List<string> _tooBig = [], _warnings = []; List<Part> _parts = []; HotWireJob? _hot; double[] _strips = [0, 0, 0];
    public Control View { get; }

    public CutPage()
    {
        _flat.Extent = () => _sheets.Count == 0 ? default : new(0, 0, Doc.Project.Router.SheetW, Doc.Project.Router.SheetH); _flat.Paint = PaintFlat; Ui.TitleTip(_flat, "The sheet, read back from the G-code. The wheel zooms, dragging pans, a double click fits."); _flat.Empty = "Laying out the parts";
        _side.Extent = () => _hot is not { Moves.Count: > 0 } h ? default : Geo.Bounds([.. h.Moves.Select(m => m.A1), .. h.Moves.Select(m => m.B1), new(h.Block.X0, h.Block.Y0), new(h.Block.X1, h.Block.Y1), new(0, 0)]); _side.Paint = PaintSide; Ui.TitleTip(_side, "The wire at both ends of the foam, read back from the G-code. The wheel zooms, dragging pans, a double click fits."); _side.Empty = "No wire path yet. See the checks on the right.";
        _top.Extent = () => _hot is not { Moves.Count: > 0 } h ? default : new(0, -Math.Max(h.Block.X1, h.Moves.Max(m => Math.Max(m.A1.X, m.B1.X))) - 5, Doc.Project.HotWire.Towers, 5); _top.Paint = PaintTop; Ui.TitleTip(_top, "The machine from above, with the wire between its towers. The wheel zooms, dragging pans, a double click fits.");
        _time.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { _flat.InvalidateVisual(); _side.InvalidateVisual(); _top.InvalidateVisual(); } };
        Avalonia.Automation.AutomationProperties.SetName(_time, "Position along the cut"); ToolTip.SetTip(_time, "Drag to replay the cut from the saved G-code.");
        var bar = new Grid { ColumnDefinitions = new("Auto,Auto,*"), Children = { _pick, Ui.At(Ui.Text("Replay", "label").With(t => t.Margin = new(16, 0, 10, 0)), 1), Ui.At(_time, 2) } };
        View = Ui.Page(Ui.Scroll(_left), new Grid { RowDefinitions = new("Auto,*"), Children = { bar, Ui.At(_centre, 0, 1) } }, Ui.Scroll(_right));
    }

    public void Rebuild()
    {
        var p = Doc.Project; var m = p.Router; var h = p.HotWire; var box = new StackPanel { Spacing = 12 };
        box.Children.Add(Ui.Segments("cut-kind", _mode, i => { if (i != _mode) { _mode = i; _time.Value = 1; Rebuild(); } }, "Ribs, flat", "Foam, hot wire"));
        if (_mode == 0)
        {
            bool laser = m.Kind == CutterKind.Laser;
            box.Children.Add(Ui.Group("Machine", [Ui.Choice("Cutter", () => m.Kind, v => { m.Kind = v; (m.Tool, m.Feed, m.Power, m.Gap) = v == CutterKind.Laser ? (0.15, 600, 800, 3) : (1.5, 500, 10000, 5); }, [(CutterKind.Laser, "Laser"), (CutterKind.Router, "Router")], null, true),
                Ui.Number(laser ? "Slit width (kerf)" : "Tool diameter", () => m.Tool, v => m.Tool = v, Unit.SmallMm, 0.01, 20, laser ? 0.01 : 0.1, "The path is moved outwards by half of this, so parts come out the right size."), Ui.Number("Cutting speed", () => m.Feed, v => m.Feed = v, Unit.None, 1, 30000, 50, suffix: "/min"),
                Ui.Number(laser ? "Cutting power, S" : "Spindle speed, S", () => m.Power, v => m.Power = v, Unit.None, 0, 60000, 10),
                .. laser ? new[] { Ui.Number("Passes", () => m.Passes, v => m.Passes = (int)Math.Round(v), Unit.None, 1, 20, 1), Ui.Number("Engraving power, S", () => m.EngravePower, v => m.EngravePower = v, Unit.None, 0, 60000, 10), Ui.Number("Engraving speed", () => m.EngraveFeed, v => m.EngraveFeed = v, Unit.None, 1, 60000, 100, suffix: "/min") }
                    : [Ui.Number("Plunge speed", () => m.Plunge, v => m.Plunge = v, Unit.None, 1, 10000, 10, suffix: "/min"), Ui.Number("Depth per pass", () => m.PassDepth, v => m.PassDepth = v, Unit.SmallMm, 0.05, 50, 0.5), Ui.Number("Cut below sheet", () => m.Overcut, v => m.Overcut = v, Unit.SmallMm, 0, 5, 0.1), Ui.Number("Safe height", () => m.SafeZ, v => m.SafeZ = v, Unit.SmallMm, 0.5, 200, 1), Ui.Number("Holding tabs", () => m.HoldTabs, v => m.HoldTabs = (int)Math.Round(v), Unit.None, 0, 20, 1), Ui.Number("Tab width", () => m.HoldTabWidth, v => m.HoldTabWidth = v, Unit.SmallMm, 0.5, 50, 0.5), Ui.Number("Tab height", () => m.HoldTabHeight, v => m.HoldTabHeight = v, Unit.SmallMm, 0.1, 20, 0.1), Ui.Toggle("Clear inside corners", () => m.Dogbones, v => m.Dogbones = v, "Takes a small extra bite into slot corners so square spars seat fully.")],
                Ui.Number("Bed width", () => m.BedW, v => m.BedW = v, Unit.Mm, 10, 1e4, 10), Ui.Number("Bed depth", () => m.BedH, v => m.BedH = v, Unit.Mm, 10, 1e4, 10)]));
            box.Children.Add(Ui.Group("Sheet", Ui.Number("Length, with the grain", () => m.SheetW, v => m.SheetW = v, Unit.Mm, 20, 1e4, 10), Ui.Number("Width", () => m.SheetH, v => m.SheetH = v, Unit.Mm, 10, 1e4, 5, "Width of the sheet, across the grain."), Ui.Number("Between parts", () => m.Gap, v => m.Gap = v, Unit.SmallMm, 0.2, 50, 0.5), Ui.Number("Edge margin", () => m.Margin, v => m.Margin = v, Unit.SmallMm, 0, 100, 1)));
            box.Children.Add(Ui.Group("Kerf test", Ui.Note("Cut ten 20 mm squares, push them together and measure the row. Kerf is 20 minus a tenth of that."), Ui.Button("Save test file", () => { var j = RouterCam.Coupon(m, p.Structure.RibThickness); if (j.Check.Ok) Files.Save("kerf-test.nc", "G-code", "nc", j.GCode); else Files.Report(j.Check.Errors[0]); })));
            box.Children.Add(Code(() => m.Header, v => m.Header = v, () => m.Footer, v => m.Footer = v));
        }
        else
        {
            var spans = Enumerable.Range(0, p.Sections.Count - 1).Select(i => (i, $"{i + 1}: {p.Sections[i].Y:0} to {p.Sections[i + 1].Y:0}")).ToArray(); _panel = Math.Min(_panel, spans.Length - 1);
            box.Children.Add(Ui.Group("Panel", Ui.Choice("Wing panel", () => _panel, v => { _panel = v; Refresh(); }, spans), Ui.Choice("Wing half", () => _mirror, v => { _mirror = v; Refresh(); }, [(false, "First"), (true, "Mirrored")], "The mirrored file has the panel's outboard end at the X/Y tower. Cut one of each."), Ui.Toggle("Cut spar slots and tubes", () => h.CutSpars, v => h.CutSpars = v),
                Ui.Number("Sheeting, top", () => h.SkinTop, v => h.SkinTop = v, Unit.SmallMm, 0, 20, 0.1), Ui.Number("Sheeting, bottom", () => h.SkinBottom, v => h.SkinBottom = v, Unit.SmallMm, 0, 20, 0.1), Ui.Number("Wood leading edge", () => h.CutLe, v => h.CutLe = v, Unit.SmallMm, 0, 200, 1), Ui.Number("Wood trailing edge", () => h.CutTe, v => h.CutTe = v, Unit.SmallMm, 0, 500, 1)));
            box.Children.Add(Ui.Group("Foam block", Ui.Number("Thickness", () => h.BlockThickness, v => h.BlockThickness = v, Unit.Mm, 5, 1000, 5, "Height of the foam block as it lies on the machine."), Ui.Number("From the X/Y tower", () => h.BlockGap, v => h.BlockGap = v, Unit.Mm, 0, 5000, 10), Ui.Number("From wire home", () => h.BlockX, v => h.BlockX = v, Unit.Mm, 0, 2000, 5), Ui.Number("Above wire home", () => h.BlockY, v => h.BlockY = v, Unit.Mm, 0, 1000, 5), Ui.Number("Waste, front and back", () => h.Margin, v => h.Margin = v, Unit.Mm, 2, 200, 1)));
            box.Children.Add(Ui.Group("Machine", Ui.Number("Between towers", () => h.Towers, v => h.Towers = v, Unit.Mm, 50, 10000, 10), Ui.Number("X travel", () => h.TravelX, v => h.TravelX = v, Unit.Mm, 20, 5000, 10), Ui.Number("Y travel", () => h.TravelY, v => h.TravelY = v, Unit.Mm, 20, 5000, 10), Ui.TextField("Axis letters", () => h.Axes, v => h.Axes = v.Trim().ToUpperInvariant(), "First tower X and Y, then second tower. XYUV for LinuxCNC, XYZA for most grbl boards."),
                Ui.Choice("Feed words", () => h.FeedMode, v => h.FeedMode = v, [(FeedMode.InverseTime, "G93, time"), (FeedMode.AllAxes, "G94, all axes"), (FeedMode.XyDistance, "G94, X and Y")], "G93 keeps both wire ends in step on any controller that has it. Use G94 only if yours rejects G93."), Ui.Number("Cutting speed", () => h.Feed, v => h.Feed = v, Unit.None, 5, 10000, 10, "Speed of the faster end inside the foam.", "/min"), Ui.Number("Moving speed", () => h.TravelFeed, v => h.TravelFeed = v, Unit.None, 5, 20000, 50, suffix: "/min"), Ui.Number("Fastest tower speed", () => h.MaxFeed, v => h.MaxFeed = v, Unit.None, 5, 20000, 50, suffix: "/min"), Ui.Number("Wire heat, S", () => h.Heat, v => h.Heat = v, Unit.None, 0, 10000, 10, "0 if you set the heat by hand."), Ui.Number("Warm-up", () => h.WarmUp, v => h.WarmUp = v, Unit.None, 0, 120, 1, suffix: "s")));
            box.Children.Add(Ui.Group("Kerf", Ui.Number("Melted width", () => h.Kerf, v => h.Kerf = v, Unit.SmallMm, 0, 10, 0.1), Ui.Number("Measured at", () => h.KerfFeed, v => h.KerfFeed = v, Unit.None, 5, 10000, 10, suffix: "/min"), Ui.Number("Growth when slower", () => h.KerfPower, v => h.KerfPower = v, Unit.None, 0, 2, 0.05, "0 = same width at any speed. 1 = half the speed melts twice as much. The test cut measures it."), Ui.Note("Cut the test file in scrap foam at least 50 mm thick, then enter the thickness of the three strips, slowest first."),
                Ui.Button("Save test file", () => { var c = HotWireCam.Coupon(h); if (c.Check.Ok) Files.Save("foam-kerf-test.nc", "G-code", "nc", c.GCode); else Files.Report(c.Check.Errors[0]); }), Strip(0), Strip(1), Strip(2), Ui.Button("Set kerf from strips", () => { try { var (k, n) = HotWireCam.FitKerf(h, HotWireCam.Coupon(h).Feeds, _strips); (h.Kerf, h.KerfPower) = (Math.Round(k, 3), Math.Round(Math.Clamp(n, 0, 2), 3)); Doc.Commit(true); Files.Report($"Kerf set to {h.Kerf} mm, growth {h.KerfPower}."); } catch (FormatException e) { Files.Report(e.Message); } })));
            box.Children.Add(Code(() => h.Header, v => h.Header = v, () => h.Footer, v => h.Footer = v));
            Control Strip(int i) => Ui.Number($"Strip {i + 1}", () => _strips[i], v => _strips[i] = v, Unit.SmallMm, 0, 10, 0.1);
        }
        _left.Content = box; foreach (var c in new[] { _flat, _side, _top }) c.Free();
        _centre.Content = _mode == 0 ? Ui.Sheet(_flat) : new Grid { RowDefinitions = [new(3, GridUnitType.Star), new(12, GridUnitType.Pixel), new(2, GridUnitType.Star)], Children = { Ui.Sheet(_side), Ui.At(Ui.Sheet(_top), 0, 2) } };
        Refresh();
        static Control Code(Func<string> h, Action<string> sh, Func<string> f, Action<string> sf) => Ui.Group("Your own G-code", Ui.TextField("After the start", h, sh, "Lines added near the top of every file.", true), Ui.TextField("Before the end", f, sf, "Lines added before M2.", true));
    }

    public void Refresh()
    {
        _right.IsEnabled = false; // the old files no longer match the settings; saving waits for the new ones
        var p = Doc.Snapshot(); int panel = Math.Min(_panel, p.Sections.Count - 2); bool mir = _mirror;
        if (_mode == 1) { _run.Run(() => HotWireCam.Generate(p, panel, mir), j => { _right.IsEnabled = true; _hot = j; _side.InvalidateVisual(); _top.InvalidateVisual(); _pick.Content = null; RightHot(); }, Fail); return; }
        _run.Run(() =>
        {
            var b = PartMaker.Build(p); var m = p.Router; var jobs = new List<SheetJob>(); var big = new List<string>();
            foreach (var g in b.Parts.GroupBy(q => q.Thickness))
            {
                var (placed, tooBig) = Nest.Pack(g, m.SheetW, m.SheetH, Math.Max(m.Gap, m.Tool * 1.2), m.Margin); big.AddRange(tooBig);
                jobs.AddRange(placed.GroupBy(q => q.Sheet).AsParallel().AsOrdered().Select(s => { var l = s.ToList(); var name = $"{p.Name}, {g.Key:0.##} mm, sheet {s.Key + 1}"; return new SheetJob(l, g.Key, RouterCam.Generate(m, l, g.Key, name), name); }));
            }
            return (b.Parts, b.Warnings, Jobs: jobs, Big: big);
        }, r => { _right.IsEnabled = true; (_parts, _warnings, _sheets, _tooBig) = (r.Parts, r.Warnings, r.Jobs, r.Big); _sheet = Math.Clamp(_sheet, 0, Math.Max(0, _sheets.Count - 1)); PickSheet(); _flat.InvalidateVisual(); RightFlat(); }, Fail);
        void Fail(Exception e) { _right.IsEnabled = true; _sheets = []; _hot = null; _right.Content = Ui.Group("Checks", Ui.Text(e.Message, "bad", TextWrapping.Wrap)); }
    }

    void PickSheet() => _pick.Content = _sheets.Count < 2 ? null : Ui.Line(Ui.Button("‹", () => Go(-1), "ghost", "Previous sheet"), Ui.Text($"Sheet {_sheet + 1} of {_sheets.Count}", "label"), Ui.Button("›", () => Go(1), "ghost", "Next sheet"));
    void Go(int d) { _sheet = Math.Clamp(_sheet + d, 0, _sheets.Count - 1); PickSheet(); _flat.Fit(); RightFlat(); }

    static Control Checks(Check c, IEnumerable<string> more, string ready)
    {
        var rows = new List<Control> { Ui.Text(c.Ok ? ready : "Not safe to cut", c.Ok ? "good" : "bad") };
        rows.AddRange(c.Errors.Distinct().Select(e => Ui.Text("Stop: " + e, "bad", TextWrapping.Wrap))); rows.AddRange(c.Warnings.Concat(more).Distinct().Take(10).Select(e => Ui.Text("Note: " + e, "", TextWrapping.Wrap))); rows.AddRange(c.Notes.Select(e => Ui.Text(e, "dim", TextWrapping.Wrap)));
        return Ui.Group("Checks", rows);
    }

    static string Time(double min) => min < 1 ? $"{min * 60:0} s" : $"{(int)min} min {(int)(min % 1 * 60):00} s";
    static Button Save(string text, bool ok, Action a, string cls = "") => Ui.Button(text, a, cls).With(b => b.IsEnabled = ok);

    void RightFlat()
    {
        if (_sheets.Count == 0) { _right.Content = Ui.Group("Checks", _warnings.Concat(_tooBig.Select(n => $"{n} does not fit on the sheet.")).DefaultIfEmpty("There are no parts.").Select(w => (Control)Ui.Text(w, "bad", TextWrapping.Wrap))); return; }
        var j = _sheets[_sheet]; var m = Doc.Project.Router; var name = Doc.Project.Name; var big = _tooBig.Select(n => $"{n} does not fit on the sheet and is left out."); bool all = _sheets.All(s => s.Job.Check.Ok);
        double used = j.Parts.Sum(q => q.Part.Area) / (m.SheetW * m.SheetH); string part = _sheets.Count > 1 ? $" sheet {_sheet + 1}" : "";
        _right.Content = new StackPanel { Spacing = 12, Children = {
            Checks(j.Job.Check, big.Concat(_warnings), "Ready to cut"),
            Ui.Group("This sheet", Ui.Facts(("Parts", $"{j.Parts.Count}"), ("Wood", Ui.Len(j.Thickness, 2)), ("Sheet used", $"{used:0%}"), ("Cutting time, about", Time(j.Job.Minutes)))),
            Ui.Group("Cut file", Ui.Wrap(Save("Save G-code", j.Job.Check.Ok, () => Files.Save($"{name}{part}.nc", "G-code", "nc", j.Job.GCode), "primary"), Save("Save all sheets", all && _sheets.Count > 1, () => Files.SaveSet(name, "G-code", "nc", _sheets.Select((s, i) => ($"sheet {i + 1}", s.Job.GCode)).ToList()))),
                Ui.Note("For LightBurn and other CAM programs, save a drawing. It holds true part sizes, so set the kerf there.")),
            Ui.Group("Drawings", Ui.Wrap(Ui.Button("DXF", () => Files.Save($"{name}{part}.dxf", "DXF", "dxf", f => Export.Dxf(f, j.Parts))), Ui.Button("SVG", () => Files.Save($"{name}{part}.svg", "SVG", "svg", Export.Svg(j.Parts, m.SheetW, m.SheetH))), Ui.Button("HPGL", () => Files.Save($"{name}{part}.plt", "HPGL", "plt", Export.Hpgl(j.Parts))))),
            Printing() } };
    }

    Control Printing()
    {
        var p = Doc.Project; if (p.Problems() is { Count: > 0 } bad) return Ui.Group("Print and 3D", Ui.Text(bad[0], "bad", TextWrapping.Wrap)); var plan = p.Plan(); List<Placed> One(Part q) { var b = q.Bounds; return [new(q, 0, new(5 - b.X0, 5 - b.Y0), false)]; }
        List<Placed> Column(IEnumerable<Part> q) { double y = 5; var r = new List<Placed>(); foreach (var t in q) { var b = t.Bounds; r.Add(new(t, 0, new(5 - b.X0, y - b.Y0), false)); y += b.H + 6; } return r; }
        return Ui.Group("Print and 3D", Ui.Note("Pages are full size with join marks and a 100 mm check line."), Ui.Wrap(
            Ui.Button("Ribs, PDF", () => Files.Save(p.Name + " ribs.pdf", "PDF", "pdf", f => Pdf.Tiled(f, Column(PartMaker.Build(Doc.Snapshot()).Parts), p.Name + " ribs", Doc.Settings.Inches))), Ui.Button("Plan, PDF", () => { Files.Save(p.Name + " plan.pdf", "PDF", "pdf", f => Pdf.Tiled(f, One(plan), p.Name + " plan", Doc.Settings.Inches)); }), Ui.Button("Plan, DXF", () => { Files.Save(p.Name + " plan.dxf", "DXF", "dxf", f => Export.Dxf(f, One(plan))); }),
            Ui.Button("Solid wing, STL", () => Files.Save(p.Name + ".stl", "STL", "stl", f => File.WriteAllBytes(f, Export.Stl(Doc.Snapshot(), true)))), Ui.Button("Half wing, STL", () => Files.Save(p.Name + " half.stl", "STL", "stl", f => File.WriteAllBytes(f, Export.Stl(Doc.Snapshot(), false))))));
    }

    void RightHot()
    {
        if (_hot is not { } j) return; var p = Doc.Project; var name = $"{p.Name} panel {_panel + 1}{(_mirror ? " mirrored" : "")}"; var r0 = p.Problems().Count == 0 ? p.At(p.Sections[_panel].Y) : null; var r1 = r0 == null ? null : p.At(p.Sections[_panel + 1].Y);
        List<Part> T() => [.. PartMaker.FoamTemplates(r0!, "ROOT", p.HotWire.Kerf, 2), .. PartMaker.FoamTemplates(r1!, "TIP", p.HotWire.Kerf, 2)];
        List<Placed> Col() { double y = 5; var r = new List<Placed>(); foreach (var t in T()) { var b = t.Bounds; r.Add(new(t, 0, new(5 - b.X0, y - b.Y0), false)); y += b.H + 6; } return r; }
        _right.Content = new StackPanel { Spacing = 12, Children = { Checks(j.Check, [], "Ready to cut"),
            Ui.Group("This panel", Ui.Facts(("Foam block", $"{j.Block.W:0} x {j.PanelLength:0} x {j.Block.H:0}"), ("Kerf at X/Y end", Ui.Len(j.NearKerf, 2)), ("Kerf at far end", Ui.Len(j.FarKerf, 2)), ("Cutting time, about", Time(j.Minutes)), ("Lines", $"{j.Moves.Count}"))),
            Ui.Group("Cut file", Ui.Wrap(Save("Save G-code", j.Check.Ok, () => Files.Save(name + ".nc", "G-code", "nc", j.GCode), "primary"), Save("Save whole wing", j.Check.Ok, SaveWing)), Ui.Note("Run it once with the wire cold and no foam before the first real cut.")),
            Ui.Group("Cutting by hand", Ui.Note("Top and bottom guides with numbered marks, for a bow and two people."), Ui.Wrap(Ui.Button("Guides, DXF", () => { if (r0 != null) Files.Save(name + " guides.dxf", "DXF", "dxf", f => Export.Dxf(f, Col())); }), Ui.Button("Guides, PDF", () => { if (r0 != null) Files.Save(name + " guides.pdf", "PDF", "pdf", f => Pdf.Tiled(f, Col(), name + " guides", Doc.Settings.Inches)); }))),
            Printing() } };
    }

    void SaveWing()
    {
        var p = Doc.Snapshot(); var jobs = Enumerable.Range(0, p.Sections.Count - 1).SelectMany(i => new[] { false, true }.Select(m => (Name: $"panel {i + 1}{(m ? " mirrored" : "")}", Job: HotWireCam.Generate(p, i, m)))).ToList();
        if (jobs.FirstOrDefault(j => !j.Job.Check.Ok) is { Job: not null } bad) { Files.Report($"Nothing saved. {bad.Name}: {bad.Job.Check.Errors[0]}"); return; }
        Files.SaveSet(p.Name, "G-code", "nc", jobs.Select(j => (j.Name, j.Job.GCode)).ToList());
    }

    static readonly IPen Rapid = Look.Pen(Look.Mist, 0.8, new DashStyle([3, 3], 0));

    void PaintFlat(Painter g)
    {
        if (_sheets.Count == 0) return; var j = _sheets[_sheet]; var m = Doc.Project.Router; g.Poly([Geo.Rect(0, 0, m.SheetW, m.SheetH)], Look.Bone, Look.Pen(Look.Stone));
        foreach (var q in j.Parts) g.Poly(q.Part.Rings.Select(q.Map).ToList(), Look.Wood, Look.Pen(Look.Amber, 0.8));
        double total = j.Job.Moves.Sum(q => q.Seconds), until = total * _time.Value, t = 0; List<P> run = []; int kind = -1; P head = default;
        void Flush() { if (run.Count > 1) g.Line(run, kind == 0 ? Rapid : Look.Pen(kind == 1 ? Look.Series[1] : Look.Ink, 1.2)); run = []; }
        bool laser = m.Kind == CutterKind.Laser;
        foreach (var q in j.Job.Moves)
        {
            if (t > until) break; t += q.Seconds; int k = q.Rapid || (laser && !q.On) ? 0 : (laser ? q.Power < m.Power : q.Z1 >= -0.31) ? 1 : 2; if (k == 0 && _time.Value >= 1) { Flush(); kind = -1; head = q.A1; continue; }
            if (k != kind) { Flush(); kind = k; run.Add(q.A0); }
            head = q.A1; run.Add(head);
        }
        Flush(); if (_time.Value < 1) g.Dot(head, 5, Look.Series[0]);
        g.Text(new(0, 0), "0, 0", 0, 12, 11, null, 0, true); g.Text(new(m.SheetW, 0), $"{Ui.Len(m.SheetW, 0)} x {Ui.Len(m.SheetH, 0)}, grain runs lengthwise", 0, 12, 11, null, 1, true);
    }

    (P A, P B, P Near, P Far) WireAt()
    {
        var j = _hot!; var h = Doc.Project.HotWire; double left = j.Moves.Sum(q => q.Seconds) * _time.Value; P a = default, b = default;
        foreach (var q in j.Moves) { double k = q.Seconds <= 0 ? 1 : Math.Min(1, left / q.Seconds); a = P.Lerp(q.A0, q.A1, k); b = P.Lerp(q.B0, q.B1, k); left -= q.Seconds; if (left <= 0) break; }
        P F(double z) => P.Lerp(a, b, z / h.Towers); return (a, b, F(h.BlockGap), F(h.BlockGap + j.PanelLength));
    }

    void PaintSide(Painter g)
    {
        if (_hot is not { Moves.Count: > 0 } j) return; var h = Doc.Project.HotWire; var b = j.Block; g.Poly([Geo.Rect(b.X0, b.Y0, b.X1, b.Y1)], Look.Bone, Look.Pen(Look.Stone));
        g.Poly([j.FarCore], Look.Foam, null); g.Poly([j.NearCore], Look.Foam, null);
        var near = j.Moves.Select(q => P.Lerp(q.A1, q.B1, h.BlockGap / h.Towers)).ToList(); var far = j.Moves.Select(q => P.Lerp(q.A1, q.B1, (h.BlockGap + j.PanelLength) / h.Towers)).ToList();
        g.Line(j.Moves.Select(q => q.A1).ToList(), Rapid); g.Line(j.Moves.Select(q => q.B1).ToList(), Rapid); g.Line(far, Look.Pen(Look.Series[1], 1.6)); g.Line(near, Look.Pen(Look.Series[0], 1.6));
        var w = WireAt(); if (_time.Value < 1) { g.Line(w.A, w.B, Look.Pen(Look.Crimson, 1.4)); g.Dot(w.Near, 4, Look.Series[0]); g.Dot(w.Far, 4, Look.Series[1]); }
        g.Dot(new(0, 0), 3, Look.Ink); g.Text(new(0, 0), "wire home", 8, 0);
        double x = 14; foreach (var (t, c) in new[] { ("wire at the near face", Look.Series[0]), ("wire at the far face", Look.Series[1]), ("towers", Look.Mist) }) { g.Ctx.DrawLine(Look.Pen(c, 3), new(x, 18), new(x + 14, 18)); var f = Look.Text(t, 12); g.Ctx.DrawText(f, new(x + 20, 18 - f.Height / 2)); x += f.Width + 40; }
    }

    void PaintTop(Painter g)
    {
        if (_hot is not { Moves.Count: > 0 } j) return; var h = Doc.Project.HotWire; var b = j.Block; double z0 = h.BlockGap, z1 = z0 + j.PanelLength, deep = _top.Extent!().Y0;
        g.Poly([Geo.Rect(z0, -b.X1, z1, -b.X0)], Look.Bone, Look.Pen(Look.Stone)); var n = Geo.Bounds(j.NearCore); var f = Geo.Bounds(j.FarCore);
        g.Poly([[new(z0, -n.X0), new(z0, -n.X1), new(z1, -f.X1), new(z1, -f.X0)]], Look.Foam, Look.Pen(Look.Ink, 1)); g.Line(new(0, 0), new(0, deep), Look.Pen(Look.Ink, 3)); g.Line(new(h.Towers, 0), new(h.Towers, deep), Look.Pen(Look.Ink, 3));
        var w = WireAt(); g.Line(new(0, -w.A.X), new(h.Towers, -w.B.X), Look.Pen(Look.Crimson, 1.4)); if (h.Axes.Length == 4) { g.Text(new(0, deep), h.Axes[..2], 8, -8, 11, null, 0, true); g.Text(new(h.Towers, deep), h.Axes[2..], -8, -8, 11, null, 1, true); }
        g.Ctx.DrawText(Look.Text("From above. The trailing edge faces wire home.", 12), new(12, 6));
    }
}
