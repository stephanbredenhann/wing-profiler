using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using WingProfiler.Core;
using APoint = Avalonia.Point;

namespace WingProfiler.App.Controls;

/// <summary>Faces of the wing in mm: X aft, Y to the right wing tip, Z up.</summary>
public sealed record Mesh(List<((double X, double Y, double Z)[] Pts, bool Rib)> Faces, List<(double X, double Y, double Z)[]> Lines, double Size);

/// <summary>Small software 3D view: sorts faces by depth and shades them. Drag turns, wheel zooms, double-click resets.</summary>
public sealed class View3D : Control
{
    Mesh? _mesh; double _yaw = -0.6, _pitch = 0.5, _zoom = 1; APoint? _last;
    public Mesh? Mesh { get => _mesh; set { _mesh = value; InvalidateVisual(); } }
    public View3D() { ClipToBounds = true; Focusable = true; }

    /// <summary>Skin = solid wing; otherwise the ribs and spars.</summary>
    public static Mesh Build(Project p, bool skin, List<RibResult>? ribs)
    {
        const int n = 14; var faces = new List<((double, double, double)[], bool)>(); var lines = new List<(double, double, double)[]>();
        var ys = p.RibPositions();
        (double X, double Y, double Z) At(Station r, P q, double side)
        {
            var w = r.ToWing(q); var l = p.Lift(r.Y); double a = p.Sections[p.PanelAt(r.Y)].Dihedral * Math.PI / 180;
            return (w.X + r.LeX, side * (l.X - w.Y * Math.Sin(a)), l.Y + w.Y * Math.Cos(a));
        }
        foreach (double side in new[] { 1.0, -1.0 })
        {
            if (skin)
            {
                var rings = ys.Select(y => { var r = p.At(y); return r.Outline(n).Select(q => At(r, q, side)).ToArray(); }).ToList();
                for (int k = 0; k + 1 < rings.Count; k++) for (int i = 0; i + 1 < rings[k].Length; i++) faces.Add(([rings[k][i], rings[k][i + 1], rings[k + 1][i + 1], rings[k + 1][i]], false));
                faces.Add((rings[^1], false));
            }
            else if (ribs != null)
            {
                foreach (var r in ribs) foreach (var q in r.Parts) faces.Add((Geo.Simplify(q.Outer, 0.15, true).Select(v => At(r.Station, v, side)).ToArray(), true));
                foreach (var s in p.Structure.Spars)
                {
                    var at = ys.Where(y => y >= p.HalfSpan * s.From / 100 - 0.01 && y <= p.HalfSpan * s.To / 100 + 0.01).Select(p.At).ToList();
                    foreach (bool top in s.Kind is SparKind.TopAndBottom or SparKind.SlottedWeb or SparKind.FullHeight ? new[] { true, false } : [s.Kind != SparKind.BottomStrip])
                        lines.Add(at.Select(r => { double x = PartMaker.SparX(p, s, r); var o = r.Outline(60); double u = Airfoil.Side(o, x, true), l = Airfoil.Side(o, x, false); return At(r, new(x, s.Kind is SparKind.Tube or SparKind.BoxHole ? (u + l) / 2 + s.Offset : top ? u : l), side); }).ToArray());
                }
                var all = ys.Select(p.At).ToList();
                lines.Add(all.Select(r => At(r, new(0, r.Outline(20)[20].Y), side)).ToArray()); lines.Add(all.Select(r => At(r, new(r.Chord, 0), side)).ToArray());
            }
        }
        return new(faces, lines, 2 * p.HalfSpan);
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Look.Parchment, new(Bounds.Size)); if (_mesh is not { } m || Bounds.Width < 20) return;
        double s = Math.Min(Bounds.Width * 0.92 / m.Size, Bounds.Height * 1.6 / m.Size) * _zoom, cy = Math.Cos(_yaw), sy = Math.Sin(_yaw), cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double mx = m.Faces.Count == 0 ? 0 : m.Faces.SelectMany(f => f.Pts).Average(q => q.X), mz = m.Faces.Count == 0 ? 0 : m.Faces.SelectMany(f => f.Pts).Average(q => q.Z);
        (double U, double V, double D) View((double X, double Y, double Z) q)
        {
            double x = q.X - mx, z = q.Z - mz, a = q.Y * cy + x * sy, b = -q.Y * sy + x * cy; // turn about the vertical, then tilt towards the viewer
            return (Bounds.Width / 2 + a * s, Bounds.Height / 2 + (b * sp - z * cp) * s, b * cp + z * sp);
        }
        var edge = Look.Pen(new SolidColorBrush(Color.Parse("#26251e"), 0.28), 0.7); var ribPen = Look.Pen(Look.Ink, 0.9); var wood = new SolidColorBrush(Color.Parse("#ead9b8"));
        foreach (var f in m.Faces.Select(f => (P: f.Pts.Select(View).ToArray(), f.Rib)).OrderBy(f => f.P.Average(q => q.D)))
        {
            var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new(f.P[0].U, f.P[0].V), true); foreach (var q in f.P.Skip(1)) c.LineTo(new(q.U, q.V)); c.EndFigure(true); }
            if (f.Rib) { ctx.DrawGeometry(wood, ribPen, g); continue; }
            var (a, b, d) = (f.P[0], f.P[1], f.P[^1]); double ux = b.U - a.U, uy = b.V - a.V, uz = (b.D - a.D) * s, vx = d.U - a.U, vy = d.V - a.V, vz = (d.D - a.D) * s;
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, l = Math.Sqrt(nx * nx + ny * ny + nz * nz) + 1e-9, light = Math.Abs(-0.35 * nx - 0.75 * ny + 0.55 * nz) / l;
            byte T(double lo, double hi) => (byte)(lo + (hi - lo) * Math.Clamp(light, 0, 1)); ctx.DrawGeometry(new SolidColorBrush(Color.FromRgb(T(150, 250), T(148, 247), T(138, 238))), edge, g);
        }
        foreach (var l in m.Lines) for (int i = 1; i < l.Length; i++) { var a = View(l[i - 1]); var b = View(l[i]); ctx.DrawLine(Look.Pen(Look.Amber, 1.6), new(a.U, a.V), new(b.U, b.V)); }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) { if (e.ClickCount == 2) { (_yaw, _pitch, _zoom) = (-0.6, 0.5, 1); InvalidateVisual(); } _last = e.GetPosition(this); e.Pointer.Capture(this); Focus(); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _last = null; e.Pointer.Capture(null); }
    protected override void OnPointerMoved(PointerEventArgs e) { if (_last is not { } l) return; var q = e.GetPosition(this); Turn((q.X - l.X) * 0.008, (q.Y - l.Y) * 0.008); _last = q; }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { _zoom = Math.Clamp(_zoom * Math.Pow(1.15, e.Delta.Y), 0.3, 20); e.Handled = true; InvalidateVisual(); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        var (a, b) = e.Key switch { Key.Left => (-0.1, 0.0), Key.Right => (0.1, 0), Key.Up => (0, -0.1), Key.Down => (0, 0.1), _ => (0, 0) };
        if (a != 0 || b != 0) { Turn(a, b); e.Handled = true; }
    }
    void Turn(double a, double b) { _yaw -= a; _pitch = Math.Clamp(_pitch + b, -1.5, 1.5); InvalidateVisual(); }
}
