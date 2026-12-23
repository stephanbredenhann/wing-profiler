using Avalonia.Controls;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

public sealed class StructurePage : IPage
{
    readonly ContentControl _left = new(), _right = new(); readonly Drawing _rib = new(), _plan = new() { Pad = 20 }; readonly Latest _run = new(); readonly TextBlock _title = Ui.Text("", "h");
    (List<Part> Parts, List<RibResult> Ribs, List<string> Warnings) _built = ([], [], []); int _pick;
    public Control View { get; }

    public StructurePage()
    {
        _rib.Extent = () => _built.Ribs.Count == 0 ? default : Geo.Bounds(_built.Ribs[Pick].Parts.SelectMany(q => q.Outer).Concat(_built.Ribs[Pick].Outline)); _rib.Paint = PaintRib; Ui.TitleTip(_rib, "The rib as it will be cut. The wheel zooms, dragging pans, a double click fits.");
        _plan.Extent = () => Doc.Project.Problems().Count > 0 ? default : Geo.Bounds(Doc.Project.Plan().Outer); _plan.Paint = PaintPlan; Ui.TitleTip(_plan, "Click a rib to see it above. The wheel zooms, dragging pans, a double click fits.");
        _plan.Clicked = (q, _) => { if (_built.Ribs.Count == 0) return; _pick = Enumerable.Range(0, _built.Ribs.Count).MinBy(i => Math.Abs(_built.Ribs[i].Station.Y - q.X)); Refit(); };
        var nav = new DockPanel { Margin = new(0, 0, 0, 6), Children = { Ui.Line(Ui.Button("Previous rib", () => { _pick--; Refit(); }, "ghost"), Ui.Button("Next rib", () => { _pick++; Refit(); }, "ghost")).Dock(Dock.Right), _title } };
        View = Ui.Page(Ui.Scroll(_left), new Grid { RowDefinitions = [new(GridLength.Auto), new(3, GridUnitType.Star), new(12, GridUnitType.Pixel), new(2, GridUnitType.Star)], Children = { nav, Ui.At(Ui.Sheet(_rib), 0, 1), Ui.At(Ui.Sheet(_plan), 0, 3) } }, Ui.Scroll(_right));
    }

    int Pick => Math.Clamp(_pick, 0, Math.Max(0, _built.Ribs.Count - 1));
    void Refit() { _pick = Pick; _rib.Fit(); _plan.InvalidateVisual(); Title(); }
    void Title() { if (_built.Ribs.Count == 0) { _title.Text = "No ribs"; return; } var r = _built.Ribs[Pick]; _title.Text = $"{r.Name}, {Ui.Len(r.Station.Y)} from the root"; }

    public void Rebuild()
    {
        var s = Doc.Project.Structure;
        var box = new StackPanel { Spacing = 12 };
        box.Children.Add(Ui.Group("Ribs", Ui.Number("Thickness", () => s.RibThickness, v => s.RibThickness = v, Unit.SmallMm, 0.2, 50, 0.5, "Thickness of the sheet the ribs are cut from."), Ui.Number("Slot clearance", () => s.Clearance, v => s.Clearance = v, Unit.SmallMm, -1, 2, 0.05, "Added to every slot and hole so glued parts slide in. The cutter's own width is handled on the Cut page."), Ui.Number("Wood density", () => s.Density, v => s.Density = v, Unit.None, 20, 2000, 10, suffix: "kg/m³"), Ui.Toggle("Half ribs between full ribs", () => s.HalfRibs, v => s.HalfRibs = v), Ui.Number("Half ribs end at", () => s.HalfRibEnd, v => s.HalfRibEnd = v, Unit.Percent, 5, 95, 1), Ui.Toggle("Nose gauges for sanding", () => s.Gauges, v => s.Gauges = v)));
        box.Children.Add(Ui.Group("Edges", Ui.Choice("Leading edge", () => s.LeadingEdge, v => s.LeadingEdge = v, [(LeKind.None, "None"), (LeKind.Strip, "Square strip"), (LeKind.Dowel, "Round rod")]), Ui.Number("Strip or rod size", () => s.LeadingEdgeSize, v => s.LeadingEdgeSize = v, Unit.SmallMm, 0.5, 100, 0.5), Ui.Number("Trailing edge, root", () => s.TrailingEdgeRoot, v => s.TrailingEdgeRoot = v, Unit.SmallMm, 0, 500, 1), Ui.Number("Trailing edge, tip", () => s.TrailingEdgeTip, v => s.TrailingEdgeTip = v, Unit.SmallMm, 0, 500, 1)));
        for (int i = 0; i < s.Spars.Count; i++)
        {
            var q = s.Spars[i]; bool round = q.Kind == SparKind.Tube;
            var rows = new List<Control> { Ui.Choice("Type", () => q.Kind, v => q.Kind = v, [(SparKind.TopAndBottom, "Top + bottom"), (SparKind.TopStrip, "Top strip"), (SparKind.BottomStrip, "Bottom strip"), (SparKind.Tube, "Round tube"), (SparKind.BoxHole, "Box or wiring"), (SparKind.SlottedWeb, "Slotted web"), (SparKind.FullHeight, "Full height")], "Slotted web makes interlocking egg-crate parts. Full height splits the ribs in two.", true), Ui.Number(round ? "Diameter" : "Width", () => q.Width, v => q.Width = v, Unit.SmallMm, 0.2, 200, 0.5, round ? null : "Size of the spar along the chord.") };
            if (q.Kind is not (SparKind.Tube or SparKind.SlottedWeb or SparKind.FullHeight)) rows.Add(Ui.Number("Height", () => q.Height, v => q.Height = v, Unit.SmallMm, 0.2, 200, 0.5, "Size of the spar up and down."));
            rows.AddRange([Ui.Number("At chord, inboard", () => q.Root, v => q.Root = v, Unit.Percent, 0, 100, 1), Ui.Number("At chord, outboard", () => q.Tip, v => q.Tip = v, Unit.Percent, 0, 100, 1), Ui.Number("Starts at span", () => q.From, v => q.From = v, Unit.Percent, 0, 100, 5), Ui.Number("Ends at span", () => q.To, v => q.To = v, Unit.Percent, 0, 100, 5), Ui.Toggle("One straight stick", () => q.Straight, v => q.Straight = v, "On: a straight line between its two ends, even across a cranked wing. Off: follows the chord percentage at each rib.")]);
            if (q.Kind is SparKind.Tube or SparKind.BoxHole) rows.Add(Ui.Number("Raise by", () => q.Offset, v => q.Offset = v, Unit.SmallMm, -100, 100, 0.5)); int k = i;
            rows.Add(Ui.Line(Ui.Button("Remove spar", () => { s.Spars.RemoveAt(k); Doc.Commit(true); }, "link"))); box.Children.Add(Ui.Group($"Spar {i + 1}", rows));
        }
        for (int i = 0; i < s.Sheets.Count; i++)
        {
            var q = s.Sheets[i]; int k = i;
            box.Children.Add(Ui.Group($"Sheeting {i + 1}", Ui.Choice("Side", () => q.Side, v => q.Side = v, [(SheetSide.Both, "Both"), (SheetSide.Top, "Top"), (SheetSide.Bottom, "Bottom")]), Ui.Number("Thickness", () => q.Thickness, v => q.Thickness = v, Unit.SmallMm, 0.05, 20, 0.5, "Thickness of the skin. The ribs are cut down by this much, so the finished section keeps its shape."), Ui.Number("Starts at chord", () => q.Start, v => q.Start = v, Unit.Percent, 0, 100, 1), Ui.Number("Ends at chord", () => q.End, v => q.End = v, Unit.Percent, 0, 100, 1), Ui.Number("Starts at span", () => q.From, v => q.From = v, Unit.Percent, 0, 100, 5), Ui.Number("Ends at span", () => q.To, v => q.To = v, Unit.Percent, 0, 100, 5), Ui.Line(Ui.Button("Remove sheeting", () => { s.Sheets.RemoveAt(k); Doc.Commit(true); }, "link"))));
        }
        for (int i = 0; i < s.Surfaces.Count; i++)
        {
            var q = s.Surfaces[i]; int k = i;
            box.Children.Add(Ui.Group(i == 0 ? "Aileron or flap" : $"Aileron or flap {i + 1}", Ui.Number("Starts at span", () => q.From, v => q.From = v, Unit.Percent, 0, 100, 5), Ui.Number("Ends at span", () => q.To, v => q.To = v, Unit.Percent, 0, 100, 5), Ui.Number("Hinge, inboard", () => q.HingeRoot, v => q.HingeRoot = v, Unit.Percent, 30, 98, 1), Ui.Number("Hinge, outboard", () => q.HingeTip, v => q.HingeTip = v, Unit.Percent, 30, 98, 1), Ui.Number("Gap", () => q.Gap, v => q.Gap = v, Unit.SmallMm, 0, 50, 0.5), Ui.Number("Bevel", () => q.Bevel, v => q.Bevel = v, Unit.Deg, 0, 60, 5, "The surface is hinged at the top; this angle lets it swing down."), Ui.Line(Ui.Button("Remove surface", () => { s.Surfaces.RemoveAt(k); Doc.Commit(true); }, "link"))));
        }
        box.Children.Add(Ui.Wrap(Ui.Button("Add spar", () => { s.Spars.Add(new() { Root = 65, Tip = 65 }); Doc.Commit(true); }), Ui.Button("Add sheeting", () => { s.Sheets.Add(new()); Doc.Commit(true); }), Ui.Button("Add aileron", () => { s.Surfaces.Add(new()); Doc.Commit(true); })));
        box.Children.Add(Ui.Group("Lightening holes", Ui.Choice("Shape", () => s.Holes, v => s.Holes = v, [(HoleKind.None, "None"), (HoleKind.Shaped, "Follow the rib"), (HoleKind.Round, "Round"), (HoleKind.Truss, "Truss")]), Ui.Number("Wood left around", () => s.HoleMargin, v => s.HoleMargin = v, Unit.SmallMm, 1, 100, 0.5), Ui.Number("Longest hole", () => s.HoleMaxLength, v => s.HoleMaxLength = v, Unit.Mm, 5, 1000, 5)));
        box.Children.Add(Ui.Group("Building tabs", Ui.Toggle("Add tabs", () => s.Tabs, v => s.Tabs = v, "Feet that all end on one flat board, so washout is built in without a jig. Snap them off afterwards."), Ui.Toggle("On top, to build upside down", () => s.TabsOnTop, v => s.TabsOnTop = v), Ui.Number("Front at chord", () => s.TabFront, v => s.TabFront = v, Unit.Percent, 2, 98, 1), Ui.Number("Rear at chord", () => s.TabRear, v => s.TabRear = v, Unit.Percent, 2, 98, 1), Ui.Number("Width", () => s.TabWidth, v => s.TabWidth = v, Unit.SmallMm, 1, 100, 1, "Width of each foot."), Ui.Number("Lowest rib clears by", () => s.TabClearance, v => s.TabClearance = v, Unit.SmallMm, 0, 200, 1)));
        _left.Content = box; Refresh();
    }

    public void Refresh()
    {
        var p = Doc.Snapshot();
        _run.Run(() => PartMaker.Build(p), b =>
        {
            _built = b; _rib.InvalidateVisual(); _plan.InvalidateVisual(); Title(); var s = p.Structure;
            _right.Content = new StackPanel { Spacing = 12, Children = { b.Warnings.Count == 0 ? Ui.Group("Checks", Ui.Text("No problems found.", "good")) : Ui.Group("Checks", b.Warnings.Take(12).Select(w => (Control)Ui.Text(w, "bad", TextWrapping.Wrap))),
                Ui.Group("Parts for both wings", Ui.Facts([("Pieces", $"{b.Parts.Sum(q => q.Quantity)}"), ("Weight of cut parts", $"{PartMaker.MassG(b.Parts, s.Density):0.0} g"), .. b.Parts.Select(q => ($"{q.Name}  x{q.Quantity}", $"{Ui.Len(q.Bounds.W, 0)}  {q.Area * q.Thickness * s.Density * 1e-6:0.0} g"))])) } };
        }, e => _right.Content = Ui.Group("Checks", Ui.Text(e.Message, "bad", TextWrapping.Wrap)));
    }

    void PaintRib(Painter g)
    {
        if (_built.Ribs.Count == 0) return; var r = _built.Ribs[Pick]; g.Poly([r.Outline], null, Look.Pen(Look.Mist, 1, new DashStyle([4, 3], 0)));
        foreach (var q in r.Parts) { g.Poly(q.Rings.ToList(), Look.Wood, Look.Pen(Look.Ink, 1.4)); foreach (var e in q.Engrave) g.Line(e, Look.Pen(Look.Series[1], 1.2)); }
        g.Ctx.DrawText(Look.Text($"{r.Station.Foil.Name}   chord {Ui.Len(r.Station.Chord)}   twist {r.Station.Twist:0.0}°", 12, Look.Ash, Look.Mono), new(12, 10));
    }

    void PaintPlan(Painter g)
    {
        var part = Doc.Project.Plan(); g.Poly([part.Outer], Look.Bone, Look.Pen(Look.Ink, 1.2)); foreach (var m in part.Engrave) g.Line(m, Look.Pen(Look.Ash, 0.7));
        if (_built.Ribs.Count > 0) { var r = _built.Ribs[Pick].Station; g.Line(new(r.Y, -r.LeX), new(r.Y, -r.LeX - r.Chord), Look.Pen(Look.Series[0], 3)); }
        g.Ctx.DrawText(Look.Text("Click a rib to see it", 12), new(12, 8));
    }
}
