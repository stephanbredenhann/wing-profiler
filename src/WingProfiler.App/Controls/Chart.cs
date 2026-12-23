using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using WingProfiler.Core;
using APoint = Avalonia.Point;

namespace WingProfiler.App.Controls;

public sealed record Series(string Name, IReadOnlyList<P> Points, IBrush Brush, bool Dashed = false, bool Dots = false);

/// <summary>Line chart with nice ticks and a hover read-out. The same colour always means the same airfoil.</summary>
public sealed class Chart : Control
{
    public string XName = "", YName = "", XFormat = "0.##", YFormat = "0.###";
    /// <summary>Shown while there are no points.</summary>
    public string Empty = "Calculating";
    string _title = "";
    public string Title { get => _title; set { _title = value; if (Tips.For(value) is { } t) Ui.TitleTip(this, t); } }
    public (double Lo, double Hi)? XRange, YRange;
    /// <summary>Hover picks the nearest point instead of the nearest x. For curves that double back.</summary>
    public bool NearestPoint;
    /// <summary>Names the curves beside the title. Leave off when the page has its own legend.</summary>
    public bool Legend;
    /// <summary>Marked x position with a label, such as the operating point.</summary>
    public (double X, string Label)? Marker;
    /// <summary>Called with the x value where the chart was clicked.</summary>
    public Action<double>? Clicked;
    Func<double, double>? _back;
    IReadOnlyList<Series> _series = []; APoint? _hover;
    public IReadOnlyList<Series> Series { get => _series; set { _series = value; InvalidateVisual(); } }

    public Chart() { ClipToBounds = true; MinHeight = 120; }

    /// <summary>One more decimal than the axis shows.</summary>
    internal static string Finer(string f) => f.EndsWith('%') ? Finer(f[..^1]) + "%" : f.Contains('.') ? f + "#" : f + ".#";

    static double[] Ticks(double lo, double hi, int n)
    {
        double raw = (hi - lo) / n, mag = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / mag, step = (f < 1.5 ? 1 : f < 3.5 ? 2 : f < 7.5 ? 5 : 10) * mag;
        return Enumerable.Range((int)Math.Ceiling(lo / step - 1e-9), Math.Max(0, (int)Math.Floor(hi / step + 1e-9) - (int)Math.Ceiling(lo / step - 1e-9) + 1)).Select(i => i * step).ToArray();
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Look.Parchment, new(Bounds.Size));
        ctx.DrawText(Look.Text(Title, 12, Look.Ink), new(12, 8));
        if (Legend)
        {
            double lx = 16 + Look.Text(Title, 12).Width;
            foreach (var s in _series) { ctx.DrawLine(Look.Pen(s.Brush, 3), new(lx + 8, 16), new(lx + 20, 16)); var t = Look.Text(s.Name, 11); ctx.DrawText(t, new(lx + 25, 9)); lx += t.Width + 32; }
        }
        var pts = _series.SelectMany(s => s.Points).Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y) && (XRange is not { } r || p.X >= r.Lo && p.X <= r.Hi)).ToList();
        Rect area = new(48, 32, Math.Max(10, Bounds.Width - 62), Math.Max(10, Bounds.Height - 66));
        if (pts.Count < 2) { ctx.DrawText(Look.Text(Empty, 15, Look.Ash, Look.Serif), new(area.X, area.Y + 8)); return; }
        double x0 = XRange?.Lo ?? pts.Min(p => p.X), x1 = XRange?.Hi ?? pts.Max(p => p.X), y0 = YRange?.Lo ?? pts.Min(p => p.Y), y1 = YRange?.Hi ?? pts.Max(p => p.Y);
        if (x1 - x0 < 1e-9) x1 = x0 + 1; if (y1 - y0 < 1e-9) y1 = y0 + 1;
        if (YRange == null) { double m = (y1 - y0) * 0.06; y0 -= m; y1 += m; }
        APoint S(P p) => new(area.X + (p.X - x0) / (x1 - x0) * area.Width, area.Bottom - (p.Y - y0) / (y1 - y0) * area.Height);

        _back = x => Math.Clamp(x0 + (x - area.X) / area.Width * (x1 - x0), x0, x1);
        foreach (var t in Ticks(y0, y1, Math.Max(2, (int)(area.Height / 38))))
        {
            double y = S(new(x0, t)).Y; ctx.DrawLine(new Pen(Math.Abs(t) < 1e-9 ? Look.Stone : Look.Grid), new(area.X, y), new(area.Right, y));
            var f = Look.Text(t.ToString(YFormat, CultureInfo.InvariantCulture), 11, Look.Ash, Look.Mono); ctx.DrawText(f, new(area.X - f.Width - 6, y - f.Height / 2));
        }
        foreach (var t in Ticks(x0, x1, Math.Max(2, (int)(area.Width / 64))))
        {
            double x = S(new(t, y0)).X; if (Math.Abs(t) < 1e-9 && x0 < 0) ctx.DrawLine(new Pen(Look.Stone), new(x, area.Y), new(x, area.Bottom));
            var f = Look.Text(t.ToString(XFormat, CultureInfo.InvariantCulture), 11, Look.Ash, Look.Mono); ctx.DrawText(f, new(Math.Min(x - f.Width / 2, Bounds.Width - f.Width - 2), area.Bottom + 5));
        }
        ctx.DrawLine(new Pen(Look.Stone), area.BottomLeft, area.BottomRight);
        var xn = Look.Text(XName, 11); ctx.DrawText(xn, new(area.Right - xn.Width, area.Bottom + 19));
        var yn = Look.Text(YName, 11); ctx.DrawText(yn, new(Bounds.Width - yn.Width - 14, 9));

        if (Marker is { } mk && mk.X >= x0 && mk.X <= x1)
        {
            double x = S(new(mk.X, y0)).X; ctx.DrawLine(Look.Pen(Look.Ash, 1, new DashStyle([3, 3], 0)), new(x, area.Y), new(x, area.Bottom));
            var f = Look.Text(mk.Label, 11, Look.Ink); ctx.DrawText(f, new(x + f.Width + 6 > area.Right ? x - f.Width - 4 : x + 4, area.Y));
        }

        using (ctx.PushClip(area.Inflate(3)))
            foreach (var s in _series.Reverse()) // the first series is the subject, so it is drawn last, on top
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    bool open = false;
                    foreach (var p in s.Points)
                    {
                        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) { if (open) c.EndFigure(false); open = false; continue; }
                        if (!open) { c.BeginFigure(S(p), false); open = true; } else c.LineTo(S(p));
                    }
                    if (open) c.EndFigure(false);
                }
                ctx.DrawGeometry(null, Look.Pen(s.Brush, 2, s.Dashed ? new DashStyle([3, 2.5], 0) : null), g);
                if (s.Dots) foreach (var p in s.Points) ctx.DrawEllipse(s.Brush, null, S(p), 2.5, 2.5);
            }

        if (_hover is not { } h || !area.Inflate(8).Contains(h)) return;
        var rows = new List<(Series S, P P)>();
        foreach (var s in _series)
        {
            var ok = s.Points.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToList(); if (ok.Count == 0) continue;
            rows.Add((s, NearestPoint ? ok.MinBy(p => { var q = S(p); return (q.X - h.X) * (q.X - h.X) + (q.Y - h.Y) * (q.Y - h.Y); }) : ok.MinBy(p => Math.Abs(S(p).X - h.X))));
        }
        if (rows.Count == 0) return;
        if (!NearestPoint) ctx.DrawLine(new Pen(Look.Mist), new(S(rows[0].P).X, area.Y), new(S(rows[0].P).X, area.Bottom));
        foreach (var (s, p) in rows) { ctx.DrawEllipse(Look.Parchment, null, S(p), 6, 6); ctx.DrawEllipse(s.Brush, null, S(p), 4, 4); }
        var lines = rows.Select(r => (r.S.Brush, T: Look.Text($"{r.P.Y.ToString(Finer(YFormat), CultureInfo.InvariantCulture)}  at {r.P.X.ToString(Finer(XFormat), CultureInfo.InvariantCulture)}", 12, Look.Ink, Look.Mono), N: Look.Text(r.S.Name, 11))).ToList();
        double w = lines.Max(l => Math.Max(l.T.Width, l.N.Width)) + 30, hh = lines.Count * 34 + 8;
        double bx = h.X + 14 + w > Bounds.Width ? h.X - 14 - w : h.X + 14, by = Math.Clamp(h.Y - hh / 2, 2, Math.Max(2, Bounds.Height - hh - 2));
        ctx.DrawRectangle(Look.Bone, new Pen(Look.Stone), new Rect(bx, by, w, hh), 4, 4);
        for (int i = 0; i < lines.Count; i++)
        {
            double y = by + 6 + i * 34; ctx.DrawLine(Look.Pen(lines[i].Brush, 3), new(bx + 9, y + 3), new(bx + 9, y + 26));
            ctx.DrawText(lines[i].T, new(bx + 18, y - 1)); ctx.DrawText(lines[i].N, new(bx + 18, y + 14));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e) { _hover = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e) { if (Clicked != null && _back != null && _series.Count > 0) Clicked(_back(e.GetPosition(this).X)); }
    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }
}
