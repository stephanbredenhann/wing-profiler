using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using WingProfiler.Core;
using APoint = Avalonia.Point;

namespace WingProfiler.App.Controls;

/// <summary>World-to-screen drawing helpers handed to a paint callback. World Y points up.</summary>
public sealed class Painter(DrawingContext ctx, double scale, APoint origin)
{
    public DrawingContext Ctx => ctx;
    /// <summary>Pixels per world unit.</summary>
    public double Scale => scale;
    public APoint At(P p) => new(origin.X + p.X * scale, origin.Y - p.Y * scale);
    public APoint At(double x, double y) => At(new P(x, y));

    public StreamGeometry Shape(IEnumerable<IReadOnlyList<P>> rings, bool closed)
    {
        var g = new StreamGeometry(); using var c = g.Open(); c.SetFillRule(FillRule.EvenOdd);
        foreach (var r in rings)
        {
            if (r.Count < 2) continue;
            c.BeginFigure(At(r[0]), closed);
            for (int i = 1; i < r.Count; i++) c.LineTo(At(r[i]));
            c.EndFigure(closed);
        }
        return g;
    }
    public void Poly(IEnumerable<IReadOnlyList<P>> rings, IBrush? fill, IPen? pen) => ctx.DrawGeometry(fill, pen, Shape(rings, true));
    public void Line(IReadOnlyList<P> p, IPen pen) => ctx.DrawGeometry(null, pen, Shape([p], false));
    public void Line(P a, P b, IPen pen) => ctx.DrawLine(pen, At(a), At(b));
    public void Dot(P p, double r, IBrush b) { ctx.DrawEllipse(Look.Parchment, null, At(p), r + 2, r + 2); ctx.DrawEllipse(b, null, At(p), r, r); }
    public void Text(P p, string s, double dx = 0, double dy = 0, double size = 11, IBrush? b = null, double align = 0, bool mono = false)
    {
        var t = Look.Text(s, size, b, mono ? Look.Mono : Look.Sans); var q = At(p); ctx.DrawText(t, new(q.X + dx - t.Width * align, q.Y + dy - t.Height / 2));
    }
}

/// <summary>A pan and zoom surface. Wheel zooms at the pointer, drag pans, double-click fits.</summary>
public sealed class Drawing : Control
{
    public Action<Painter>? Paint;
    public Func<Box>? Extent;
    /// <summary>Called with the world point and the size of one pixel.</summary>
    public Action<P, double>? Clicked;
    /// <summary>Gets a chance to take a drag; return true to stop the view from panning.</summary>
    public Func<P, double, bool>? DragStart;
    public Action<P>? Dragging;
    public Action? DragEnd;
    public string Empty = "";
    public double Pad = 28;

    double _zoom = 1; Vector _pan; APoint? _from; Vector _panFrom; bool _moved, _taken;

    public Drawing() { ClipToBounds = true; Focusable = true; }

    public void Fit() { _zoom = 1; _pan = default; InvalidateVisual(); }

    (double Scale, APoint Origin)? View()
    {
        if (Extent?.Invoke() is not { } b || !(b.W > 0 || b.H > 0) || Bounds.Width < 10) return null;
        double s = Math.Min((Bounds.Width - 2 * Pad) / Math.Max(b.W, 1e-6), (Bounds.Height - 2 * Pad) / Math.Max(b.H, 1e-6)) * _zoom;
        return s > 0 ? (s, new(Bounds.Width / 2 + _pan.X - (b.X0 + b.X1) / 2 * s, Bounds.Height / 2 + _pan.Y + (b.Y0 + b.Y1) / 2 * s)) : null;
    }

    P World(APoint q) { var v = View()!.Value; return new((q.X - v.Origin.X) / v.Scale, (v.Origin.Y - q.Y) / v.Scale); }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Look.Parchment, new(Bounds.Size)); // also makes the whole area clickable
        if (View() is not { } v || Paint == null)
        {
            if (Empty != "") { var t = Look.Text(Empty, 15, Look.Ash, Look.Serif); t.MaxTextWidth = Math.Max(50, Bounds.Width - 40); ctx.DrawText(t, new((Bounds.Width - Math.Min(t.Width, t.MaxTextWidth)) / 2, Bounds.Height / 2 - 10)); }
            return;
        }
        Paint(new(ctx, v.Scale, v.Origin));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (View() == null) return;
        double k = Math.Pow(1.2, e.Delta.Y), z = Math.Clamp(_zoom * k, 0.5, 400); k = z / _zoom; _zoom = z;
        var q = e.GetPosition(this); var c = new Vector(q.X - Bounds.Width / 2, q.Y - Bounds.Height / 2);
        _pan = c - (c - _pan) * k; e.Handled = true; InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (View() is not { } v) return;
        if (e.ClickCount == 2) { Fit(); return; }
        _from = e.GetPosition(this); _panFrom = _pan; _moved = false; e.Pointer.Capture(this); Focus();
        _taken = DragStart?.Invoke(World(_from.Value), 1 / v.Scale) == true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_from is not { } f || View() == null) return;
        var q = e.GetPosition(this);
        if (!_moved && Math.Abs(q.X - f.X) + Math.Abs(q.Y - f.Y) < 4) return;
        _moved = true;
        if (_taken) Dragging?.Invoke(World(q)); else { _pan = _panFrom + (q - f); InvalidateVisual(); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_from is { } f && View() is { } v) { if (_taken) DragEnd?.Invoke(); else if (!_moved) Clicked?.Invoke(World(f), 1 / v.Scale); }
        _from = null; _taken = false; e.Pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        Vector d = e.Key switch { Key.Left => new(40, 0), Key.Right => new(-40, 0), Key.Up => new(0, 40), Key.Down => new(0, -40), _ => default };
        if (d != default) { _pan += d; InvalidateVisual(); e.Handled = true; }
        else if (e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract) { double k = e.Key is Key.OemPlus or Key.Add ? 1.25 : 0.8; _zoom = Math.Clamp(_zoom * k, 0.5, 400); _pan *= k; InvalidateVisual(); e.Handled = true; }
        else if (e.Key is Key.D0 or Key.Home) { Fit(); e.Handled = true; }
    }
}
