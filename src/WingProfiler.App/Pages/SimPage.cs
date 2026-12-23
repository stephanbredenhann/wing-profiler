using Avalonia.Controls;
using Avalonia.Media;
using WingProfiler.App.Controls;
using WingProfiler.Core;

namespace WingProfiler.App.Pages;

/// <summary>The whole model in flight: will it balance, will the spar hold, how does it glide, how long does it fly.</summary>
public sealed class SimPage : IPage
{
    readonly ContentControl _left = new(), _right = new(), _centre = new(); readonly Latest _run = new(); int _mode; bool _visible; DateTime _started;
    readonly Drawing _top = new() { Pad = 36 }, _glide = new() { Pad = 40 };
    readonly Chart _cm = new() { Title = "Pitching moment about the balance point", XName = "angle of attack, °", YName = "CM", YFormat = "0.0##" }, _trim = new() { Title = "Tail angle for level flight", XName = "airspeed, m/s", YName = "degrees", XFormat = "0", YFormat = "0.#" },
        _use = new() { Title = "Spar strength in use", XName = "root to tip", YName = "of its strength", XFormat = "0%", YFormat = "0%", Legend = true }, _moment = new() { Title = "Bending moment", XName = "root to tip", YName = "N m", XFormat = "0%", YFormat = "0.0#" }, _bend = new() { Title = "Bend at the design load", XName = "root to tip", YName = "mm", XFormat = "0%", YFormat = "0" },
        _speed = new() { Title = "Airspeed after launch", XName = "seconds", YName = "m/s", XFormat = "0.#", YFormat = "0.#" }, _angle = new() { Title = "Angle of attack after launch", XName = "seconds", YName = "degrees", XFormat = "0.#", YFormat = "0.#", Legend = true },
        _power = new() { Title = "Power for level flight", XName = "airspeed, m/s", YName = "W from the battery", XFormat = "0", YFormat = "0", Legend = true }, _time = new() { Title = "Flight time", XName = "airspeed, m/s", YName = "minutes", XFormat = "0", YFormat = "0" };
    sealed record Result(Project P, Sim Sim, Strength Strength, List<Frame> Path, Trim? Trim); Result? _r;
    public Control View { get; }

    public SimPage()
    {
        _top.Extent = () => { if (_r is not { } r) return default; var m = r.P.Model; double back = Math.Max(r.P.Sections.Max(s => s.LeX + s.Chord), m.HasTail ? m.TailBack + m.TailChord : 0), front = Math.Min(0, r.P.Sections.Min(s => s.LeX)); return new(-r.Sim.Wing.Span / 2, -back, r.Sim.Wing.Span / 2, -front); };
        _top.Paint = PaintTop; _top.Empty = _glide.Empty = "Nothing to show yet"; _glide.Paint = PaintGlide; Ui.TitleTip(_top, "The model from above. The wheel zooms, dragging pans, a double click fits."); Ui.TitleTip(_glide, "The flight from the side, to scale and in real time. The model is drawn larger when it would be too small to see. The wheel zooms, dragging pans, a double click fits.");
        _glide.Extent = () => _r is not { Path: { Count: > 1 } q } ? default : new(q.Min(f => f.X) - 0.5, 0, q.Max(f => f.X) + 0.5, Math.Max(q.Max(f => f.H) + 0.5, 1));
        var seg = Ui.Segments("sim", 0, i => { _mode = i; Rebuild(); }, "Balance", "Strength", "Launch", "Power");
        View = Ui.Page(Ui.Scroll(_left), new Grid { RowDefinitions = new("Auto,*"), Children = { seg, Ui.At(_centre, 0, 1) } }, Ui.Scroll(_right));
        View.AttachedToVisualTree += (_, _) => { _visible = true; Tick(); }; View.DetachedFromVisualTree += (_, _) => _visible = false;
    }

    void Tick() { if (_visible && TopLevel.GetTopLevel(View) is { } top) top.RequestAnimationFrame(_ => { if (_mode == 2) _glide.InvalidateVisual(); Tick(); }); }

    public void Rebuild()
    {
        var p = Doc.Project; var m = p.Model; var f = p.Flight;
        Control Weight() => Ui.Number("Flying weight", () => f.MassG, v => f.MassG = v, Unit.None, 1, 1e6, 10, suffix: "g");
        Control Cruise() => Ui.Number("Cruise speed", () => f.Speed, v => f.Speed = v, Unit.None, 1, 150, 0.5, suffix: "m/s");
        Control Point() => Ui.Number("Balance point", () => f.CgPercent, v => f.CgPercent = v, Unit.Percent, 0, 100, 1);
        Control Tail() => Ui.Group("Tail", Ui.Number("Tail span", () => m.TailSpan, v => m.TailSpan = v, Unit.Mm, 0, 1e4, 10), Ui.Number("Tail chord", () => m.TailChord, v => m.TailChord = v, Unit.Mm, 0, 1e4, 5), Ui.Number("Tail behind the wing", () => m.TailBack, v => m.TailBack = v, Unit.Mm, -1e4, 1e5, 10), Ui.Note("Set the span to 0 for a flying wing."));
        var box = new StackPanel { Spacing = 12 };
        switch (_mode)
        {
            case 0: box.Children.AddRange([Tail(), Ui.Group("Model", Weight(), Cruise(), Point(), Ui.Number("Aileron throw", () => m.AileronThrow, v => m.AileronThrow = v, Unit.Deg, 0, 40, 1), Ui.Button("Set a 10 % margin", SetMargin))]); break;
            case 1:
                box.Children.Add(Ui.Group("Load", Weight(), Ui.Number("Design load", () => m.DesignG, v => m.DesignG = v, Unit.None, 1, 100, 1, suffix: "g"), Cruise()));
                foreach (var (s, i) in p.Structure.Spars.Select((s, i) => (s, i)).Where(q => q.s.Kind != SparKind.BoxHole))
                {
                    var rows = new List<Control> { Ui.Choice("Material", () => s.Material, v => s.Material = v, [.. Enum.GetValues<Material>().Select(v => (v, v.ToString()))]), Ui.Number(s.Kind == SparKind.Tube ? "Diameter" : "Spar width", () => s.Width, v => s.Width = v, Unit.SmallMm, 0.2, 200, 0.5) };
                    if (s.Kind == SparKind.Tube) rows.Add(Ui.Number("Wall", () => s.Wall, v => s.Wall = v, Unit.SmallMm, 0.1, 100, 0.25)); else if (s.Kind is not (SparKind.SlottedWeb or SparKind.FullHeight)) rows.Add(Ui.Number("Spar height", () => s.Height, v => s.Height = v, Unit.SmallMm, 0.2, 200, 0.5));
                    box.Children.Add(Ui.Group($"Spar {i + 1}", rows));
                }
                break;
            case 2: box.Children.AddRange([Ui.Group("Launch", Ui.Number("Launch speed", () => m.LaunchSpeed, v => m.LaunchSpeed = v, Unit.None, 1, 100, 0.5, suffix: "m/s"), Ui.Number("Launch angle", () => m.LaunchAngle, v => m.LaunchAngle = v, Unit.Deg, -60, 80, 1), Ui.Number("Launch height", () => m.LaunchHeight, v => m.LaunchHeight = v, Unit.None, 0.2, 500, 0.5, suffix: "m")), Ui.Group("Model", Weight(), Point(), Cruise()), Tail()]); break;
            default: box.Children.AddRange([Ui.Group("Motor", Ui.Number("Battery", () => m.BatteryWh, v => m.BatteryWh = v, Unit.None, 0, 1e5, 1, suffix: "Wh"), Ui.Number("Full throttle", () => m.MotorW, v => m.MotorW = v, Unit.None, 0, 1e6, 10, suffix: "W"), Ui.Number("Efficiency", () => m.Efficiency, v => m.Efficiency = v, Unit.Percent, 5, 95, 5)), Ui.Group("Model", Weight(), Cruise(), Ui.Number("Other drag, CD", () => f.RestCD, v => f.RestCD = v, Unit.None, 0, 0.2, 0.001))]); break;
        }
        _left.Content = box; foreach (var c in new Control[] { _top, _glide, _cm, _trim, _use, _moment, _bend, _speed, _angle, _power, _time }) c.Free(); foreach (var c in new[] { _cm, _trim, _use, _moment, _bend, _speed, _angle, _power, _time }) c.Empty = "Nothing to show yet";
        _centre.Content = _mode switch { 0 => Split(_top, _cm, _trim), 1 => Split(_use, _moment, _bend), 2 => Split(_glide, _speed, _angle), _ => Split(_power, _time) }; Refresh();
        static Control Split(Control main, params Control[] below)
        {
            var row = new Grid { ColumnDefinitions = [.. below.Select(_ => new ColumnDefinition(1, GridUnitType.Star))] }; foreach (var (c, i) in below.Select((c, i) => (c, i))) row.Children.Add(Ui.At(c, i));
            return new Grid { RowDefinitions = [new(6, GridUnitType.Star), new(12, GridUnitType.Pixel), new(5, GridUnitType.Star)], Children = { Ui.Sheet(main), Ui.At(Ui.Sheet(row), 0, 2) } };
        }
    }

    void SetMargin()
    {
        if (_r is not { } r || Doc.Project.Problems().Count > 0) return;
        var w = Doc.Project.Stats(); var l = new Lattice(Doc.Snapshot()); double at = ((l.Neutral - 0.1 * l.Mac) * 1000 - w.MacLeX) / w.Mac * 100; if (!double.IsFinite(at)) return;
        Doc.Project.Flight.CgPercent = Math.Round(Math.Clamp(at, 0, 100), 1); Doc.Commit(true); if (at is < 0 or > 100) Files.Report("A 10 % margin would put the balance point off the wing. Change the tail first.");
    }

    public void Refresh()
    {
        var p = Doc.Snapshot(); _run.Cancel();
        if (p.Problems() is { Count: > 0 } bad) { Fail(bad); return; }
        _run.Run(() => { var s = new Sim(p); return new Result(p, s, s.Strength(), s.Launch(), s.TrimAt(p.Flight.Speed)); }, r => { _r = r; _started = DateTime.UtcNow; _top.InvalidateVisual(); _glide.InvalidateVisual(); Show(r); }, e => Fail([e.Message]));
    }

    /// <summary>Takes the old curves away, so they cannot pass for the new design's.</summary>
    void Fail(IEnumerable<string> why)
    {
        _r = null; foreach (var c in new[] { _cm, _trim, _use, _moment, _bend, _speed, _angle, _power, _time }) { c.Marker = null; c.Series = []; }
        _top.InvalidateVisual(); _glide.InvalidateVisual(); _right.Content = Ui.Group("Fix first", why.Select(b => (Control)Ui.Text(b, "bad", TextWrapping.Wrap)));
    }

    void Show(Result r)
    {
        var (p, s, m) = (r.P, r.Sim, r.P.Model); double cruise = p.Flight.Speed, set = p.Sections[0].Twist; /* the simulation measures from the reference plane, builders from the root section */ var facts = new List<(string, string)>(); string say; bool good; string note;
        var cannot = m.HasTail ? cruise < s.StallSpeed ? $"Cruise speed is below the stall speed of {s.StallSpeed:0.0} m/s." : "The model cannot fly level at the cruise speed. The tail may be too small or too close, or the balance point too far off." : "This flying wing does not balance itself. Move the balance point forward, or use washout with sweep, or a reflexed section.";
        switch (_mode)
        {
            case 0:
                var l = s.Lattice; double k = l.Margin;
                (say, good) = k < 0 ? ("Unstable: the balance point is behind the neutral point.", false) : k < 0.05 ? ("Barely stable. Expect a twitchy model.", false) : k > 0.3 ? ("Very nose heavy. It will need a lot of up elevator to land.", false) : r.Trim == null ? (cannot, false) : ("Stable.", true);
                facts.AddRange([("Stability margin", $"{k:0%}"), ("Neutral point", Ui.Len(l.Neutral * 1000) + " back"), ("Balance point", Ui.Len(l.Cg * 1000) + " back")]);
                if (r.Trim is { } t) facts.AddRange(m.HasTail ? [("Tail angle to the wing", $"{t.TailAngle - set:0.0}°"), ("Wing angle in cruise", $"{t.Alpha + set:0.0}°")] : [("Flies itself at", $"{t.Speed:0.0} m/s")]);
                if (l.RollPerSpeed != 0) facts.AddRange([("Roll rate in cruise", $"{l.RollPerSpeed * cruise * 180 / Math.PI:0}°/s"), ("One full roll", $"{2 * Math.PI / (l.RollPerSpeed * cruise):0.0} s")]);
                note = "The body is not counted. It moves the neutral point forward a little, so keep some margin in hand." + (l.RollPerSpeed == 0 ? " Add an aileron on the Structure page to see the roll rate." : "");
                _cm.Series = [new("CM", s.MomentCurve().Select(q => new P(q.X + set, q.Y)).ToList(), Look.Series[0])]; _cm.Marker = r.Trim is { } c ? (c.Alpha + set, "cruise") : null;
                _trim.Series = [new("Tail angle", Enumerable.Range(0, 40).Select(i => s.StallSpeed * (1.02 + i * 0.05)).Select(v => m.HasTail && s.TrimAt(v) is { } q ? new P(v, q.TailAngle - set) : new P(v, double.NaN)).ToList(), Look.Series[0])]; _trim.Marker = (cruise, "cruise");
                break;
            case 1:
                var g = r.Strength; double breaks = m.DesignG / g.Worst;
                (say, good) = g.Problem != null ? (g.Problem, false) : g.Worst > 1 ? ($"The spar breaks before {m.DesignG:0.#} g.", false) : g.Worst > 0.67 ? ("It holds, with less than half again in reserve.", false) : ("It holds, with at least half again in reserve.", true);
                facts.AddRange([("Bending at the root", $"{g.Moment[0]:0.00} N m"), ("Shear at the root", $"{g.Shear[0]:0.0} N")]);
                if (double.IsFinite(g.Worst)) facts.AddRange([("Strength in use", $"{g.Worst:0%}"), ("Weakest at", $"{g.WorstAt:0%} span"), ("Breaks at about", $"{breaks:0.0} g"), ("Hard pull-up limit", breaks > 1 ? $"{s.StallSpeed * Math.Sqrt(breaks):0.0} m/s" : "none"), ("Tip bends up", Ui.Len(g.Bend[^1], 0))]);
                var open = Doc.Project.Structure.Spars.Select((q, i) => (q, i)).Where(q => q.q.Kind == SparKind.TopAndBottom && q.q.ShearWeb <= 0).Select(q => $"{q.i + 1}").ToList(); if (open.Count > 0 && good) (say, good) = ($"It holds only with shear webs between the strips, and spar {string.Join(" and ", open)} has none. Add them on the Structure page.", false);
                facts.Add(("5 m/s gust in cruise", $"{s.GustG(cruise, 5):0.0} g"));
                note = "Spars only, with handbook strengths. Top and bottom strips are taken to work as one, which needs shear webs glued between them. Joints, sheeting and flutter are not checked. Test the real wing by loading it.";
                List<P> Curve(double[] y) => g.Y.Zip(y, (a, b) => new P(a, double.IsFinite(b) ? b : double.NaN)).ToList();
                _use.Series = [new("in use", Curve(g.Use), Look.Series[0]), new("breaks", [new(0, 1), new(1, 1)], Look.Series[4], true)]; _use.YRange = (0, Math.Clamp(g.Use.Where(double.IsFinite).DefaultIfEmpty(1).Max() * 1.15, 1.15, 5));
                _moment.Series = [new("Bending moment", Curve(g.Moment), Look.Series[0])]; _bend.Series = [new("Bend", g.Problem != null ? [] : Curve(g.Bend), Look.Series[0])];
                break;
            case 2:
                note = "Motor off, elevator fixed at its cruise setting, still air. How the weight is spread is estimated from the tail length.";
                if (r.Path.Count < 2) { (say, good) = (r.Trim == null ? cannot : "This launch could not be worked out. Check the weight and the launch speed.", false); _speed.Series = _angle.Series = []; break; }
                double stall = s.Polar.Stall.Alpha + set; var end = r.Path[^1]; var hit = r.Path.FirstOrDefault(f => f.Alpha + set > stall); bool stalled = hit.T > 0 || r.Path[0].Alpha + set > stall, down = end.H <= 0;
                (say, good) = s.Lattice.Margin < 0 ? ("Unstable: it will not hold a glide.", false) : stalled ? ($"It stalls {hit.T:0.0} s after launch.", false) : end.Speed > 1.6 * cruise ? ("It dives in.", false) : ("A clean glide.", true);
                facts.AddRange([("Distance", $"{end.X:0.0} m"), ("Time in the air", down ? $"{end.T:0.0} s" : "over a minute"), ("Lowest speed", $"{r.Path.Min(f => f.Speed):0.0} m/s"), ("Highest point", $"{r.Path.Max(f => f.H):0.0} m")]);
                if (down) facts.AddRange([("Speed at the ground", $"{end.Speed:0.0} m/s"), ("Distance / height", $"{end.X / m.LaunchHeight:0.0}")]);
                _speed.Series = [new("Airspeed", r.Path.Select(f => new P(f.T, f.Speed)).ToList(), Look.Series[0])]; _angle.Series = [new("angle", r.Path.Select(f => new P(f.T, f.Alpha + set)).ToList(), Look.Series[0]), new("stall", [new(0, stall), new(end.T, stall)], Look.Series[4], true)];
                break;
            default:
                double eff = m.Efficiency / 100, thrust = m.MotorW * eff; var need = s.DragPower(); if (need.Count < 2) { (say, good, note) = ("The wing cannot carry this weight.", false, ""); _power.Series = _time.Series = []; break; }
                double Drag(double v) { int i = Math.Clamp(need.FindIndex(q => q.X >= v), 1, need.Count - 1); return need[i - 1].Y + (need[i].Y - need[i - 1].Y) * (v - need[i - 1].X) / Math.Max(1e-9, need[i].X - need[i - 1].X); }
                double top = s.TopSpeed(need, thrust); double Minutes(double v) => m.BatteryWh * 0.8 * 60 * eff / Drag(v); var speeds = Enumerable.Range(0, 60).Select(i => need[0].X + (Math.Min(need[^1].X, Math.Max(Math.Max(2.5 * need[0].X, cruise * 1.2), top * 1.1)) - need[0].X) * i / 59).ToList();
                var hold = speeds.Where(v => (m.MotorW <= 0 || Drag(v) <= thrust) && s.TrimAt(v) != null).ToList(); double climb = speeds.Max(v => thrust - Drag(v)) / (p.Flight.MassG / 1000 * 9.80665); bool can = r.Trim != null && cruise >= need[0].X && cruise <= need[^1].X;
                (say, good) = !can ? (cannot, false) : m.MotorW <= 0 || m.BatteryWh <= 0 ? ("No motor or battery set.", true) : Drag(cruise) > thrust ? ("The motor is too weak for this cruise speed.", false) : ("The motor can hold the cruise speed.", true);
                if (can) facts.AddRange([("Battery power in cruise", $"{Drag(cruise) / eff:0} W"), ("Flight time in cruise", $"{Minutes(cruise):0} min")]);
                if (can && m.MotorW > 0 && Drag(cruise) > thrust) facts.Clear();
                if (hold.Count > 0) { double longest = hold.MaxBy(Minutes), far = hold.MaxBy(v => v * Minutes(v)); facts.AddRange([("Longest flight", $"{Minutes(longest):0} min at {longest:0.0} m/s"), ("Longest range", $"{far * Minutes(far) * 0.06:0.0} km at {far:0.0} m/s")]); } else facts.Add(("Longest flight", "none"));
                if (m.MotorW > 0) facts.AddRange([("Best climb", climb > 0 ? $"{climb:0.0} m/s" : "none"), ("Fastest level", top <= 0 ? "none" : top >= need[^1].X ? $"over {top:0} m/s" : $"{top:0.0} m/s")]);
                note = "Uses 80 % of the battery in level flight and still air. Real propellers lose efficiency away from their best speed, so expect less at both ends.";
                _power.Series = [new("needed", speeds.Select(v => new P(v, Drag(v) / eff)).ToList(), Look.Series[0]), .. m.MotorW > 0 ? [new Series("full throttle", [new(speeds[0], m.MotorW), new(speeds[^1], m.MotorW)], Look.Series[1], true)] : Array.Empty<Series>()]; _power.YRange = (0, Math.Max(m.MotorW, speeds.Max(Drag) / eff) * 1.1); _power.Marker = _time.Marker = (cruise, "cruise");
                _time.Series = [new("Flight time", speeds.Select(v => new P(v, hold.Contains(v) ? Minutes(v) : double.NaN)).ToList(), Look.Series[0])];
                break;
        }
        _right.Content = new StackPanel { Spacing = 12, Children = { Ui.Group("Result", [Ui.Text(say, good ? "good" : "bad", TextWrapping.Wrap), Ui.Facts(facts)]), Ui.Note(note) } };
    }

    void PaintTop(Painter g)
    {
        if (_r is not { } r) return; var p = r.P; var m = p.Model; var st = p.Sections.Select(s => (X: p.Lift(s.Y).X, s.LeX, s.Chord)).ToList();
        P[] half = [.. st.Select(s => new P(s.X, -s.LeX)), .. st.AsEnumerable().Reverse().Select(s => new P(s.X, -s.LeX - s.Chord))];
        double cg = r.Sim.Lattice.Cg * 1000, np = r.Sim.Lattice.Neutral * 1000;
        if (m.HasTail) { g.Line(new P(0, -p.Sections[0].Chord), new P(0, -m.TailBack), Look.Pen(Look.Stone, 3)); g.Poly([Geo.Rect(-m.TailSpan / 2, -m.TailBack - m.TailChord, m.TailSpan / 2, -m.TailBack)], Look.Bone, Look.Pen(Look.Ink, 1.2)); }
        foreach (int side in new[] { 1, -1 }) g.Poly([half.Select(q => new P(q.X * side, q.Y)).ToArray()], Look.Bone, Look.Pen(Look.Ink, 1.4));
        g.Dot(new(0, -np), 5, Look.Series[1]); g.Dot(new(0, -cg), 5, Look.Series[0]);
        bool close = Math.Abs(np - cg) * g.Scale < 16; g.Text(new(0, -cg), "balance point", 12, close ? cg < np ? -8 : 8 : 0, 12, Look.Ink); g.Text(new(0, -np), "neutral point", 12, close ? cg < np ? 8 : -8 : 0, 12, Look.Ink);
    }

    void PaintGlide(Painter g)
    {
        if (_r is not { Path: { Count: > 1 } q } r) return; g.Line(new(q[0].X - 1e3, 0), new(q[^1].X + 1e3, 0), Look.Pen(Look.Ash, 1.5)); g.Line(q.Select(f => new P(f.X, f.H)).ToList(), Look.Pen(Look.Series[0], 1.5, new DashStyle([4, 3], 0)));
        double every = Math.Max(0.5, Math.Ceiling(q[^1].T / 12)), t = (DateTime.UtcNow - _started).TotalSeconds % (q[^1].T + 1); foreach (var f in q.Where((f, i) => i > 0 && f.T % every < 0.049)) Plane(f, Look.Mist); Plane(q[Math.Min(q.Count - 1, (int)(t / 0.05))], Look.Ink);
        g.Ctx.DrawText(Look.Text($"One shape every {every:0.#} s", 12), new(12, 8));
        void Plane(Frame f, IBrush b)
        {
            // Drawn at least 34 pixels long, or it would vanish on a long glide.
            double len = Math.Max((r.P.Model.HasTail ? r.P.Model.TailBack + r.P.Model.TailChord : r.P.Sections[0].Chord * 2) / 1000, 34 / g.Scale); P At(double x, double y) => new P(x * len, y * len).Rotate(f.Pitch) + new P(f.X, f.H);
            g.Line(At(0.3, 0), At(-0.7, 0), Look.Pen(b, 2)); g.Line(At(0.12, 0.05), At(-0.12, 0.05), Look.Pen(b, 3.5)); if (r.P.Model.HasTail) g.Line(At(-0.58, 0), At(-0.7, 0.14), Look.Pen(b, 2));
        }
    }
}
