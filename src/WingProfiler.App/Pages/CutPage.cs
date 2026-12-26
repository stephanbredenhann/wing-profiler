using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

/// <summary>Everything drawn here is read back from the G-code that will be saved, not from the design.</summary>
public sealed class CutPage : IPage
{
    sealed record SheetJob(List<Placed> Parts, double Thickness, string Material, RouterJob Job, string Name);
    readonly ContentControl _left = new(), _right = new(), _centre = new(), _pick = new(); readonly Drawing _flat = new(), _side = new(), _top = new() { Pad = 18 }; readonly Slider _time = new() { Minimum = 0, Maximum = 1, Value = 1, SmallChange = 0.005 };
    readonly Latest _run = new(); int _mode, _sheet, _panel; bool _mirror; List<SheetJob> _sheets = []; List<string> _warnings = []; List<Part> _all = []; List<string> _missing = []; int _wanted, _which; readonly Dictionary<string, int> _chosen = []; readonly StackPanel _own = new() { Spacing = 4 }; Action _sync = () => { }; bool _error; HotWireJob? _hot; SetupDrawing? _setup; double[] _strips = [0, 0, 0];
    public Control View { get; }

    public CutPage()
    {
        _flat.Extent = () => _sheets.Count == 0 ? default : new(0, 0, Doc.Project.Router.SheetW, Doc.Project.Router.SheetH); _flat.Paint = PaintFlat; Ui.TitleTip(_flat, "The sheet, read back from the G-code. The wheel zooms, dragging pans, a double click fits."); _flat.Empty = "Laying out the parts";
        _side.Extent = () => _error ? _hot?.Shape is { Want.Length: > 0 } q ? Geo.Bounds(q.Want) : default : _hot is not { Moves.Count: > 0 } h ? default : Geo.Bounds([.. h.Moves.Select(m => m.A1), .. h.Moves.Select(m => m.B1), new(h.Block.X0, h.Block.Y0), new(h.Block.X1, h.Block.Y1), new(0, 0)]); _side.Paint = PaintSide; Ui.TitleTip(_side, "The wire at both ends of the foam, read back from the G-code. The wheel zooms, dragging pans, a double click fits."); _side.Empty = "No wire path yet. See the checks on the right.";
        _top.Extent = () => _setup is not { } d ? default : Geo.Bounds(d.Lines.SelectMany(l => l.Line).Append(new(0, d.Lines.Max(l => l.Line.Max(q => q.Y)) + Doc.Project.HotWire.Towers * 0.05))); _top.Paint = PaintTop; Ui.TitleTip(_top, "The machine from above, with the wire between its towers. The wheel zooms, dragging pans, a double click fits.");
        _time.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { _flat.InvalidateVisual(); _side.InvalidateVisual(); _top.InvalidateVisual(); } };
        Avalonia.Automation.AutomationProperties.SetName(_time, "Position along the cut"); ToolTip.SetTip(_time, "Drag to replay the cut from the saved G-code.");
        var bar = new Grid { ColumnDefinitions = new("Auto,Auto,*"), Children = { _pick, Ui.At(Ui.Text("Replay", "label").With(t => t.Margin = new(16, 0, 10, 0)), 1), Ui.At(_time, 2) } };
        View = Ui.Page(Ui.Scroll(_left), new Grid { RowDefinitions = new("Auto,*"), Children = { bar, Ui.At(_centre, 0, 1) } }, Ui.Scroll(_right));
    }

    public void Rebuild()
    {
        var p = Doc.Project; var m = p.Router; var h = p.HotWire; var box = new StackPanel { Spacing = 12 };
        box.Children.Add(Ui.Segments("cut-kind", _mode, i => { if (i != _mode) { _mode = i; _time.Value = 1; Rebuild(); } }, "Ribs, flat", "Foam, hot wire"));
        _sync = () => { }; _pick.Content = null;
        if (_mode == 0)
        {
            bool laser = m.Kind == CutterKind.Laser;
            box.Children.Add(Ui.Group("Presets", [.. Stored("Machine preset", "Cutter", () => p.Router, v => { var kind = v.Kind; v.Kind = p.Router.Kind; if (kind != v.Kind) Switch(v, kind); p.Router = v; }), .. Stored("Material preset", laser ? "Laser" : "Router", () => p.Router, v => p.Router = v)]));
            box.Children.Add(Ui.Group("Parts to cut", Ui.Choice("Cut", () => _which, v => { _which = v; Refresh(); }, [(0, "Whole wing"), (1, "One wing half"), (2, "Ribs only"), (3, "Gauges only"), (4, "My own numbers")]), _own.Free()));
            box.Children.Add(Ui.Group("Machine", [Ui.Choice("Cutter", () => m.Kind, v => Switch(m, v), [(CutterKind.Laser, "Laser"), (CutterKind.Router, "Router")], null, true),
                Ui.Number(laser ? "Slit width (kerf)" : "Tool diameter", () => m.Tool, v => m.Tool = v, Unit.SmallMm, 0.01, 20, laser ? 0.01 : 0.1, "The path is moved outwards by half of this, so parts come out the right size."), Ui.Number("Cutting speed", () => m.Feed, v => m.Feed = v, Unit.Feed, 1, 30000, 50),
                laser ? Ui.Number("Cutting power", () => m.Power / 10, v => m.Power = v * 10, Unit.Percent, 0, 100, 1) : Ui.Number("Spindle speed, S", () => m.Power, v => m.Power = v, Unit.None, 0, 60000, 10),
                .. laser ? new[] { Ui.Number("Passes", () => m.Passes, v => m.Passes = (int)Math.Round(v), Unit.None, 1, 20, 1), Ui.Number("Engraving power", () => m.EngravePower / 10, v => m.EngravePower = v * 10, Unit.Percent, 0, 100, 1), Ui.Number("Engraving speed", () => m.EngraveFeed, v => m.EngraveFeed = v, Unit.Feed, 1, 60000, 100), Ui.Number("Maximum S", () => m.MaxS, v => m.MaxS = v, Unit.None, 1, 100000, 5) }
                    : [Ui.Number("Plunge speed", () => m.Plunge, v => m.Plunge = v, Unit.Feed, 1, 10000, 10), Ui.Number("Depth per pass", () => m.PassDepth, v => m.PassDepth = v, Unit.SmallMm, 0.05, 50, 0.5), Ui.Number("Cut below sheet", () => m.Overcut, v => m.Overcut = v, Unit.SmallMm, 0, 5, 0.1), Ui.Number("Safe height", () => m.SafeZ, v => m.SafeZ = v, Unit.SmallMm, 0.5, 200, 1), Ui.Number("Holding tabs", () => m.HoldTabs, v => m.HoldTabs = (int)Math.Round(v), Unit.None, 0, 20, 1), Ui.Number("Tab width", () => m.HoldTabWidth, v => m.HoldTabWidth = v, Unit.SmallMm, 0.5, 50, 0.5), Ui.Number("Tab height", () => m.HoldTabHeight, v => m.HoldTabHeight = v, Unit.SmallMm, 0.1, 20, 0.1), Ui.Toggle("Clear inside corners", () => m.Dogbones, v => m.Dogbones = v, "Takes a small extra bite into slot corners so square spars seat fully.")],
                Ui.Number("Bed width", () => m.BedW, v => m.BedW = v, Unit.Mm, 10, 1e4, 10), Ui.Number("Bed depth", () => m.BedH, v => m.BedH = v, Unit.Mm, 10, 1e4, 10)]));
            box.Children.Add(Ui.Group("Sheet", Ui.Number("Length, with the grain", () => m.SheetW, v => m.SheetW = v, Unit.Mm, 20, 1e4, 10), Ui.Number("Width", () => m.SheetH, v => m.SheetH = v, Unit.Mm, 10, 1e4, 5, "Width of the sheet, across the grain."), Ui.Number("Between parts", () => m.Gap, v => m.Gap = v, Unit.SmallMm, 0.2, 50, 0.5), Ui.Number("Edge margin", () => m.Margin, v => m.Margin = v, Unit.SmallMm, 0, 100, 1)));
            box.Children.Add(Ui.Group("Kerf test", Ui.Note("Cut ten 20 mm squares, push them together and measure the row. Kerf is 20 minus a tenth of that."), Ui.Button("Save test file", () => { var j = RouterCam.Coupon(m, p.Structure.RibThickness); if (j.Check.Ok) SaveCode("kerf-test", m.Controller, j.GCode); else Files.Report(j.Check.Errors[0]); }, tip: "Ten 20 mm squares cut exactly on the line.")));
            box.Children.Add(Ui.Group("Spar fit test", Ui.Note("A comb for each spar size, with the same slot at ten clearances. Slide the spar in and enter the number at the slot that fits best."), Ui.Button("Save fit test", FitTest), Ui.Number("Best slot", () => Math.Round(p.Structure.Clearance * 100), v => p.Structure.Clearance = v / 100, Unit.None, -100, 200, 5)));
            box.Children.Add(Code(() => m.Header, v => m.Header = v, () => m.Footer, v => m.Footer = v));
        }
        else
        {
            var spans = p.Problems().Count > 0 ? [(0, "1")] : p.FoamPanels().Select((q, i) => (i, $"{i + 1}: {q.From:0.#} to {q.To:0.#}")).ToArray(); _panel = Math.Min(_panel, spans.Length - 1);
            box.Children.Add(Ui.Group("Presets", [.. Stored("Machine preset", "Wire cutter", () => p.HotWire, v => p.HotWire = v), .. Stored("Foam preset", "Foam", () => p.HotWire, v => p.HotWire = v)]));
            box.Children.Add(Ui.Group("Panel", Ui.Choice("Wing panel", () => _panel, v => { _panel = v; Refresh(); }, spans), Ui.Choice("At the X/Y tower", () => _mirror, v => { _mirror = v; Refresh(); }, [(false, "Inner end"), (true, "Outer end")]), Ui.TextField("Extra cuts at", () => h.Cuts, v => { h.Cuts = v; Doc.Commit(true); }), Ui.Button("Suggest cuts", SuggestCuts), Ui.Toggle("Cut spar slots and tubes", () => h.CutSpars, v => h.CutSpars = v),
                Ui.Number("Sheeting, top", () => h.SkinTop, v => h.SkinTop = v, Unit.SmallMm, 0, 20, 0.1), Ui.Number("Sheeting, bottom", () => h.SkinBottom, v => h.SkinBottom = v, Unit.SmallMm, 0, 20, 0.1), Ui.Number("Wood leading edge", () => h.CutLe, v => h.CutLe = v, Unit.SmallMm, 0, 200, 1), Ui.Number("Wood trailing edge", () => h.CutTe, v => h.CutTe = v, Unit.SmallMm, 0, 500, 1)));
            box.Children.Add(Ui.Group("Foam block", Ui.Number("Thickness", () => h.BlockThickness, v => h.BlockThickness = v, Unit.Mm, 5, 1000, 5, "Height of the foam block as it lies on the machine."), Ui.Number("From the X/Y tower", () => h.BlockGap, v => h.BlockGap = v, Unit.Mm, 0, 5000, 10), Ui.Number("From wire home", () => h.BlockX, v => h.BlockX = v, Unit.Mm, 0, 2000, 5), Ui.Number("Above wire home", () => h.BlockY, v => h.BlockY = v, Unit.Mm, 0, 1000, 5), Ui.Number("Waste, front and back", () => h.Margin, v => h.Margin = v, Unit.Mm, 2, 200, 1)));
            box.Children.Add(Ui.Group("Machine", Ui.Number("Between towers", () => h.Towers, v => h.Towers = v, Unit.Mm, 50, 10000, 10), Ui.Number("X travel", () => h.TravelX, v => h.TravelX = v, Unit.Mm, 20, 5000, 10), Ui.Number("Y travel", () => h.TravelY, v => h.TravelY = v, Unit.Mm, 20, 5000, 10), Ui.TextField("Axis letters", () => h.Axes, v => h.Axes = v.Trim().ToUpperInvariant(), "First tower X and Y, then second tower. XYUV for LinuxCNC, XYZA for grbl boards with four axes. Plain grbl has only three."),
                Ui.Choice("Feed words", () => h.FeedMode, v => h.FeedMode = v, [(FeedMode.InverseTime, "G93, time"), (FeedMode.AllAxes, "G94, all axes"), (FeedMode.XyDistance, "G94, X and Y")], "G93 keeps both wire ends in step on any controller that has it. Use G94 only if yours rejects G93."), Ui.Number("Cutting speed", () => h.Feed, v => h.Feed = v, Unit.Feed, 5, 10000, 10, "Speed of the faster end inside the foam."), Ui.Number("Moving speed", () => h.TravelFeed, v => h.TravelFeed = v, Unit.Feed, 5, 20000, 50), Ui.Number("Fastest tower speed", () => h.MaxFeed, v => h.MaxFeed = v, Unit.Feed, 5, 20000, 50), Ui.Number("Wire heat, S", () => h.Heat, v => h.Heat = v, Unit.None, 0, 10000, 10, "0 if you set the heat by hand."), Ui.Number("Warm-up", () => h.WarmUp, v => h.WarmUp = v, Unit.None, 0, 120, 1, suffix: "s")));
            box.Children.Add(Ui.Group("Kerf", Ui.Number("Melted width", () => h.Kerf, v => h.Kerf = v, Unit.SmallMm, 0, 10, 0.1), Ui.Number("Measured at", () => h.KerfFeed, v => h.KerfFeed = v, Unit.Feed, 5, 10000, 10), Ui.Number("Growth when slower", () => h.KerfPower, v => h.KerfPower = v, Unit.None, 0, 2, 0.05, "0 = same width at any speed. 1 = half the speed melts twice as much. The test cut measures it."), Ui.Note("Cut the test file in scrap foam at least 50 mm thick, then enter the thickness of the three strips, slowest first."),
                Ui.Button("Save test file", () => { var c = HotWireCam.Coupon(h); if (c.Check.Ok) SaveCode("foam-kerf-test", h.Controller, c.GCode); else Files.Report(c.Check.Errors[0]); }), Strip(0), Strip(1), Strip(2), Ui.Button("Set kerf from strips", () => { try { var (k, n) = HotWireCam.FitKerf(h, HotWireCam.Coupon(h).Feeds, _strips); (h.Kerf, h.KerfPower) = (Math.Round(k, 3), Math.Round(Math.Clamp(n, 0, 2), 3)); Doc.Commit(true); Files.Report($"Kerf set to {h.Kerf} mm, growth {h.KerfPower}."); } catch (FormatException e) { Files.Report(e.Message); } })));
            box.Children.Add(Code(() => h.Header, v => h.Header = v, () => h.Footer, v => h.Footer = v));
            Control Strip(int i) => Ui.Number($"Strip {i + 1}", () => _strips[i], v => _strips[i] = v, Unit.SmallMm, 0, 10, 0.1);
        }
        _left.Content = box; foreach (var c in new[] { _flat, _side, _top }) c.Free();
        _centre.Content = _mode == 0 ? Ui.Sheet(_flat) : new Grid { RowDefinitions = [new(3, GridUnitType.Star), new(12, GridUnitType.Pixel), new(2, GridUnitType.Star)], Children = { Ui.Sheet(_side), Ui.At(Ui.Sheet(_top), 0, 2) } };
        Refresh();
        IEnumerable<Control> Stored<T>(string label, string group, Func<T> now, Action<T> use)
        {
            var mine = Doc.Settings.Presets.Where(q => q.Group == group).ToList(); int At() { var v = now(); return mine.FindIndex(q => q.Fits(v)); }
            var row = Ui.Choice(label, At, v => { if (v >= 0) try { use(mine[v].On(now())); } catch (System.Text.Json.JsonException e) { Files.Report("That preset is damaged: " + e.Message); } }, [(-1, mine.Count == 0 ? "None saved" : "Changed"), .. mine.Select((q, i) => (i, q.Name))], rebuild: true);
            var pick = (ComboBox)((Grid)row).Children[1]; _sync += () => pick.SelectedIndex = At() + 1;
            async void Keep()
            {
                if (await Files.AskText($"Name for this {label.ToLowerInvariant()}", At() is >= 0 and var i ? mine[i].Name : "", "Save") is not { } name) return;
                Doc.Settings.Presets.RemoveAll(q => q.Group == group && q.Name == name); Doc.Settings.Presets.Add(Preset.Of(group, name, now())); Files.Report(Doc.Settings.Save() ? $"Saved {name}" : "Could not write the settings file."); Rebuild();
            }
            return [row, Ui.Line(Ui.Button("Save as preset", Keep, "link"), Ui.Button("Delete preset", () => { if (At() is >= 0 and var i) { Doc.Settings.Presets.Remove(mine[i]); Doc.Settings.Save(); Rebuild(); } else Files.Report("Pick the preset to delete first."); }, "link"))];
        }
        static Control Code(Func<string> h, Action<string> sh, Func<string> f, Action<string> sf) => Ui.Group("Your own G-code", Ui.TextField("After the start", h, sh, "Lines added near the top of every file.", true), Ui.TextField("Before the end", f, sf, "Lines added at the end of every file.", true));
    }

    public void Refresh()
    {
        _right.IsEnabled = false; // the old files no longer match the settings; saving waits for the new ones
        var p = Doc.Snapshot(); int panel = _panel; bool mir = _mirror; _sync();
        if (_mode == 1) { _run.Run(() => HotWireCam.Generate(p, panel, mir), j => { _right.IsEnabled = true; _hot = j; _setup = j.Moves.Count > 0 ? HotWireCam.Setup(p, j, mir) : null; _side.InvalidateVisual(); _top.InvalidateVisual(); _pick.Content ??= Ui.Segments("wire-view", _error ? 1 : 0, i => { _error = i == 1; _side.Fit(); }, "Wire path", "Shape error"); RightHot(); }, Fail); return; }
        int which = _which; var chosen = new Dictionary<string, int>(_chosen);
        _run.Run(() =>
        {
            var b = PartMaker.Build(p); var m = p.Router; var jobs = new List<SheetJob>(); var missing = new List<string>();
            var wanted = b.Parts.Select(q => q with { Quantity = which switch { 1 => (q.Quantity + 1) / 2, 2 => q.Name[0] is 'R' or 'H' ? q.Quantity : 0, 3 => q.Name.StartsWith("Nose gauge") ? q.Quantity : 0, 4 => chosen.GetValueOrDefault(q.Name, q.Quantity), _ => q.Quantity } }).ToList();
            foreach (var g in wanted.GroupBy(q => (q.Material, q.Thickness)))
            {
                var (placed, tooBig) = Nest.Pack(g, m.SheetW, m.SheetH, Math.Max(m.Gap, m.Tool * 1.2), m.Margin); missing.AddRange(g.Select(q => q.Name).Where(tooBig.Contains).Distinct().Select(n => $"{n} x{g.Where(q => q.Name == n).Sum(q => q.Quantity)}")); int before = jobs.Count;
                jobs.AddRange(placed.GroupBy(q => q.Sheet).AsParallel().AsOrdered().Select(s => { var l = s.ToList(); var name = $"sheet {before + s.Key + 1}, {g.Key.Thickness:0.##} mm {g.Key.Material}".TrimEnd(); return new SheetJob(l, g.Key.Thickness, g.Key.Material, RouterCam.Generate(m, l, g.Key.Thickness, $"{p.Name}, {name}"), name); }));
            }
            return (All: b.Parts, b.Warnings, Jobs: jobs, Missing: missing, Wanted: wanted.Sum(q => q.Quantity));
        }, r => { _right.IsEnabled = true; (_all, _warnings, _sheets, _missing, _wanted) = r; _sheet = Math.Clamp(_sheet, 0, Math.Max(0, _sheets.Count - 1)); PickSheet(); OwnNumbers(); _flat.InvalidateVisual(); RightFlat(); }, Fail);
        void Fail(Exception e) { _right.IsEnabled = true; _sheets = []; _hot = null; _setup = null; _right.Content = Ui.Group("Checks", Ui.Text(e.Message, "bad", TextWrapping.Wrap)); }
    }

    /// <summary>A laser's cut width and speed are wrong for a router, so each keeps its own.</summary>
    static void Switch(Router m, CutterKind to)
    {
        var last = Doc.Settings.Cutters; last[m.Kind] = [m.Tool, m.Feed, m.Power, m.Gap]; m.Kind = to; Doc.Settings.Save();
        (m.Tool, m.Feed, m.Power, m.Gap) = last.TryGetValue(to, out var q) && q is [var a, var b, var c, var d] ? (a, b, c, d) : to == CutterKind.Laser ? (0.15, 600, 800, 3) : (1.5, 500, 10000, 5);
    }

    /// <summary>One field for each part, for cutting a few again.</summary>
    void OwnNumbers()
    {
        _own.Children.Clear(); if (_which != 4) return;
        foreach (var q in _all) _own.Children.Add(Ui.Number(q.Name, () => _chosen.GetValueOrDefault(q.Name, q.Quantity), v => { _chosen[q.Name] = (int)Math.Round(v); Latest.Post(Refresh); }, Unit.None, 0, 200, 1, "How many of this part to cut."));
        _own.Children.Add(Ui.Line(Ui.Button("All to 0", () => { foreach (var q in _all) _chosen[q.Name] = 0; Refresh(); }, "link"), Ui.Button("As designed", () => { _chosen.Clear(); Refresh(); }, "link")));
    }

    void FitTest()
    {
        var p = Doc.Project; var m = p.Router; var comb = PartMaker.FitTest(p); if (comb.Count == 0) { Files.Report("Add a spar on the Structure page first."); return; }
        var (placed, big) = Nest.Pack(comb, m.SheetW, m.SheetH, Math.Max(m.Gap, m.Tool * 1.2), m.Margin); if (big.Count > 0 || placed.Any(q => q.Sheet > 0)) { Files.Report("The fit test does not fit on one sheet of this size."); return; }
        var j = RouterCam.Generate(m, placed, p.Structure.RibThickness, "Spar fit test, clearance in hundredths of a mm"); if (j.Check.Ok) SaveCode("spar-fit-test", m.Controller, j.GCode); else Files.Report(j.Check.Errors[0]);
    }

    async void SuggestCuts()
    {
        var p = Doc.Snapshot(); if (p.Problems().Count > 0) { Files.Report(p.Problems()[0]); return; }
        Files.Report("Trying shorter cores"); var cuts = await Task.Run(() => HotWireCam.SuggestCuts(p));
        if (cuts == null) { Files.Report("Six pieces are not enough. See the checks for this panel."); return; }
        Doc.Project.HotWire.Cuts = cuts; Doc.Commit(true); Files.Report(cuts == "" ? "No extra cuts are needed: every core fits and keeps its shape." : $"Extra cuts at {cuts} mm from the root.");
    }

    void PickSheet() => _pick.Content = _sheets.Count < 2 ? null : Ui.Line(Ui.Button("‹", () => Go(-1), "ghost", "Previous sheet"), Ui.Text($"Sheet {_sheet + 1} of {_sheets.Count}", "label"), Ui.Button("›", () => Go(1), "ghost", "Next sheet"));
    void Go(int d) { _sheet = Math.Clamp(_sheet + d, 0, _sheets.Count - 1); PickSheet(); _flat.Fit(); RightFlat(); }

    static Control Checks(Check c, IEnumerable<string> more, string open)
    {
        var rows = new List<Control> { Ui.Text(c.Ok ? "G-code checks passed" : "Not safe to cut", c.Ok ? "good" : "bad") };
        rows.AddRange(c.Errors.Distinct().Select(e => Ui.Text("Stop: " + e, "bad", TextWrapping.Wrap))); rows.AddRange(c.Warnings.Concat(more).Distinct().Take(10).Select(e => Ui.Text("Note: " + e, "", TextWrapping.Wrap))); rows.AddRange(c.Notes.Append("Not checked: " + open).Select(e => Ui.Text(e, "dim", TextWrapping.Wrap)));
        return Ui.Group("Checks", rows);
    }

    static string Time(double min) => min < 1 ? $"{min * 60:0} s" : $"{(int)min} min {(int)(min % 1 * 60):00} s";
    static Button Save(string text, bool ok, Action a, string cls = "") => Ui.Button(text, a, cls).With(b => b.IsEnabled = ok);

    static void SaveCode(string name, Controller c, string code) => Files.Save($"{name}.{GCode.Extension(c)}", "G-code", GCode.Extension(c), code);
    static Control PickController(Func<Controller> get, Action<Controller> set) => Ui.Choice("Controller", get, set, [(Controller.Grbl, "grbl, FluidNC"), (Controller.LinuxCnc, "LinuxCNC"), (Controller.Mach3, "Mach3"), (Controller.Marlin, "Marlin")]);

    void RightFlat()
    {
        string lost = string.Join(", ", _missing); int placed = _sheets.Sum(s => s.Parts.Count);
        if (_sheets.Count == 0) { _right.Content = Ui.Group("Checks", _warnings.Concat(_missing.Count > 0 ? [$"Too large for the sheet: {lost}."] : []).DefaultIfEmpty("There are no parts to cut.").Select(w => (Control)Ui.Text(w, "bad", TextWrapping.Wrap))); return; }
        var j = _sheets[_sheet]; var m = Doc.Project.Router; var name = Doc.Project.Name;
        double used = j.Parts.Sum(q => q.Part.Area) / (m.SheetW * m.SheetH); string part = _sheets.Count > 1 ? $" {j.Name}" : "";
        async void Ask(Action save) { if (_missing.Count == 0 || await Files.Ask($"{_wanted - placed} of {_wanted} parts are too large for the sheet and are in none of the files: {lost}.", "Save without them") == 0) save(); }
        void All() => Files.SaveAll(_sheets.Where(s => s.Job.Check.Ok).Select(s => ($"{name} {s.Name}.{GCode.Extension(m.Controller)}", s.Job.GCode)).ToList(), [.. _sheets.Where(s => !s.Job.Check.Ok).Select(s => $"{s.Name}: {s.Job.Check.Errors[0]}"), .. _missing.Count > 0 ? [$"Too large for the sheet: {lost}."] : Array.Empty<string>()]);
        _right.Content = new StackPanel { Spacing = 12, Children = {
            Checks(j.Job.Check, _warnings, "how the sheet is held and how flat it lies, the true width of the cut, and your machine's own limits."),
            Ui.Group("All sheets", Ui.Text($"{placed} of {_wanted} parts placed", placed == _wanted ? "good" : "bad"), placed == _wanted ? new Panel() : Ui.Text($"Too large for the sheet: {lost}.", "bad", TextWrapping.Wrap), Ui.Facts(("Sheets", $"{_sheets.Count}"), ("Time for all, about", Time(_sheets.Sum(s => s.Job.Minutes)))), PickController(() => m.Controller, v => m.Controller = v), Save("Save all G-code", _sheets.Any(s => s.Job.Check.Ok), All, "primary")),
            Ui.Group("This sheet", Ui.Facts(("Parts", $"{j.Parts.Count}"), ("Wood", $"{Ui.Len(j.Thickness, 2)} {j.Material}".TrimEnd()), ("Sheet used", $"{used:0%}"), ("Cutting time, about", Time(j.Job.Minutes))), Ui.Wrap(Save("Save this sheet", j.Job.Check.Ok, () => Ask(() => SaveCode(name + part, m.Controller, j.Job.GCode)))),
                Ui.Note("For LightBurn and other CAM programs, save a drawing. It holds true part sizes, so set the kerf there.")),
            Ui.Group("Drawings", Ui.Wrap(Ui.Button("DXF", () => Ask(() => Files.Save($"{name}{part}.dxf", "DXF", "dxf", f => Export.Dxf(f, j.Parts)))), Ui.Button("SVG", () => Ask(() => Files.Save($"{name}{part}.svg", "SVG", "svg", Export.Svg(j.Parts, m.SheetW, m.SheetH)))), Ui.Button("HPGL", () => Ask(() => Files.Save($"{name}{part}.plt", "HPGL", "plt", Export.Hpgl(j.Parts)))))),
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
        if (_hot is not { } j) return; var p = Doc.Project; var h = p.HotWire; bool good = p.Problems().Count == 0; var (from, to) = good ? p.FoamPanels()[Math.Min(_panel, p.FoamPanels().Count - 1)] : default; var (bi, bo) = good ? HotWireCam.Bevels(p, Math.Min(_panel, p.FoamPanels().Count - 1)) : default;
        var name = $"{p.Name} core {_panel + 1}, {(_mirror ? "outer" : "inner")} end at tower"; var r0 = good ? p.At(from) : null; var r1 = good ? p.At(to) : null;
        var facts = new List<(string, string)> { ("Foam block", $"{Ui.Len(j.Block.W, 0)} x {Ui.Len(j.PanelLength, 0)} x {Ui.Len(j.Block.H, 0)}"), ("Kerf at X/Y end", Ui.Len(j.NearKerf, 2)), ("Kerf at far end", Ui.Len(j.FarKerf, 2)), ("Cutting time, about", Time(j.Minutes)) };
        if (j.Shape is { } sh) facts.Add(("Shape error inside", Ui.Len(sh.Off, 2))); if (bi != 0) facts.Add(("Trim inner end by", $"{bi:0.0}°")); if (bo != 0) facts.Add(("Trim outer end by", $"{bo:0.0}°"));
        void Sheet(string f) => Pdf.Setup(f, _setup!, name, [("Foam block, length x span x height", facts[0].Item2), ("Front of block to wire home", Ui.Len(h.BlockX)), ("Underside above wire home", Ui.Len(h.BlockY)), ($"Block to the {h.Axes[..2]} tower", Ui.Len(h.BlockGap)), ("Between towers", Ui.Len(h.Towers)), ("Cutting speed", $"{Ui.Len(h.Feed)}/min"), ("Wire heat", h.Heat > 0 ? $"S{h.Heat:0.#}, {h.WarmUp:0.#} s to warm up" : "set by hand"), .. facts.Skip(1)],
            ["The trailing edge faces wire home. Mark INNER and OUTER on the foam before cutting.", "Run the file once with the wire cold and no foam.", "Calculated for a straight, evenly hot wire. Wire sag is not included."], Doc.Settings.Inches);
        List<Placed> Gauges() { var r = new List<Placed>(); foreach (var (a, n) in new[] { (bi, "INNER"), (bo, "OUTER") }) if (a != 0) r.Add(new(PartMaker.BevelGauge(a, n), 0, new(5 + r.Count * 125, 5), false)); return r; }
        List<Part> T() => [.. PartMaker.FoamTemplates(r0!, "ROOT", p.HotWire.Kerf, 2), .. PartMaker.FoamTemplates(r1!, "TIP", p.HotWire.Kerf, 2)];
        List<Placed> Col() { double y = 5; var r = new List<Placed>(); foreach (var t in T()) { var b = t.Bounds; r.Add(new(t, 0, new(5 - b.X0, y - b.Y0), false)); y += b.H + 6; } return r; }
        _right.Content = new StackPanel { Spacing = 12, Children = { Checks(j.Check, [], "wire sag, uneven heat, and how the foam is held."),
            Ui.Group("Whole wing", Ui.Note("Every core for both wing halves, two files for each panel."), PickController(() => h.Controller, v => h.Controller = v), Save("Save all G-code", good, SaveWing, "primary")),
            Ui.Group("This panel", Ui.Facts(facts), Ui.Wrap(Save("Save this core", j.Check.Ok, () => SaveCode(name, h.Controller, j.GCode)), Save("Setup sheet, PDF", _setup != null, () => Files.Save(name + " setup.pdf", "PDF", "pdf", Sheet))), Ui.Note("Run it once with the wire cold and no foam before the first real cut.")),
            bi == 0 && bo == 0 ? new Panel() : Ui.Group("Dihedral joint", Ui.Note("Trim the ends at these angles so the two panels meet. Each side takes half the bend. With wings that rise to the tip, the top of the foam ends up the shorter side."), Ui.Button("Angle gauges, DXF", () => Files.Save($"{p.Name} core {_panel + 1} angle gauges.dxf", "DXF", "dxf", f => Export.Dxf(f, Gauges())))),
            Ui.Group("Cutting by hand", Ui.Note("Top and bottom guides with numbered marks, for a bow and two people."), Ui.Wrap(Ui.Button("Guides, DXF", () => { if (r0 != null) Files.Save(name + " guides.dxf", "DXF", "dxf", f => Export.Dxf(f, Col())); }), Ui.Button("Guides, PDF", () => { if (r0 != null) Files.Save(name + " guides.pdf", "PDF", "pdf", f => Pdf.Tiled(f, Col(), name + " guides", Doc.Settings.Inches)); }))),
            Printing() } };
    }

    async void SaveWing()
    {
        var p = Doc.Snapshot(); Files.Report("Working out every core");
        var jobs = await Task.Run(() => Enumerable.Range(0, p.FoamPanels().Count).SelectMany(i => new[] { (i, false), (i, true) }).AsParallel().AsOrdered().Select(q => (Name: $"{p.Name} core {q.i + 1}, {(q.Item2 ? "outer" : "inner")} end at tower", Job: HotWireCam.Generate(p, q.i, q.Item2))).ToList());
        Files.Report(""); Files.SaveAll(jobs.Where(j => j.Job.Check.Ok).Select(j => ($"{j.Name}.{GCode.Extension(p.HotWire.Controller)}", j.Job.GCode)).ToList(), jobs.Where(j => !j.Job.Check.Ok).Select(j => $"{j.Name}: {j.Job.Check.Errors[0]}").ToList());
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
            if (t > until) break; t += q.Seconds; int k = q.Rapid || (laser && !q.On) ? 0 : (laser ? q.Power < m.S(m.Power) : q.Z1 >= -0.31) ? 1 : 2; if (k == 0 && _time.Value >= 1) { Flush(); kind = -1; head = q.A1; continue; }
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
        if (_error) { PaintError(g); return; }
        if (_hot is not { Moves.Count: > 0 } j) return; var h = Doc.Project.HotWire; var b = j.Block; g.Poly([Geo.Rect(b.X0, b.Y0, b.X1, b.Y1)], Look.Bone, Look.Pen(Look.Stone));
        g.Poly([j.FarCore], Look.Foam, null); g.Poly([j.NearCore], Look.Foam, null);
        var near = j.Moves.Select(q => P.Lerp(q.A1, q.B1, h.BlockGap / h.Towers)).ToList(); var far = j.Moves.Select(q => P.Lerp(q.A1, q.B1, (h.BlockGap + j.PanelLength) / h.Towers)).ToList();
        g.Line(j.Moves.Select(q => q.A1).ToList(), Rapid); g.Line(j.Moves.Select(q => q.B1).ToList(), Rapid); g.Line(far, Look.Pen(Look.Series[1], 1.6)); g.Line(near, Look.Pen(Look.Series[0], 1.6));
        var w = WireAt(); if (_time.Value < 1) { g.Line(w.A, w.B, Look.Pen(Look.Crimson, 1.4)); g.Dot(w.Near, 4, Look.Series[0]); g.Dot(w.Far, 4, Look.Series[1]); }
        g.Dot(new(0, 0), 3, Look.Ink); g.Text(new(0, 0), "wire home", 8, 0);
        double x = 14; foreach (var (t, c) in new[] { ("wire at the near face", Look.Series[0]), ("wire at the far face", Look.Series[1]), ("towers", Look.Mist) }) { g.Ctx.DrawLine(Look.Pen(c, 3), new(x, 18), new(x + 14, 18)); var f = Look.Text(t, 12); g.Ctx.DrawText(f, new(x + 20, 18 - f.Height / 2)); x += f.Width + 40; }
    }

    /// <summary>Part-way between the block's ends, with the error drawn large enough to see.</summary>
    void PaintError(Painter g)
    {
        if (_hot?.Shape is not { Want.Length: > 0 } q) return; double size = Geo.Bounds(q.Want).W, by = Math.Clamp(size * 0.05 / Math.Max(q.Off, 1e-6), 1, 100);
        var off = q.Want.Select((w, i) =>
        {
            P along = (q.Want[Math.Min(i + 1, q.Want.Length - 1)] - q.Want[Math.Max(i - 1, 0)]).Unit, n = along.Left; double d = Geo.Distance(w, q.Cut) * Math.Sign((q.Cut[i] - w).Dot(n)); return w + n * (d * by);
        }).ToList();
        g.Poly([q.Want], Look.Foam, Look.Pen(Look.Ink, 1.2)); g.Line(off, Look.Pen(Look.Series[0], 1.6));
        g.Ctx.DrawText(Look.Text($"Core {Ui.Len(q.At)} from the root. Black: the design. Orange: what a straight wire leaves, error drawn {by:0.#} times larger. Largest error {Ui.Len(q.Off, 2)}.", 12).With(t => t.MaxTextWidth = Math.Max(100, _side.Bounds.Width - 28)), new(14, 10));
    }

    void PaintTop(Painter g)
    {
        if (_setup is not { } d) return;
        foreach (var (l, k) in d.Lines) { if (k is 1 or 2) g.Poly([l], k == 1 ? Look.Bone : Look.Foam, null); g.Line(l, Look.Pen(k switch { 0 or 2 => Look.Ink, 1 => Look.Stone, _ => Look.Mist }, k == 0 ? 2 : 1)); }
        foreach (var (at, text, align, k) in d.Labels) g.Text(at, text, 0, k == 3 ? 9 : 0, 11, k == 2 ? Look.Ink : null, align, k >= 3);
        if (_hot is { Moves.Count: > 0 }) { var w = WireAt(); g.Line(new(0, -w.A.X), new(Doc.Project.HotWire.Towers, -w.B.X), Look.Pen(Look.Crimson, 1.4)); }
    }
}
