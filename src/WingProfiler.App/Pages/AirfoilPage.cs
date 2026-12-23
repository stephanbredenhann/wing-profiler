using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

public interface IPage { Control View { get; } void Rebuild(); }

public sealed record LibraryItem(string Id, Airfoil Foil, string Info);

/// <summary>Small filled outline for list rows.</summary>
public sealed class Thumb(Airfoil f) : Control
{
    public override void Render(DrawingContext ctx)
    {
        var p = new Painter(ctx, Bounds.Width - 2, new(1, Bounds.Height / 2)); p.Poly([f.Sample()], Look.Stone, Look.Pen(Look.Ink, 0.8));
    }
}

public sealed class AirfoilPage : IPage
{
    readonly Drawing _shape = new() { Pad = 36 };
    readonly Chart _cl = new() { Title = "Lift and angle", XName = "angle of attack, °", YName = "CL", YFormat = "0.0#" },
        _polar = new() { Title = "Drag polar", XName = "CD", YName = "CL", XFormat = "0.00#", YFormat = "0.0#", NearestPoint = true },
        _ld = new() { Title = "Glide ratio and lift", XName = "CL", YName = "CL / CD", XFormat = "0.0#", YFormat = "0", NearestPoint = true },
        _cm = new() { Title = "Pitching moment", XName = "angle of attack, °", YName = "CM", YFormat = "0.00#" },
        _cp = new() { Title = "Pressure along the chord", XName = "x / chord", YName = "-Cp", YFormat = "0.0", NearestPoint = true };
    readonly ListBox _list = new(); readonly TextBox _find = new() { PlaceholderText = "Name, or a code such as 2412" };
    readonly TextBlock _count = Ui.Text("", "mono dim"), _status = Ui.Note("");
    readonly ContentControl _left = new(), _right = new(), _centre = new(), _legend = new();
    readonly Latest _run = new(), _rank = new();
    double _thin = 0, _thick = 0.4, _re = 200_000, _ncrit = 9, _alpha = 3, _xtr = 100;
    int _mode, _view; Airfoil _base; Airfoil _now; CancellationTokenSource? _stop;
    (double T, double Tx, double C, double Cx, double Gap, double Flap, double Hinge) _edit;
    readonly List<(Airfoil Foil, double? Re)> _pins = []; // with a Reynolds number, the pin stays at it when the conditions change
    readonly List<(Polar Polar, Airfoil Foil)> _extra = [];
    List<Polar> _polars = []; double _xfoilTrip; string _saveAs = ""; IReadOnlyList<Ranked> _ranked = [];

    public Control View { get; }
    public Airfoil Current => _now;

    public AirfoilPage()
    {
        _base = _now = Doc.Foil; ResetEdit();
        _list.ItemTemplate = new FuncDataTemplate<LibraryItem>((i, _) => i == null ? null : new Grid
        {
            ColumnDefinitions = new("76,*"), Height = 34, Children = { new Thumb(i.Foil) { Width = 68, Height = 20, HorizontalAlignment = HorizontalAlignment.Left },
                Ui.At(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = i.Foil.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }, Ui.Text(i.Info, "mono dim") } }, 1) }
        });
        ToolTip.SetTip(_find, "Type part of a name, or a NACA code such as 2412 to draw one."); Ui.TitleTip(_shape, "Drag the outline to reshape it. The wheel zooms, dragging empty space pans, a double click fits.");
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is LibraryItem i) Doc.SetFoil(i.Foil); };
        _find.TextChanged += (_, _) => Filter();
        _shape.Extent = () => new(0, -0.14, 1, 0.16); _shape.Paint = PaintShape;
        // Pull either surface to reshape it by hand.
        P from = default; bool upper = false; Airfoil? before = null;
        _shape.DragStart = (q, px) =>
        {
            if (q.X is < 0.02 or > 0.98) return false;
            var (u, l) = _now.At(q.X); double near = Math.Min(Math.Abs(q.Y - u), Math.Abs(q.Y - l)); if (near > 9 * px) return false;
            upper = Math.Abs(q.Y - u) < Math.Abs(q.Y - l); from = q; before = _now; return true;
        };
        _shape.Dragging = q => { try { _base = Bump(before!, from.X, upper, q.Y - from.Y); ResetEdit(); Recalc(); } catch (FormatException) { } };
        _shape.DragEnd = BuildRight;
        Doc.FoilChanged += () => { _base = _now = Doc.Foil; _extra.Clear(); ResetEdit(); BuildRight(); Recalc(); _shape.Fit(); };
        _re = Math.Round(Doc.Project.Stats().ReRoot / 10000) * 10000;
        View = Ui.Page(_left, _centre, Ui.Scroll(_right)); BuildCentre();
    }

    static Airfoil Bump(Airfoil a, double at, bool upper, double dy)
    {
        double k = Math.Log(0.5) / Math.Log(at); var p = a.Sample(); int n = p.Length / 2;
        return new(a.Name.EndsWith(" edited") ? a.Name : a.Name + " edited", p.Select((q, i) => i < n == upper && q.X is > 0 and < 1 ? q with { Y = q.Y + dy * Math.Pow(Math.Sin(Math.PI * Math.Pow(q.X, k)), 3) } : q));
    }

    void ResetEdit() { var s = _base.Stats; _edit = (s.Thickness, s.ThicknessX, s.Camber, s.CamberX, s.TeGap, 0, 0.75); _saveAs = _base.Name; }

    public void LibraryLoaded() => Filter();
    /// <summary>Shows a section under given conditions.</summary>
    public void Show(LocalFlow q) { Doc.SetFoil(q.Station.Foil); (_re, _ncrit, _alpha) = (Math.Round(q.Re / 1000) * 1000, Doc.Project.Flight.NCrit, Math.Round(q.Alpha, 1)); Rebuild(); }

    public void Rebuild() { BuildLeft(); BuildRight(); Recalc(); }

    void BuildLeft()
    {
        _find.Free(); _list.Free(); _count.Free();
        var seg = Ui.Segments("airfoil-left", _mode, i => { if (i != _mode) { _mode = i; BuildLeft(); } }, "Library", "Best for my wing");
        if (_mode == 0)
        {
            var range = new Grid { ColumnDefinitions = new("Auto,*,Auto,*,Auto"), Children = { Ui.Text("Thickness", "label"), Ui.At(Box(() => _thin, v => _thin = v), 1), Ui.At(new TextBlock { Text = "to", Margin = new(6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Ash }, 2), Ui.At(Box(() => _thick, v => _thick = v), 3), Ui.At(new TextBlock { Text = "%", Margin = new(6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Ash }, 4) } };
            NumberBox Box(Func<double> g, Action<double> s) => new(g, v => { s(v); Filter(); }, Unit.Fraction, 0, 1, 1) { Margin = new(8, 0, 0, 0), [ToolTip.TipProperty] = "Lists only sections in this range of thickness, as percent of chord." };
            _left.Content = Frame(Ui.Stack([seg, _find, range, _count]), _list);
            Filter();
        }
        else
        {
            var g = Doc.Project.Goal;
            var form = Ui.Stack([seg, Ui.Note("Scores every section in the library at your Reynolds number and lift, then lists the least drag first."),
                Ui.Number("Reynolds number", () => g.Re, v => g.Re = v, Unit.None, 2e4, 1e7, 10000, "Chord x speed / viscosity. Below about 100 000 the choice of section matters most."),
                Ui.Number("Cruise CL", () => g.CruiseCL, v => g.CruiseCL = v, Unit.None, -0.5, 2, 0.05), Ui.Number("Climb or thermal CL", () => g.ClimbCL, v => g.ClimbCL = v, Unit.None, -0.5, 2.5, 0.05),
                Ui.Number("Weight on climb", () => g.ClimbWeight, v => g.ClimbWeight = v, Unit.Fraction, 0, 1, 5), Ui.Number("Lowest CL max", () => g.MinCLmax, v => g.MinCLmax = v, Unit.None, 0, 3, 0.05),
                Ui.Number("Thinnest", () => g.MinThickness, v => g.MinThickness = v, Unit.Fraction, 0.01, 0.4, 0.5), Ui.Number("Thickest", () => g.MaxThickness, v => g.MaxThickness = v, Unit.Fraction, 0.01, 0.5, 0.5),
                Ui.Number("Lowest CM", () => g.MinCM, v => g.MinCM = v, Unit.None, -0.5, 0.2, 0.01, "Use about 0 for a flying wing without a tail."),
                Ui.Wrap(Ui.Button("Rank library", Rank, "primary"), Ui.Button("Use my wing's numbers", () =>
                {
                    if (Doc.Project.Problems() is { Count: > 0 } bad) { Files.Report(bad[0]); return; }
                    var w = Doc.Project.Stats(); g.Re = Math.Clamp(Math.Round(Doc.Project.Flight.Re(w.Mac) / 1000) * 1000, 2e4, 1e7); g.CruiseCL = Math.Round(Math.Clamp(w.CruiseCL, 0.05, 1.5), 2);
                    _re = g.Re; _ncrit = g.NCrit = Doc.Project.Flight.NCrit; Doc.Commit(); BuildLeft(); BuildRight(); Recalc();
                })), _count]);
            _left.Content = Frame(form, _list); ShowRanked();
        }
        static Control Frame(Control top, Control list) { top.Margin = new(0, 0, 0, 8); return new Grid { Margin = new(0, 0, 12, 12), RowDefinitions = new("Auto,*"), Children = { top, Ui.At(Ui.Sheet(list), 0, 1) } }; }
    }

    static LibraryItem Item(string id, Airfoil f, string? info = null) => new(id, f, info ?? string.Create(CultureInfo.InvariantCulture, $"t {f.Stats.Thickness * 100:0.0}  c {f.Stats.Camber * 100:0.0} %"));

    void Filter()
    {
        if (_mode != 0) return;
        var q = (_find.Text ?? "").Trim(); var hits = Doc.Library.Where(f => f.Foil.Stats.Thickness >= _thin - 1e-9 && f.Foil.Stats.Thickness <= _thick + 1e-9
            && (q == "" || f.Id.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Foil.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).Select(f => Item(f.Id, f.Foil)).ToList();
        if (Airfoil.Naca(q) is { } n) hits.Insert(0, Item("naca", n, "drawn from its code"));
        _list.ItemsSource = hits; _count.Text = Doc.Library.Count == 0 ? "loading the library" : $"{hits.Count} of {Doc.Library.Count} sections";
    }

    void Rank()
    {
        var g = Doc.Snapshot().Goal; _count.Text = "scoring the library"; _re = g.Re; _ncrit = g.NCrit; BuildRight(); Recalc();
        var all = Doc.Library.ToList(); _rank.Run(() => Search.Rank(all, g), r => { _ranked = r; if (_mode == 1) ShowRanked(); });
    }

    void ShowRanked()
    {
        _list.ItemsSource = _ranked.Take(200).Select((r, i) => Item(r.Id, r.Foil, string.Create(CultureInfo.InvariantCulture, $"{i + 1}  CD {r.CruiseCD:0.0000}  max {r.CLmax:0.00}"))).ToList();
        _count.Text = _ranked.Count == 0 ? "not ranked yet" : $"best 200 of {_ranked.Count}";
    }

    void BuildCentre()
    {
        var charts = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("*,*"), Children = { _polar, Ui.At(_cl, 1), Ui.At(_ld, 0, 1), Ui.At(_cm, 1, 1) } };
        var body = new ContentControl { Content = charts };
        void Pick(int i)
        {
            _view = i;
            if (i == 0) { body.Content = charts; }
            else if (i == 1) body.Content = _cp;
            else body.Content = Table();
        }
        _tableRefresh = () => { if (_view == 2) body.Content = Table(); };
        var seg = Ui.Segments("airfoil-view", 0, Pick, "Polars", "Pressure", "Table");
        _centre.Content = new Grid
        {
            RowDefinitions = [new(5, GridUnitType.Star), new(GridLength.Auto), new(8, GridUnitType.Star)],
            Children = { Ui.Sheet(_shape), Ui.At(new DockPanel { Margin = new(0, 6), Children = { seg.Dock(Dock.Left), _legend } }, 0, 1), Ui.At(Ui.Sheet(body), 0, 2) }
        };
        _legend.HorizontalAlignment = HorizontalAlignment.Right; _legend.VerticalAlignment = VerticalAlignment.Center;
    }
    Action _tableRefresh = () => { };

    Control Table()
    {
        if (_polars.Count == 0) return Ui.Note("Calculating");
        var t = new SelectableTextBlock { Margin = new(16, 12), Text = "alpha      CL        CD        CM     Xtr top  Xtr bot  L/D   trust\n" + string.Join("\n", _polars[0].Points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Alpha,5:0.0}  {p.CL,8:0.0000}  {p.CD,8:0.00000}  {p.CM,8:0.0000}  {p.XtrTop,7:0.000}  {p.XtrBottom,7:0.000}  {p.LD,5:0.0}  {p.Confidence,4:0%}"))) };
        t.Classes.Add("mono");
        return new DockPanel { Children = { Ui.Button("Save table as CSV", () => Files.Save("polar.csv", "CSV", "csv", _polars[0].ToCsv()), "link").With(b => b.Margin = new(16, 8, 0, 0)).Dock(Dock.Top), new ScrollViewer { Content = t } } };
    }

    void BuildRight()
    {
        void Edit(Action a) { a(); Recalc(); }
        _right.Content = new StackPanel { Spacing = 12, Children = {
            Ui.Group("Conditions",
                Ui.Number("Reynolds number", () => _re, v => Edit(() => _re = v), Unit.None, 1e4, 2e7, 10000),
                Ui.Number("Air smoothness, Ncrit", () => _ncrit, v => Edit(() => _ncrit = v), Unit.None, 1, 14, 0.5, "9 is a normal wind tunnel. Calm soaring air is 11 to 13; turbulent air or a rough surface is 4 to 7."),
                Ui.Number("Trip strip, top", () => _xtr, v => Edit(() => _xtr = v), Unit.Percent, 1, 100, 1, "Forces turbulent flow from this point on the upper surface. 100 means no strip."),
                Ui.Number("Angle shown", () => _alpha, v => Edit(() => _alpha = v), Unit.Deg, -15, 20, 0.5)),
            Ui.Group("Shape",
                Ui.Number("Thickness", () => _edit.T, v => Edit(() => _edit.T = v), Unit.Fraction, 0.02, 0.5, 0.25),
                Ui.Number("Thickest at", () => _edit.Tx, v => Edit(() => _edit.Tx = v), Unit.Fraction, 0.1, 0.7, 1),
                Ui.Number("Camber", () => _edit.C, v => Edit(() => _edit.C = v), Unit.Fraction, -0.1, 0.15, 0.1),
                Ui.Number("Most camber at", () => _edit.Cx, v => Edit(() => _edit.Cx = v), Unit.Fraction, 0.05, 0.9, 1),
                Ui.Number("Trailing-edge gap", () => _edit.Gap, v => Edit(() => _edit.Gap = v), Unit.Fraction, 0, 0.05, 0.1, "Blunt trailing edges are stronger and easier to cut. Watch what it does to the drag."),
                Ui.Number("Flap", () => _edit.Flap, v => Edit(() => _edit.Flap = v), Unit.Deg, -30, 40, 1), Ui.Number("Flap hinge", () => _edit.Hinge, v => Edit(() => _edit.Hinge = v), Unit.Fraction, 0.3, 0.95, 1),
                Ui.Wrap(Ui.Button("Smooth", () => { _base = _now.Smooth(); ResetEdit(); BuildRight(); Recalc(); }, tip: "Removes digitising noise that would show up as ripples in a cut part."),
                    Ui.Button("Reset", () => { _base = Doc.Foil; ResetEdit(); BuildRight(); Recalc(); }, "ghost")),
                Ui.Note("You can also drag the outline itself.")),
            _facts.Free(),
            Ui.Group("Use it", Ui.Wrap(Ui.Button("Whole wing", () => Use(_ => true), "primary"), Ui.Button("Root", () => Use(i => i == 0)), Ui.Button("Tip", () => Use(i => i == Doc.Project.Sections.Count - 1))),
                Ui.TextField("Save as", () => _saveAs, v => _saveAs = v), Ui.Wrap(Ui.Button("Add to my library", SaveToLibrary), Ui.Button("Export .dat", () => Files.Save(_saveAs + ".dat", "Airfoil", "dat", _now.Rename(_saveAs).ToDat()), "ghost"))),
            Ui.Group("Improve", Ui.Note("Reshapes this section for the goals under Best for my wing. The result is only as good as those goals."),
                Ui.Wrap(Ui.Button(_stop == null ? "Optimise" : "Stop", Optimise, _stop == null ? "" : "primary"),
                    Ui.Button("Blend with pinned", () => { if (_pins.Count == 0) { Say("Pin a second section first."); return; } Doc.SetFoil(Airfoil.Blend(_now, _pins[0].Foil, 0.5)); }, "ghost", "Half this section, half the first pinned one."),
                    Ui.Button("Camber from pinned", () => { if (_pins.Count == 0) { Say("Pin a second section first."); return; } Doc.SetFoil(Airfoil.CamberOfThicknessOf(_pins[0].Foil, _now, $"{_now.Name} on {_pins[0].Foil.Name} camber")); }, "ghost"),
                    Ui.Button("Lower side from pinned", () => { if (_pins.Count == 0) { Say("Pin a second section first."); return; } Doc.SetFoil(Airfoil.UpperOfLowerOf(_now, _pins[0].Foil, $"{_now.Name} over {_pins[0].Foil.Name}")); }, "ghost"))),
            Ui.Group("Check against", Ui.Wrap(Ui.Button("Run XFOIL", RunXfoil, tip: "Runs an installed copy of XFOIL at the same conditions."), Ui.Button("Load measured polar", LoadPolar, "ghost", "XFOIL or XFLR5 polar, or a CSV with alpha, CL and CD.")), _status.Free()) } };
        if (_facts.Content == null) ShowFacts();
    }
    readonly ContentControl _facts = new();
    void Say(string s) => _status.Text = s;

    void ShowFacts()
    {
        var s = _now.Stats; var p = _polars.FirstOrDefault(); var at = p?.At(_alpha);
        _facts.Content = Ui.Group("At a glance", Ui.Facts([("Thickness", $"{s.Thickness:0.0%} at {s.ThicknessX:0%}"), ("Camber", $"{s.Camber:0.0%} at {s.CamberX:0%}"), ("Nose radius", $"{s.LeRadius:0.0%}"), ("Tail gap", $"{s.TeGap:0.00%}"),
            ("Outline roughness", $"{_now.Roughness():0.00%}"),
            .. p == null || at == null ? Array.Empty<(string, string)>() : [("CL max", $"{p.MaxCL!.CL:0.00} at {p.MaxCL.Alpha:0.0}°"), ("Best CL / CD", $"{p.BestLD!.LD:0} at CL {p.BestLD.CL:0.00}"), ($"CL, CD at {_alpha:0.#}°", $"{at.CL:0.00}, {at.CD:0.0000}"), ("Model trust", $"{at.Confidence:0%}")]]));
    }

    void Recalc()
    {
        var s = _base.Stats; var e = _edit;
        try
        {
            var f = _base;
            bool shaped = Math.Abs(e.T - s.Thickness) + Math.Abs(e.Tx - s.ThicknessX) + Math.Abs(e.C - s.Camber) + Math.Abs(e.Cx - s.CamberX) > 1e-6;
            if (shaped) f = f.Reshape(Diff(e.T, s.Thickness), Diff(e.Tx, s.ThicknessX), Diff(e.C, s.Camber), Diff(e.Cx, s.CamberX));
            if (Math.Abs(e.Gap - s.TeGap) > 1e-6) f = f.WithTeGap(e.Gap);
            if (Math.Abs(e.Flap) > 1e-6) f = f.WithFlap(e.Hinge, e.Flap);
            _now = ReferenceEquals(f, _base) || f.Name.EndsWith(" edited") ? f : f.Rename(f.Name + " edited");
        }
        catch (FormatException x) { _run.Cancel(); Say(x.Message); return; }
        _extra.RemoveAll(x => x.Polar.Source == "XFOIL" && (x.Foil != _now || x.Polar.Re != _re || x.Polar.NCrit != _ncrit || _xfoilTrip != _xtr)); // made for other conditions
        static double? Diff(double a, double b) => Math.Abs(a - b) < 1e-9 ? null : a;
        _shape.InvalidateVisual(); Legend();
        var foils = new[] { _now }.Concat(_pins.Select(p => p.Foil)).ToArray(); var res = new[] { _re }.Concat(_pins.Select(p => p.Re ?? _re)).ToArray(); var names = foils.Select((f, i) => i > 0 && _pins[i - 1].Re is { } r ? $"{f.Name}, Re {Ui.Re(r)}" : f.Name).ToArray(); double n = _ncrit, xt = _xtr / 100, al = _alpha;
        _run.Run(() => (Polars: foils.Select((f, i) => NeuralFoil.Accurate.Sweep(f, res[i], n, -8, 16, 0.5, xt)).ToList(), Points: foils.Select((f, i) => NeuralFoil.Accurate.Analyze(f.Kulfan, al, res[i], n, xt)).ToList()), r =>
        {
            _polars = r.Polars; var series = _polars.Select((p, i) => (P: p, Name: names[i], B: Look.Series[i], Dash: false, Dots: false)).ToList();
            series.AddRange(_extra.Select(x => (x.Polar, x.Polar.Label, Look.Series[Math.Max(0, Array.IndexOf(foils, x.Foil))], true, x.Polar.Source == "file")));
            IReadOnlyList<Series> Make(Func<Aero, P> f, Func<Aero, bool>? ok = null) => series.Select(s => new Series(s.Name, s.P.Points.Where(ok ?? (_ => true)).Select(f).ToList(), s.B, s.Dash, s.Dots)).ToList();
            _polar.XRange = (0, Math.Min(0.06, Math.Max(0.02, _polars[0].Points.Min(p => p.CD) * 4))); _polar.YRange = (Math.Min(-0.4, _polars.Min(p => p.Points.Min(q => q.CL))), _polars.Max(p => p.MaxCL!.CL) + 0.15);
            _polar.Series = Make(a => new(a.CD, a.CL)); _cl.Series = Make(a => new(a.Alpha, a.CL)); _cl.Marker = _cm.Marker = (al, $"{al:0.#}°"); _cm.Series = Make(a => new(a.Alpha, a.CM)); _ld.Series = Make(a => new(a.CL, a.LD), a => a.CL > 0);
            _cp.Title = $"Pressure along the chord at {al:0.#}°";
            _cp.Series = r.Points.SelectMany((a, i) => new[] { new Series(names[i] + ", top", Cp(a.UpperUe), Look.Series[i]), new Series(names[i] + ", bottom", Cp(a.LowerUe), Look.Series[i], true) }).ToList();
            static List<P> Cp(double[] ue) => ue.Select((u, k) => new P((k + 0.5) / 32, u * u - 1)).ToList();
            ShowFacts(); _tableRefresh();
        }, x => Say(x.Message));
    }

    void Legend()
    {
        var line = Ui.Wrap(Chip(_now, 0, null)); line.ItemSpacing = 14; line.LineSpacing = 0;
        foreach (var (p, i) in _pins.Select((p, i) => (p, i))) line.Children.Add(Chip(p.Foil, i + 1, () => { _pins.RemoveAt(i); Recalc(); }, p.Re));
        if (_extra.Count > 0) line.Children.Add(Ui.Text(_extra[^1].Polar.Source == "file" ? "dots: measured" : "dashed: XFOIL", "label"));
        if (_pins.Count < 4) line.Children.Add(Ui.Line(Ui.Button("Pin", () => { _pins.Add((_now, null)); Recalc(); }, "link", "Keep this section on the charts to compare others with it."), Ui.Button("Pin at this Re", () => { _pins.Add((_now, _re)); Recalc(); }, "link", "Keep this curve as it is, then change the Reynolds number to see the difference.")));
        _legend.Content = line;
        static Control Chip(Airfoil f, int i, Action? close, double? re = null)
        {
            var l = Ui.Line(new Border { Width = 14, Height = 3, CornerRadius = new(1.5), Background = Look.Series[i], VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = re is { } r ? $"{f.Name}, {Ui.Re(r)}" : f.Name, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (close != null) l.Children.Add(Ui.Button("×", close, "ghost", "Unpin").With(b => { b.Padding = new(4, 0); Avalonia.Automation.AutomationProperties.SetName(b, $"Unpin {f.Name}"); }));
            l.Spacing = 6; return l;
        }
    }

    void PaintShape(Painter g)
    {
        g.Line(new(0, 0), new(1, 0), Look.Pen(Look.Stone, 1, new DashStyle([4, 4], 0)));
        for (int i = 0; i <= 10; i++) { g.Line(new P(i / 10.0, 0) + new P(0, 3 / g.Scale), new P(i / 10.0, 0) - new P(0, 3 / g.Scale), Look.Pen(Look.Mist)); }
        foreach (var (p, i) in _pins.Select((p, i) => (p, i))) g.Poly([p.Foil.Sample()], null, Look.Pen(Look.Series[i + 1], 1.5));
        if (!ReferenceEquals(_now, Doc.Foil)) g.Poly([Doc.Foil.Sample()], null, Look.Pen(Look.Mist, 1));
        var s = _now.Sample(); g.Poly([s], Look.Linen, Look.Pen(Look.Series[0], 2));
        g.Line(Enumerable.Range(1, 60).Select(i => { var (u, l) = _now.At(i / 61.0); return new P(i / 61.0, (u + l) / 2); }).ToList(), Look.Pen(Look.Ash, 1, new DashStyle([5, 3], 0)));
        g.Text(new(0, 0), "0", -10); g.Text(new(1, 0), "1", 8);
        g.Ctx.DrawText(Look.Text(_now.Name, 22, Look.Ink), new(16, 10));
    }

    void Use(Func<int, bool> which)
    {
        var p = Doc.Project; var key = p.Use(_now);
        for (int i = 0; i < p.Sections.Count; i++) if (which(i)) p.Sections[i].Airfoil = key;
        foreach (var k in p.Airfoils.Keys.Where(k => p.Sections.All(s => s.Airfoil != k)).ToList()) p.Airfoils.Remove(k);
        Doc.Commit(true); Say($"{key} is now on the wing.");
    }

    void SaveToLibrary()
    {
        try
        {
            var name = string.Concat(_saveAs.Split(Path.GetInvalidFileNameChars())).Trim(); if (name == "") { Say("Give the section a name first."); return; }
            var path = Path.Combine(Settings.AirfoilDir, name + ".dat"); bool old = File.Exists(path);
            Directory.CreateDirectory(Settings.AirfoilDir); File.WriteAllText(path, _now.Rename(_saveAs).ToDat());
            Doc.Library.RemoveAll(f => f.Id == name); Doc.Library.Insert(0, (name, _now.Rename(_saveAs))); Filter(); Say($"{(old ? "Replaced" : "Saved")} {name}.dat in {Settings.AirfoilDir}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message); }
    }

    async void Optimise()
    {
        if (_stop != null) { _stop.Cancel(); return; }
        _stop = new(); BuildRight(); var start = _now; var goal = Doc.Snapshot().Goal; var ct = _stop.Token; Say("Optimising");
        try
        {
            var best = await Task.Run(() => Search.Optimize(start, goal, progress: (i, _, c) => { if (i % 5 == 0) Latest.Post(() => Say($"Generation {i} of 120. Score {c:0.0}, lower is better.")); }, ct: ct));
            if (_pins.All(p => p.Foil != start) && _pins.Count < 4) _pins.Insert(0, (start, null));
            Doc.SetFoil(best); Say("Done. The starting section is pinned so you can compare them.");
        }
        catch (Exception e) when (e is FormatException or AggregateException) { Say("The optimiser could not use this section: " + e.Message); }
        finally { _stop = null; BuildRight(); }
    }

    async void RunXfoil()
    {
        if (Xfoil.Find(Doc.Settings.XfoilPath) is not { } exe) { Say(OperatingSystem.IsWindows() ? "XFOIL is not installed. Get XFOIL6.99.zip from web.mit.edu/drela/Public/web/xfoil and put xfoil.exe next to this program." : "XFOIL is not installed. Debian: sudo apt install xfoil. Arch: install xfoil from the AUR."); return; }
        var f = _now; double re = _re, n = _ncrit, trip = _xtr; Say("Running XFOIL");
        try { var p = await Xfoil.SweepAsync(exe, f, re, n, -6, 14, 0.5, trip / 100); if (f != _now || re != _re || n != _ncrit || trip != _xtr) { Say("The section or conditions changed while XFOIL ran. Run it again."); return; }
            _extra.RemoveAll(x => x.Polar.Source == "XFOIL"); _xfoilTrip = trip; _extra.Add((p, f)); Recalc(); Say($"XFOIL converged at {p.Points.Count} of 41 angles."); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { Say(e.Message); }
    }

    async void LoadPolar()
    {
        if (await Files.Open("Polar", "txt", "csv", "pol", "dat") is not { } path) return;
        try { _extra.Add((Polar.Parse(await File.ReadAllTextAsync(path), Path.GetFileNameWithoutExtension(path)), _now)); Recalc(); Say("Loaded " + Path.GetFileName(path)); }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { Say(e.Message); }
    }
}

public static class ControlExtensions
{
    public static T With<T>(this T c, Action<T> a) { a(c); return c; }
    public static T Dock<T>(this T c, Dock d) where T : Control { DockPanel.SetDock(c, d); return c; }
}
