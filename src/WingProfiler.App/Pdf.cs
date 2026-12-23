using SkiaSharp;
using WingProfiler.Core;

namespace WingProfiler.App;

public static class Pdf
{
    const float Mm = 72f / 25.4f;

    /// <summary>
    /// Full-size drawing cut into A4 (or US Letter) pages. Pages overlap by 10 mm and carry crosses to line them up,
    /// a page number such as B2, and a 100 mm line to check that the printer did not rescale.
    /// </summary>
    public static int Tiled(string file, List<Placed> parts, string title, bool letter)
    {
        if (parts.Count == 0) throw new IOException("there is nothing to print.");
        using var ms = new MemoryStream(); int pages = 0; // written in one go, so a failure leaves no half file
        using (var doc = SKDocument.CreatePdf(ms, new SKDocumentPdfMetadata { Title = title, Creator = "Wing Profiler" }))
        {
            var b = Geo.Bounds(parts.SelectMany(q => q.Map(q.Part.Outer).Concat(q.Part.Engrave.SelectMany(q.Map)))); const double border = 10, lap = 10;
            // Use whichever way up needs less paper.
            (double W, double H) a = letter ? (215.9, 279.4) : (210, 297); int Count(double w, double h) => N(b.W, w) * N(b.H, h); int N(double len, double page) => Math.Max(1, (int)Math.Ceiling((len - lap) / (page - 2 * border - lap)));
            var (pw, ph) = Count(a.W, a.H) <= Count(a.H, a.W) ? (a.W, a.H) : (a.H, a.W); double uw = pw - 2 * border, uh = ph - 2 * border; int nx = N(b.W, pw), ny = N(b.H, ph);
            using var cut = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.2f, IsAntialias = true, Color = SKColors.Black }; using var mark = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.15f, IsAntialias = true, Color = new(0x6b, 0x6a, 0x65) };
            using var ink = new SKPaint { IsAntialias = true, Color = SKColors.Black }; using var font = new SKFont(SKTypeface.Default, 3.2f);
            for (int row = 0; row < ny; row++) for (int col = 0; col < nx; col++)
            {
                double x0 = b.X0 + col * (uw - lap), y1 = b.Y1 - row * (uh - lap); var win = new Box(x0, y1 - uh, x0 + uw, y1);
                var here = parts.Where(q => { var o = Geo.Bounds(q.Map(q.Part.Outer)); return o.X1 > win.X0 && o.X0 < win.X1 && o.Y1 > win.Y0 && o.Y0 < win.Y1; }).ToList(); if (here.Count == 0) continue;
                using var c = doc.BeginPage((float)pw * Mm, (float)ph * Mm); pages++; c.Scale(Mm);
                SKPoint S(P q) => new((float)(q.X - x0 + border), (float)(y1 - q.Y + border));
                void Draw(P[] p, bool closed, SKPaint k) { using var path = new SKPath(); path.MoveTo(S(p[0])); foreach (var q in p.Skip(1)) path.LineTo(S(q)); if (closed) path.Close(); c.DrawPath(path, k); }
                c.Save(); c.ClipRect(new((float)border, (float)border, (float)(pw - border), (float)(ph - border)));
                foreach (var q in here) { foreach (var r in q.Part.Rings) Draw(q.Map(r), true, cut); foreach (var e in q.Part.Engrave) Draw(q.Map(e), false, mark); }
                c.Restore();
                foreach (double mx in new[] { border + lap / 2, pw - border - lap / 2 }) foreach (double my in new[] { border + lap / 2, ph - border - lap / 2 }) { c.DrawLine((float)mx - 4, (float)my, (float)mx + 4, (float)my, mark); c.DrawLine((float)mx, (float)my - 4, (float)mx, (float)my + 4, mark); }
                float by = (float)(ph - 5); c.DrawText($"{title}   page {(char)('A' + row % 26)}{col + 1} of {ny} x {nx}   print at 100%", (float)border, by, font, ink);
                float r0 = (float)(pw - border - 100); c.DrawLine(r0, by, r0 + 100, by, cut); for (int i = 0; i <= 10; i++) c.DrawLine(r0 + i * 10, by, r0 + i * 10, by - (i % 5 == 0 ? 2.5f : 1.5f), cut); c.DrawText("100 mm", r0 + 101 - 14, by - 3f, font, ink);
                doc.EndPage();
            }
            doc.Close();
        }
        File.WriteAllBytes(file, ms.ToArray()); return pages;
    }
}
