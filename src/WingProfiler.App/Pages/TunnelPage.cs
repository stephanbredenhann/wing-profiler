using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

/// <summary>
/// A picture of the flow. Smoke comes from the potential-flow solution at the predicted lift; forces, the boundary
/// layer, transition and separation come from NeuralFoil. Behind a separation point the drawing is an estimate.
/// </summary>
public sealed class TunnelPage : IPage
{
    const int Nx = 170, Ny = 130; const double X0 = -0.95, X1 = 1.95, Y0 = -1.1, Y1 = 1.1; const double Dt = 0.02;
    readonly Drawing _view = new() { Pad = 0 }; readonly ContentControl _right = new(), _facts = new(); readonly Latest _run = new(), _solve = new();
    readonly Func<Airfoil> _foil; readonly Slider _alphaSlider;
    double _alpha = 4, _speed = 12, _chord = 200, _phase; bool _smoke = true, _pressure = true, _layer = true, _forces = true, _play = true; bool _visible;
    PanelFlow? _flow; Airfoil? _flowFor; (P X, P Y, P G)[]? _grid; Scene? _scene;

    sealed record Scene(Airfoil Foil, Aero Aero, List<P[]> Lines, WriteableBitmap? Map, double SepTop, double SepBottom, double Alpha);
    public Control View { get; }

    public TunnelPage(Func<Airfoil> foil)
    {
        _foil = foil; _view.Extent = () => new(-0.45, -0.42, 1.45, 0.42); _view.Paint = Paint; Ui.TitleTip(_view, "The section in level wind. The wheel zooms, dragging pans, a double click fits.");
        _alphaSlider = new Slider { Minimum = -10, Maximum = 18, Value = _alpha, TickFrequency = 1, SmallChange = 0.5 };
        Avalonia.Automation.AutomationProperties.SetName(_alphaSlider, "Angle of attack"); ToolTip.SetTip(_alphaSlider, "Tilt of the section to the wind. Raise it until the flow separates to see the stall.");
        _alphaSlider.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { _alpha = Math.Round(_alphaSlider.Value * 4) / 4; Update(); } };
        View = Ui.Page(null, Ui.Sheet(_view), Ui.Scroll(_right));
        View.AttachedToVisualTree += (_, _) => { _visible = true; Tick(); }; View.DetachedFromVisualTree += (_, _) => _visible = false;
    }

    void Tick()
    {
        if (!_visible || TopLevel.GetTopLevel(View) is not { } top) return;
        top.RequestAnimationFrame(_ => { if (_play && _smoke && _scene != null) { _phase = (_phase + 0.12) % 8; _view.InvalidateVisual(); } Tick(); });
    }

    /// <summary>Sets the wind for one place on the wing.</summary>
    public void Show(LocalFlow q) { (_speed, _chord) = (Math.Round(q.Speed, 1), Math.Round(q.Station.Chord, 1)); _alphaSlider.Value = q.Alpha; }

    public void Rebuild()
    {
        void Set(Action a) { a(); Update(); }
        _right.Content = new StackPanel { Spacing = 12, Children = {
            Ui.Group("Tunnel", new Grid { ColumnDefinitions = new("*,Auto"), Children = { Ui.Text("Angle of attack", "label"), Ui.At(_angle.Free(), 1) } }, _alphaSlider.Free(),
                Ui.Number("Airspeed", () => _speed, v => Set(() => _speed = v), Unit.None, 0.5, 100, 1, suffix: "m/s"), Ui.Number("Chord", () => _chord, v => Set(() => _chord = v), Unit.Mm, 10, 5000, 10),
                Ui.Button("Take from my wing", () => Set(() => { _speed = Doc.Project.Flight.Speed; _chord = Doc.Project.Sections[0].Chord; Rebuild(); }), "link")),
            Ui.Group("Show", Toggle("Smoke", _smoke, v => _smoke = v), Toggle("Moving", _play, v => _play = v), Toggle("Pressure", _pressure, v => _pressure = v), Toggle("Boundary layer", _layer, v => _layer = v), Toggle("Forces", _forces, v => _forces = v)),
            _facts.Free(), Ui.Note("Smoke is ideal flow at the predicted lift. Forces, transition and separation come from the neural model. The wake behind a separation point is an estimate, not a CFD result.") } };
        Update();
        Control Toggle(string s, bool on, Action<bool> set) { var c = new CheckBox { Content = s, IsChecked = on }; ToolTip.SetTip(c, Tips.For("tunnel/" + s)); c.IsCheckedChanged += (_, _) => { set(c.IsChecked == true); _view.InvalidateVisual(); }; return c; }
    }
    readonly TextBlock _angle = Ui.Text("", "mono");

    void Update()
    {
        _angle.Text = $"{_alpha:0.##}°"; var foil = _foil();
        double re = Doc.Project.Flight.Re(_chord, _speed), a = _alpha, nc = Doc.Project.Flight.NCrit;
        _run.Run(() =>
        {
            if (!ReferenceEquals(_flowFor, foil))
            {
                var flow = new PanelFlow(foil); var grid = new (P, P, P)[Nx * Ny];
                Parallel.For(0, Ny, j => { for (int i = 0; i < Nx; i++) grid[j * Nx + i] = flow.Basis(new(X0 + (X1 - X0) * (i + 0.5) / Nx, Y0 + (Y1 - Y0) * (j + 0.5) / Ny)); });
                (_flow, _grid, _flowFor) = (flow, grid, foil);
            }
            var aero = NeuralFoil.Accurate.Analyze(foil.Kulfan, a, re, nc); var w = _flow!.Weights(a, aero.CL); var outline = foil.Sample();
            P Vel(P q) { var (x, y, g) = _flow.Basis(q); return x * w.X + y * w.Y + g * w.G; }
            // The tunnel wind is level, so seed smoke on a line square to it, ahead of the tilted section.
            var lines = Enumerable.Range(0, 33).AsParallel().AsOrdered().Select(k =>
            {
                var q = new P(-0.62, -0.62 + 1.24 * k / 32).Rotate(a, new(0.25, 0)); var l = new List<P> { q };
                for (int s = 0; s < 260 && l.Count < 260; s++)
                {
                    var v1 = Vel(q); var v = Vel(q + v1 * (Dt / 2)); if (v.Length > 4) v = v.Unit * 4; q += v * Dt;
                    if (Geo.Contains(outline, q)) break;
                    l.Add(q); if (q.Rotate(-a, new(0.25, 0)).X > 1.6) break;
                }
                return l.ToArray();
            }).ToList();
            var cp = _grid!.Select(b => { var v = b.X * w.X + b.Y * w.Y + b.G * w.G; return 1 - v.Dot(v); }).ToArray();
            return (Aero: aero, Lines: lines, Cp: cp, Re: re);
        }, r =>
        {
            _scene = new(foil, r.Aero, r.Lines, Map(r.Cp), Separation(r.Aero.UpperH, r.Aero.XtrTop), Separation(r.Aero.LowerH, r.Aero.XtrBottom), a);
            double q = 0.5 * Doc.Project.Flight.Density * _speed * _speed * _chord / 1000; var s = _scene; var x = s.Aero;
            string Tr(double v) => v > 0.99 ? "none" : $"{v:0%} chord"; string Sep(double v) => double.IsNaN(v) ? "none" : $"from {v:0%}";
            _facts.Content = Ui.Group("Readings", Ui.Facts(("Reynolds number", Ui.Re(r.Re)), ("CL", $"{x.CL:0.000}"), ("CD", $"{x.CD:0.00000}"), ("CL / CD", $"{x.LD:0.0}"), ("CM", $"{x.CM:0.000}"),
                ("Lift per metre", $"{q * x.CL:0.00} N"), ("Drag per metre", $"{q * x.CD:0.000} N"), ("Turbulent, top", Tr(x.XtrTop)), ("Turbulent, bottom", Tr(x.XtrBottom)), ("Separated, top", Sep(s.SepTop)), ("Separated, bottom", Sep(s.SepBottom)), ("Model trust", $"{x.Confidence:0%}")));
            _view.InvalidateVisual();
        });
    }

    /// <summary>First station from which the shape factor stays above 3 to the tail. A bubble that reattaches does not count.</summary>
    static double Separation(double[] h, double xtr)
    {
        int i = h.Length; while (i > 0 && h[i - 1] > 3) i--;
        double x = (i + 0.5) / h.Length; if (xtr < 0.99) x = Math.Max(x, xtr);
        return x > 0.94 ? double.NaN : x;
    }

    static WriteableBitmap Map(double[] cp)
    {
        // Suction in warm, pressure in green, freestream clear.
        var bmp = new WriteableBitmap(new(Nx, Ny), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul); using var f = bmp.Lock(); var row = new byte[Nx * 4];
        for (int j = 0; j < Ny; j++)
        {
            for (int i = 0; i < Nx; i++)
            {
                double v = cp[(Ny - 1 - j) * Nx + i], a = Math.Min(0.85, Math.Pow(Math.Min(1, Math.Abs(v) / 1.6), 0.8)); var (r, g, b) = v < 0 ? (226, 120, 50) : (52, 138, 104);
                row[i * 4] = (byte)(b * a); row[i * 4 + 1] = (byte)(g * a); row[i * 4 + 2] = (byte)(r * a); row[i * 4 + 3] = (byte)(255 * a);
            }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, f.Address + j * f.RowBytes, row.Length);
        }
        return bmp;
    }

    void Paint(Painter g)
    {
        if (_scene is not { } s) return;
        var pivot = new P(0.25, 0); P T(P q) => q.Rotate(-s.Alpha, pivot); var o = s.Foil.Sample();
        if (_pressure && s.Map != null)
        {
            var c = g.At(pivot); double rad = s.Alpha * Math.PI / 180;
            using (g.Ctx.PushTransform(Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateRotation(rad) * Matrix.CreateTranslation(c.X, c.Y)))
            using (g.Ctx.PushOpacity(0.75))
                g.Ctx.DrawImage(s.Map, new Rect(g.At(X0, Y1), g.At(X1, Y0)));
        }
        if (_smoke)
        {
            var faint = Look.Pen(new SolidColorBrush(Color.Parse("#26251e"), 0.16), 1); var puff = Look.Pen(new SolidColorBrush(Color.Parse("#26251e"), 0.62), 1.6);
            foreach (var l in s.Lines)
            {
                var q = l.Select(T).ToArray(); if (q.Length < 2) continue; g.Line(q, faint);
                // Puffs are equal steps in time, so they stretch where the air is fast.
                for (double k = _phase - 8; k < q.Length; k += 8)
                {
                    int a = Math.Max(0, (int)k), b = Math.Min(q.Length - 1, (int)k + 3); if (b <= a) continue;
                    g.Line(q[a..(b + 1)], puff);
                }
            }
        }
        void Wake(double sep, bool upper)
        {
            if (double.IsNaN(sep)) return;
            double y = Airfoil.Side(o, sep, upper), sign = upper ? 1 : -1, grow = (1 - sep) * 0.35; var tail = upper ? o[0] : o[^1];
            var edge = Enumerable.Range(0, 21).Select(i => { double t = i / 20.0; return T(new P(sep + (1.02 - sep) * t, y)) + new P(0, sign * (0.004 + grow * 0.5 * t)); }).ToList();
            var foot = Enumerable.Range(0, 21).Select(i => T(new P(1 - (1 - sep) * i / 20.0, Airfoil.Side(o, 1 - (1 - sep) * i / 20.0, upper)))).ToList();
            var far = new P(1.5, (edge[^1].Y + T(tail).Y) / 2); g.Poly([[.. edge, far, .. foot]], new SolidColorBrush(Color.Parse("#f2f1ed"), 0.9), Look.Pen(Look.Crimson, 1, new DashStyle([4, 3], 0)));
            g.Text(new P(1.06, P.Lerp(edge[^1], T(tail), 0.5).Y), "separated flow (estimate)", 0, 0, 12, Look.Ink);
        }
        Wake(s.SepTop, true); Wake(s.SepBottom, false);
        if (_layer) foreach (bool up in new[] { true, false })
        {
            var (th, h, xtr) = up ? (s.Aero.UpperTheta, s.Aero.UpperH, s.Aero.XtrTop) : (s.Aero.LowerTheta, s.Aero.LowerH, s.Aero.XtrBottom); double sign = up ? 1 : -1; int n = 32;
            var wall = Enumerable.Range(0, n).Select(i => { double x = (i + 0.5) / n; return new P(x, Airfoil.Side(o, x, up)); }).ToArray();
            // Edge thickness from momentum thickness and shape factor (Drela's correlation).
            var rim = wall.Select((q, i) => q + new P(0, sign * Math.Clamp(th[i] * (3.15 + 1.72 / Math.Max(0.2, h[i] - 1) + h[i]), 0, 0.12))).ToArray();
            int k = Math.Clamp((int)(xtr * n), 0, n - 1);
            void Band(int a, int b, IBrush br) { if (b > a) g.Poly([[.. wall[a..(b + 1)].Select(T), .. rim[a..(b + 1)].Reverse().Select(T)]], br, null); }
            int end = double.IsNaN(up ? s.SepTop : s.SepBottom) ? n - 1 : Math.Clamp((int)((up ? s.SepTop : s.SepBottom) * n), 0, n - 1); k = Math.Min(k, end);
            Band(0, k, new SolidColorBrush(Color.Parse("#1f8a65"), 0.75)); Band(k, end, new SolidColorBrush(Color.Parse("#8a5a9e"), 0.7));
            if (xtr < 0.99) { var q = T(new(xtr, Airfoil.Side(o, xtr, up))); g.Dot(q, 4, Look.Series[2]); g.Text(q, "turns turbulent", 0, up ? -24 : 24, 11, Look.Ink, 0.5); }
        }
        g.Poly([o.Select(T).ToArray()], Look.Parchment, Look.Pen(Look.Ink, 1.6));
        if (_forces)
        {
            var c = T(pivot); Arrow(new(0, 0.22 * s.Aero.CL), Look.Series[0], $"lift {s.Aero.CL:0.00}"); Arrow(new(0.22 * s.Aero.CD * 10, 0), Look.Ink, $"drag {s.Aero.CD:0.0000}, drawn 10x");
            void Arrow(P v, IBrush b, string t)
            {
                if (v.Length < 0.004) return; var e = c + v; var pen = Look.Pen(b, 2.5); double k = Math.Min(0.02, v.Length * 0.4); var u = v.Unit * k; g.Line(c, e, pen); g.Line(e, e - u + u.Left * 0.5, pen); g.Line(e, e - u - u.Left * 0.5, pen);
                var f = Look.Text(t, 12, Look.Ink); var q = g.At(e); var at = new Avalonia.Point(q.X + 10, q.Y - f.Height / 2); g.Ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#f7f7f4"), 0.85), null, new Rect(at, new Size(f.Width, f.Height)).Inflate(new Thickness(4, 2)), 4, 4); g.Ctx.DrawText(f, at);
            }
        }
        g.Ctx.DrawText(Look.Text(s.Foil.Name, 22, Look.Ink), new(16, 10));
    }
}
