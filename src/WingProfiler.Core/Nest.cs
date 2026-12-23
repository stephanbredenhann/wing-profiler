namespace WingProfiler.Core;

public sealed record Placed(Part Part, int Sheet, P At, bool Turned)
{
    public P Map(P q) => (Turned ? new P(-q.X, -q.Y) : q) + At;
    public P[] Map(P[] ring) => ring.Select(Map).ToArray();
}

public static class Nest
{
    const double Cell = 1; // mm

    /// <summary>
    /// True-shape nesting on a 1 mm grid: each part, largest first, goes to the leftmost free spot, either way up.
    /// Parts are never turned sideways, so wood grain stays along the rib.
    /// </summary>
    public static (List<Placed> Placed, List<string> TooBig) Pack(IEnumerable<Part> parts, double sheetW, double sheetH, double gap, double margin)
    {
        int w = (int)((sheetW - 2 * margin) / Cell), h = (int)((sheetH - 2 * margin) / Cell);
        var sheets = new List<ulong[][]>(); var placed = new List<Placed>(); var tooBig = new List<string>();
        var masks = new Dictionary<(Part, bool), (ulong[][] Rows, int W, int H, P Origin)>();
        foreach (var part in parts.SelectMany(q => Enumerable.Repeat(q, q.Quantity)).OrderByDescending(q => q.Bounds.W * q.Bounds.H))
        {
            var opts = new[] { false, true }.Select(t => (Turned: t, Mask: masks.TryGetValue((part, t), out var m) ? m : masks[(part, t)] = Raster(part, t, gap / 2))).ToArray();
            if (w <= 0 || h <= 0 || opts[0].Mask.W > w || opts[0].Mask.H > h) { if (!tooBig.Contains(part.Name)) tooBig.Add(part.Name); continue; }
            for (int s = 0; ; s++)
            {
                if (s == sheets.Count) sheets.Add(Enumerable.Range(0, h).Select(_ => new ulong[w / 64 + 2]).ToArray());
                var best = opts.Select(o => (o.Turned, o.Mask, Spot: Find(sheets[s], o.Mask, w, h))).Where(o => o.Spot.X >= 0).OrderBy(o => o.Spot.X + o.Mask.W).ThenBy(o => o.Spot.Y).FirstOrDefault();
                if (best.Mask.Rows == null) continue;
                var (x, y) = best.Spot;
                for (int r = 0; r < best.Mask.H; r++)
                    for (int k = 0; k < best.Mask.Rows[r].Length; k++) OrAt(sheets[s][y + r], x, k, best.Mask.Rows[r][k]);
                placed.Add(new(part, s, new P(margin + x * Cell, margin + y * Cell) - best.Mask.Origin, best.Turned));
                break;
            }
        }
        return (placed, tooBig);
    }

    static (ulong[][], int, int, P) Raster(Part p, bool turned, double grow)
    {
        var o = turned ? p.Outer.Select(q => new P(-q.X, -q.Y)).ToArray() : p.Outer;
        // Half a cell diagonal more than asked, so rounding to the grid never eats into the gap.
        var fat = Geo.Offset([o], grow + 0.71 * Cell).MaxBy(Geo.Area)!; var b = Geo.Bounds(fat);
        int w = (int)Math.Ceiling(b.W / Cell), h = (int)Math.Ceiling(b.H / Cell);
        var rows = new ulong[h][];
        for (int r = 0; r < h; r++)
        {
            rows[r] = new ulong[w / 64 + 1]; double y = b.Y0 + (r + 0.5) * Cell; var xs = new List<double>();
            for (int i = 0, j = fat.Length - 1; i < fat.Length; j = i++)
                if (fat[i].Y > y != fat[j].Y > y) xs.Add((fat[j].X - fat[i].X) * (y - fat[i].Y) / (fat[j].Y - fat[i].Y) + fat[i].X);
            xs.Sort();
            for (int k = 0; k + 1 < xs.Count; k += 2)
                for (int c = Math.Max(0, (int)((xs[k] - b.X0) / Cell)); c < w && b.X0 + c * Cell < xs[k + 1]; c++) rows[r][c >> 6] |= 1UL << (c & 63);
        }
        return (rows, w, h, new(b.X0, b.Y0));
    }

    static void OrAt(ulong[] row, int x, int k, ulong v)
    {
        int i = (x >> 6) + k, sh = x & 63;
        row[i] |= v << sh;
        if (sh > 0 && v >> (64 - sh) is var hi && hi != 0) row[i + 1] |= hi;
    }

    static (int X, int Y) Find(ulong[][] sheet, (ulong[][] Rows, int W, int H, P) m, int w, int h)
    {
        for (int x = 0; x + m.W <= w; x++)
            for (int y = 0; y + m.H <= h; y++)
            {
                bool hit = false; int sh = x & 63, w0 = x >> 6;
                for (int r = 0; r < m.H && !hit; r++)
                {
                    var row = sheet[y + r]; var mr = m.Rows[r];
                    for (int k = 0; k < mr.Length; k++)
                        if ((row[w0 + k] & (mr[k] << sh)) != 0 || (sh > 0 && w0 + k + 1 < row.Length && (row[w0 + k + 1] & (mr[k] >> (64 - sh))) != 0)) { hit = true; break; }
                }
                if (!hit) return (x, y);
            }
        return (-1, -1);
    }
}
