using System.Globalization;
using System.Text;

namespace WingProfiler.Core;

/// <summary>The program that runs the machine. Grbl stands for FluidNC and grblHAL too.</summary>
public enum Controller { Grbl, LinuxCnc, Mach3, Marlin }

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
        bool ended = false;
        foreach (var raw in text.Split('\n'))
        {
            n++;
            var line = raw.Split(';')[0].ToUpperInvariant();
            for (int o; (o = line.IndexOf('(')) >= 0;) { int c = line.IndexOf(')', o); line = c < 0 ? line[..o] : line.Remove(o, c - o + 1); }
            var next = (double[])pos.Clone(); bool moved = false, fSet = false;
            foreach (var (letter, v) in Words(line, n))
            {
                if (ended) throw new FormatException($"Line {n}: the program has already ended here, so the machine would never run this line.");
                switch (letter)
                {
                    case 'G':
                        if (v is 0 or 1) rapid = v == 0;
                        else if (v == 20) unit = 25.4; else if (v == 21) unit = 1;
                        else if (v == 90) abs = true; else if (v == 91) abs = false;
                        else if (v == 93) inverse = true; else if (v == 94) inverse = false;
                        // Anything that moves the machine or its origin in a way this reader does not follow would make the checks worthless.
                        else if (v is not (4 or 17 or 40 or 49 or 80 or >= 54 and < 60 or 61 or 64)) throw new FormatException($"Line {n}: G{N(v)} cannot be checked. Take it out of your own G-code lines.");
                        break;
                    case 'M':
                        if (v is 3 or 4) on = true; else if (v is 5 or 2 or 30) on = false;
                        else if (v is 97 or 98 or 99) throw new FormatException($"Line {n}: M{v} calls another program, which cannot be checked.");
                        if (v is 2 or 30) ended = true;
                        break;
                    case 'F': f = v; fSet = true; break;
                    case 'S': s = v; break;
                    default:
                        int i = letter == 'Z' && !axes.Contains('Z') ? 4 : axes.IndexOf(letter);
                        if (i >= 0) { next[i] = (abs ? 0 : next[i]) + v * unit; moved = true; }
                        break;
                }
            }
            if (!moved) continue;
            double dx = next[0] - pos[0], dy = next[1] - pos[1], du = next[2] - pos[2], dv = next[3] - pos[3], dz = next[4] - pos[4];
            double len = FeedLength(axes, dx, dy, du, dv, dz, mode);
            if (!rapid && inverse && !fSet) throw new FormatException($"Line {n}: G93 needs an F word on every G1 line.");
            if (!rapid && f <= 0) throw new FormatException($"Line {n}: cutting move without a feed rate.");
            double sec = rapid ? len / 50 : inverse ? 60 / f : len / (f * unit) * 60;
            r.Add(new(n, rapid, new(pos[0], pos[1]), new(next[0], next[1]), new(pos[2], pos[3]), new(next[2], next[3]), pos[4], next[4], on, s, sec));
            pos = next;
        }
        return r;
    }

    /// <summary>The distance F applies to in a combined move.</summary>
    public static double FeedLength(string axes, double dx, double dy, double du, double dv, double dz, FeedMode mode)
    {
        double[] d = [dx, dy, du, dv];
        double Of(string group) => Math.Sqrt(dz * dz + axes.Zip(d).Where(q => group.Contains(q.First)).Sum(q => q.Second * q.Second));
        // LinuxCNC and Mach3 take X, Y, Z if any of them moves, whichever tower they drive; then U, V, W.
        if (mode == FeedMode.XyDistance) foreach (var g in new[] { "XYZ", "UVW" }) if (Of(g) > 1e-6) return Of(g);
        return Math.Sqrt(dx * dx + dy * dy + du * du + dv * dv + dz * dz);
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

    /// <summary>The user's own lines, with a space for anything that is not plain ASCII.</summary>
    internal static void Custom(StringBuilder b, string lines) { foreach (var l in lines.Split('\n')) if (l.Trim() is { Length: > 0 } t) b.Append([.. t.Select(c => c is >= ' ' and <= '~' ? c : ' ')]).Append('\n'); }

    public static string Extension(Controller c) => c switch { Controller.LinuxCnc => "ngc", Controller.Mach3 => "tap", Controller.Marlin => "gcode", _ => "nc" };

    /// <summary>Marlin reads brackets as a command unless it was built to skip them.</summary>
    internal static string Comment(Controller c, string s) => c == Controller.Marlin ? "; " + s : $"({s})";

    internal static void Start(StringBuilder b, Controller c)
    {
        b.Append("G21\nG90\n"); if (c != Controller.Marlin) b.Append("G94\n");
        if (c == Controller.LinuxCnc) b.Append("G64 P0.05\n"); // without a limit it may round corners by any amount
    }

    /// <summary>A pause. Marlin counts P in milliseconds, the others in seconds.</summary>
    internal static void Dwell(StringBuilder b, Controller c, double seconds, Check chk)
    {
        b.Append($"G4 P{N(c == Controller.Marlin ? seconds * 1000 : seconds)}\n");
        if (c == Controller.Mach3 && seconds > 0) chk.Warnings.Add($"The file waits {N(seconds)} s for the tool to get ready. Set the G04 dwell in Mach3's general settings to seconds, not milliseconds, or it hardly waits at all.");
    }

    /// <summary>Marlin has no command for the end of a program.</summary>
    internal static void End(StringBuilder b, Controller c) { if (c != Controller.Marlin) b.Append("M2\n"); }
}

/// <summary>Errors stop an export. Warnings and notes do not.</summary>
public sealed record Check(List<string> Errors, List<string> Warnings, List<string> Notes)
{
    public static Check New() => new([], [], []);
    public bool Ok => Errors.Count == 0;
}
