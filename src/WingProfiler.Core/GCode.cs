using System.Globalization;
using System.Text;

namespace WingProfiler.Core;

/// <summary>One move read back from a file. A = first axis pair (or X, Y), B = second pair on a hot-wire machine.</summary>
public sealed record GMove(int Line, bool Rapid, P A0, P A1, P B0, P B1, double Z0, double Z1, bool On, double Power, double Seconds);

/// <summary>
/// Reads G-code back into moves. The preview and every safety check use this, not the generator's own data,
/// so what is shown and checked is what the machine will be told to do.
/// </summary>
public static class GCode
{
    public static string N(double v) { var s = v.ToString("0.###", CultureInfo.InvariantCulture); return s == "-0" ? "0" : s; }

    public static List<GMove> Read(string text, string axes = "XYUV", FeedMode mode = FeedMode.InverseTime)
    {
        var r = new List<GMove>(); var pos = new double[5]; // A.x A.y B.x B.y Z
        bool rapid = true, inverse = false, abs = true, on = false; double unit = 1, f = 0, s = 0; int n = 0;
        foreach (var raw in text.Split('\n'))
        {
            n++;
            var line = raw.Split(';')[0].ToUpperInvariant();
            for (int o; (o = line.IndexOf('(')) >= 0;) { int c = line.IndexOf(')', o); line = c < 0 ? line[..o] : line.Remove(o, c - o + 1); }
            var next = (double[])pos.Clone(); bool moved = false, fSet = false;
            foreach (var (letter, v) in Words(line, n))
                switch (letter)
                {
                    case 'G':
                        if (v is 0 or 1) rapid = v == 0;
                        else if (v == 20) unit = 25.4; else if (v == 21) unit = 1;
                        else if (v == 90) abs = true; else if (v == 91) abs = false;
                        else if (v == 93) inverse = true; else if (v == 94) inverse = false;
                        else if (v is 2 or 3 or 28 or 92) throw new FormatException($"Line {n}: G{v} is not supported by the checker.");
                        break;
                    case 'M': if (v is 3 or 4) on = true; else if (v is 5 or 2 or 30) on = false; break;
                    case 'F': f = v; fSet = true; break;
                    case 'S': s = v; break;
                    default:
                        int i = letter == 'Z' && !axes.Contains('Z') ? 4 : axes.IndexOf(letter);
                        if (i >= 0) { next[i] = (abs ? 0 : next[i]) + v * unit; moved = true; }
                        break;
                }
            if (!moved) continue;
            double dx = next[0] - pos[0], dy = next[1] - pos[1], du = next[2] - pos[2], dv = next[3] - pos[3], dz = next[4] - pos[4];
            double len = mode == FeedMode.XyDistance && dx * dx + dy * dy + dz * dz > 1e-12 ? Math.Sqrt(dx * dx + dy * dy + dz * dz) : Math.Sqrt(dx * dx + dy * dy + du * du + dv * dv + dz * dz);
            if (!rapid && inverse && !fSet) throw new FormatException($"Line {n}: G93 needs an F word on every G1 line.");
            if (!rapid && f <= 0) throw new FormatException($"Line {n}: cutting move without a feed rate.");
            double sec = rapid ? len / 50 : inverse ? 60 / f : len / (f * unit) * 60;
            r.Add(new(n, rapid, new(pos[0], pos[1]), new(next[0], next[1]), new(pos[2], pos[3]), new(next[2], next[3]), pos[4], next[4], on, s, sec));
            pos = next;
        }
        return r;
    }

    static IEnumerable<(char, double)> Words(string line, int n)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (!char.IsAsciiLetterUpper(line[i])) continue;
            int j = i + 1;
            while (j < line.Length && (char.IsAsciiDigit(line[j]) || line[j] is '.' or '-' or '+')) j++;
            if (!double.TryParse(line.AsSpan(i + 1, j - i - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) throw new FormatException($"Line {n}: cannot read \"{line.Trim()}\".");
            yield return (line[i], v);
            i = j - 1;
        }
    }

    /// <summary>Comment text that no controller can mistake for code.</summary>
    public static string Safe(string s) => new(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' ? c : ' ').ToArray());

    internal static void Custom(StringBuilder b, string lines) { foreach (var l in lines.Split('\n')) if (l.Trim() is { Length: > 0 } t) b.Append(t).Append('\n'); }
}

/// <summary>Errors stop an export. Warnings and notes do not.</summary>
public sealed record Check(List<string> Errors, List<string> Warnings, List<string> Notes)
{
    public static Check New() => new([], [], []);
    public bool Ok => Errors.Count == 0;
}
