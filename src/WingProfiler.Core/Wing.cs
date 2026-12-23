using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WingProfiler.Core;

/// <summary>A cross-section of the half wing. Panel settings apply from this section to the next one outboard.</summary>
public sealed class Section
{
    /// <summary>Distance from the root along the wing, mm.</summary>
    public double Y { get; set; }
    public double Chord { get; set; } = 200;
    /// <summary>Leading edge behind the root leading edge, mm.</summary>
    public double LeX { get; set; }
    /// <summary>Degrees, positive nose up. Washout at the tip is negative.</summary>
    public double Twist { get; set; }
    public string Airfoil { get; set; } = "";
    /// <summary>Degrees, for the panel outboard of this section.</summary>
    public double Dihedral { get; set; }
    /// <summary>Rib bays in the panel outboard of this section.</summary>
    public int Bays { get; set; } = 6;
    /// <summary>Optional rib positions in mm from this section, for example "0 30 90". Overrides Bays.</summary>
    public string RibPositions { get; set; } = "";
}

public enum SparKind { TopStrip, BottomStrip, TopAndBottom, Tube, BoxHole, SlottedWeb, FullHeight }

public sealed class Spar
{
    public SparKind Kind { get; set; } = SparKind.TopAndBottom;
    /// <summary>Along the chord, mm. The diameter for a tube.</summary>
    public double Width { get; set; } = 5;
    public double Height { get; set; } = 3;
    /// <summary>Centre, percent of chord, at the inboard and outboard ends.</summary>
    public double Root { get; set; } = 30;
    public double Tip { get; set; } = 30;
    /// <summary>Extent along the half span, percent.</summary>
    public double From { get; set; }
    public double To { get; set; } = 100;
    /// <summary>One straight stick between its ends. Off = follows the chord percentage at every rib.</summary>
    public bool Straight { get; set; } = true;
    /// <summary>For tubes and box holes: height above the mean line, mm.</summary>
    public double Offset { get; set; }
    /// <summary>For the strength check only.</summary>
    public Material Material { get; set; } = Material.Spruce;
    /// <summary>Wall of a tube, mm. A solid rod is half the diameter.</summary>
    public double Wall { get; set; } = 1;
    /// <summary>For top and bottom strips: thickness of the webs glued between them in every bay, mm. 0 = none.</summary>
    public double ShearWeb { get; set; }
}

public enum Material { Balsa, Basswood, Spruce, Plywood, Glass, Carbon, Aluminium }

public enum SheetSide { Top, Bottom, Both }

public sealed class Sheet
{
    public SheetSide Side { get; set; } = SheetSide.Both;
    public double Thickness { get; set; } = 1.5;
    /// <summary>Percent of chord.</summary>
    public double Start { get; set; }
    public double End { get; set; } = 30;
    public double From { get; set; }
    public double To { get; set; } = 100;
}

public enum LeKind { None, Strip, Dowel }
public enum HoleKind { None, Shaped, Round, Truss }

public sealed class Surface
{
    public string Name { get; set; } = "Aileron";
    public double From { get; set; } = 55;
    public double To { get; set; } = 95;
    /// <summary>Hinge line, percent of chord.</summary>
    public double HingeRoot { get; set; } = 75;
    public double HingeTip { get; set; } = 75;
    public double Gap { get; set; } = 1;
    /// <summary>Extra clearance angle on the moving part so it can go down, degrees.</summary>
    public double Bevel { get; set; } = 20;
}

/// <summary>Ribs that differ from the rest, such as plywood at the root.</summary>
public sealed class RibRule
{
    /// <summary>Names, for example "R1 R2 H3" or "R1-R3".</summary>
    public string Ribs { get; set; } = "R1";
    public double Thickness { get; set; } = 3;
    public string Material { get; set; } = "plywood";
    /// <summary>kg/m3, for the weight.</summary>
    public double Density { get; set; } = 450;
    public bool Holes { get; set; }
    public int Copies { get; set; } = 2;

    static (char Kind, int No)? Name(string s) => s.Length > 0 && (char.IsDigit(s[0]) ? 'R' + s : s) is var t && t[0] is 'R' or 'H' && int.TryParse(t[1..], out int n) && n is > 0 and < 10000 ? (t[0], n) : null;
    /// <summary>Every rib named, or null when the text makes no sense.</summary>
    public HashSet<string>? Names()
    {
        var r = new HashSet<string>();
        foreach (var part in (Ribs ?? "").ToUpperInvariant().Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var e = part.Split('-'); if (e.Length > 2 || Name(e[0]) is not { } a) return null;
            var b = e.Length == 2 ? Name(char.IsDigit(e[1].FirstOrDefault()) ? a.Kind + e[1] : e[1]) : a; if (b is not { } z || z.Kind != a.Kind || z.No < a.No) return null;
            for (int i = a.No; i <= z.No; i++) r.Add($"{a.Kind}{i}");
        }
        return r;
    }
}

public sealed class Structure
{
    public double RibThickness { get; set; } = 2;
    /// <summary>Added to every slot and hole, mm. Laser kerf is handled separately by the toolpath.</summary>
    public double Clearance { get; set; } = 0.1;
    public LeKind LeadingEdge { get; set; } = LeKind.Strip;
    public double LeadingEdgeSize { get; set; } = 5;
    /// <summary>Solid trailing-edge stock, mm. Ribs stop where it starts. 0 = none.</summary>
    public double TrailingEdgeRoot { get; set; } = 15;
    public double TrailingEdgeTip { get; set; } = 15;
    public List<Spar> Spars { get; set; } = [new()];
    public List<Sheet> Sheets { get; set; } = [];
    public List<Surface> Surfaces { get; set; } = [];
    public List<RibRule> Special { get; set; } = [];
    public HoleKind Holes { get; set; } = HoleKind.Shaped;
    public double HoleMargin { get; set; } = 5;
    public double HoleMaxLength { get; set; } = 45;
    public bool Tabs { get; set; } = true;
    public bool TabsOnTop { get; set; }
    public double TabFront { get; set; } = 15;
    public double TabRear { get; set; } = 80;
    public double TabWidth { get; set; } = 8;
    public double TabClearance { get; set; } = 5;
    public bool HalfRibs { get; set; }
    public double HalfRibEnd { get; set; } = 30;
    public bool Gauges { get; set; }
    /// <summary>kg/m3. 160 is medium balsa.</summary>
    public double Density { get; set; } = 160;
    internal Structure Copy() => (Structure)MemberwiseClone();
}

public sealed class Flight
{
    public double MassG { get; set; } = 900;
    public double Speed { get; set; } = 12;
    public double Altitude { get; set; }
    public double NCrit { get; set; } = 9;
    /// <summary>Drag of everything that is not the wing, as a coefficient on wing area.</summary>
    public double RestCD { get; set; } = 0.012;
    /// <summary>Centre of gravity, percent of mean aerodynamic chord.</summary>
    public double CgPercent { get; set; } = 28;

    // International standard atmosphere, troposphere.
    double T => 288.15 - 0.0065 * Altitude;
    [JsonIgnore] public double Density => 1.225 * Math.Pow(T / 288.15, 4.2559);
    [JsonIgnore] public double Viscosity => 1.458e-6 * Math.Pow(T, 1.5) / (T + 110.4) / Density;
    public double Re(double chordMm, double? speed = null) => (speed ?? Speed) * chordMm / 1000 / Viscosity;
}

/// <summary>The rest of the model, for the simulations. A tail span of 0 means a flying wing.</summary>
public sealed class Model
{
    public double TailSpan { get; set; } = 450;
    public double TailChord { get; set; } = 110;
    /// <summary>Tail leading edge behind the wing's root leading edge, mm.</summary>
    public double TailBack { get; set; } = 650;
    /// <summary>A tail too small to matter counts as none.</summary>
    [JsonIgnore] public bool HasTail => TailSpan >= 10 && TailChord >= 5;
    public double AileronThrow { get; set; } = 15;
    public double DesignG { get; set; } = 4;
    public double LaunchSpeed { get; set; } = 9;
    public double LaunchAngle { get; set; }
    public double LaunchHeight { get; set; } = 1.8;
    public double BatteryWh { get; set; } = 24;
    /// <summary>Electrical power at full throttle, W. 0 = no motor.</summary>
    public double MotorW { get; set; } = 200;
    /// <summary>Battery to thrust, percent.</summary>
    public double Efficiency { get; set; } = 50;
}

/// <summary>The wing at one rib or section.</summary>
public sealed record Station(double Y, double Chord, double LeX, double Twist, Airfoil Foil)
{
    /// <summary>Outline in mm: nose at x = 0, chord line on y = 0, untwisted.</summary>
    public P[] Outline(int n = 200) => Foil.Sample(n).Select(p => p * Chord).ToArray();
    /// <summary>Turns a point from the rib's own frame to the wing frame (twist about the quarter chord).</summary>
    public P ToWing(P q) => q.Rotate(-Twist, new(Chord / 4, 0));
    public P FromWing(P q) => q.Rotate(Twist, new(Chord / 4, 0));
}

public sealed record WingStats(double Span, double Area, double AspectRatio, double Mac, double MacLeX, double NeutralX, double CgX, double Loading, double CruiseCL, double ReRoot, double ReTip);

public sealed class Project
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Untitled wing";
    public List<Section> Sections { get; set; } = [];
    public Structure Structure { get; set; } = new();
    public Flight Flight { get; set; } = new();
    public Model Model { get; set; } = new();
    public SectionGoal Goal { get; set; } = new();
    public Router Router { get; set; } = new();
    public HotWire HotWire { get; set; } = new();
    /// <summary>The sections used, as .dat text, so a project opens the same on any computer.</summary>
    public Dictionary<string, string> Airfoils { get; set; } = [];

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static readonly ConcurrentDictionary<string, Airfoil> Parsed = new();

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static Project FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<Project>(json, Json) ?? throw new FormatException("The project file is empty.");
        if (p.Sections == null || p.Sections.Any(s => s?.Airfoil == null) || p.Airfoils == null || p.Structure is not { Spars: not null, Sheets: not null, Surfaces: not null, Special: not null } || p.Flight == null || p.Model == null || p.Goal == null || p.Router == null || p.HotWire is not { Axes: not null, Cuts: not null })
            throw new FormatException("The project file is damaged: a part of it is missing.");
        if (p.Version > 1) throw new FormatException("This project was saved by a newer version of Wing Profiler.");
        if (p.Sections.Count < 2) throw new FormatException("The project has fewer than two wing sections.");
        foreach (var s in p.Sections) if (!p.Airfoils.ContainsKey(s.Airfoil)) throw new FormatException($"The project does not contain the airfoil \"{s.Airfoil}\".");
        return p;
    }

    public static Project New()
    {
        var p = new Project { Name = "Trainer 1500" };
        var root = Airfoil.Naca("2412")!; var tip = Airfoil.Naca("2410")!;
        p.Use(root); p.Use(tip);
        p.Sections =
        [
            new() { Y = 0, Chord = 200, Airfoil = root.Name, Bays = 6, Dihedral = 2 },
            new() { Y = 400, Chord = 200, Airfoil = root.Name, Bays = 6, Dihedral = 5 },
            new() { Y = 750, Chord = 140, LeX = 20, Twist = -2.5, Airfoil = tip.Name },
        ];
        p.Structure.Sheets.Add(new() { Side = SheetSide.Both, Thickness = 1.5, Start = 0, End = 30 });
        return p;
    }

    /// <summary>Stores a section in the project and returns the key to refer to it by.</summary>
    public string Use(Airfoil foil)
    {
        var dat = foil.ToDat(); var key = foil.Name;
        for (int i = 2; Airfoils.TryGetValue(key, out var old) && old != dat; i++) key = $"{foil.Name} ({i})";
        Airfoils[key] = dat;
        return key;
    }

    public Airfoil Foil(string key) => Parsed.GetOrAdd(Airfoils[key], t => Airfoil.Parse(t, key, straighten: false));

    /// <summary>This wing with other structure settings. Everything else is shared, so treat it as read-only.</summary>
    internal Project With(Structure s) { var p = (Project)MemberwiseClone(); p.Structure = s; return p; }

    /// <summary>Foam cores along the half span, mm: one between every two sections, split further where the user asked.</summary>
    public List<(double From, double To)> FoamPanels()
    {
        var y = Sections.Select(s => s.Y).ToList();
        foreach (var v in HotWire.Cuts.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(s => double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1).Order())
            if (v > 0 && v < HalfSpan && y.All(q => Math.Abs(q - v) >= 10)) y.Add(v);
        y.Sort(); return y.Zip(y.Skip(1)).ToList();
    }

    [JsonIgnore] public double HalfSpan => Sections[^1].Y;

    public List<string> Problems()
    {
        var r = new List<string>();
        for (int i = 0; i < Sections.Count; i++)
        {
            if (!(Sections[i].Chord >= 5)) r.Add($"Section {i + 1}: the chord must be at least 5 mm.");
            if (i > 0 && !(Sections[i].Y > Sections[i - 1].Y + 0.5)) r.Add($"Section {i + 1} must be further out than section {i}.");
        }
        if (Sections[0].Y != 0) r.Add("The first section must be at 0 mm.");
        return r;
    }

    public int PanelAt(double y)
    {
        for (int i = Sections.Count - 2; i > 0; i--) if (y >= Sections[i].Y - 1e-9) return i;
        return 0;
    }

    public Station At(double y)
    {
        int i = PanelAt(y); var a = Sections[i]; var b = Sections[i + 1];
        double d = b.Y - a.Y, t = d > 1e-9 ? Math.Clamp((y - a.Y) / d, 0, 1) : 0;
        double L(double u, double v) => u + (v - u) * t;
        return new(y, L(a.Chord, b.Chord), L(a.LeX, b.LeX), L(a.Twist, b.Twist), Airfoil.Blend(Foil(a.Airfoil), Foil(b.Airfoil), a.Airfoil == b.Airfoil ? 0 : t));
    }

    /// <summary>Height of the reference line above the root, and its distance out from the root, allowing for dihedral.</summary>
    public P Lift(double y)
    {
        var q = new P();
        for (int i = 0; i + 1 < Sections.Count && Sections[i].Y < y; i++)
            q += new P(1, 0).Rotate(Sections[i].Dihedral) * (Math.Min(y, Sections[i + 1].Y) - Sections[i].Y);
        return q;
    }

    public List<double> RibPositions()
    {
        var r = new List<double>();
        for (int i = 0; i + 1 < Sections.Count; i++)
        {
            var a = Sections[i]; double len = Sections[i + 1].Y - a.Y;
            var own = a.RibPositions.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1).Where(v => v >= 0 && v < len - 0.5).ToList();
            if (own.Count > 0) r.AddRange(own.Append(0).Distinct().Order().Select(v => a.Y + v));
            else { int n = Math.Clamp(a.Bays, 1, 200); for (int k = 0; k < n; k++) r.Add(a.Y + len * k / n); }
        }
        r.Add(HalfSpan);
        return r;
    }

    public WingStats Stats()
    {
        double area = 0, mac = 0, xle = 0;
        for (int i = 0; i + 1 < Sections.Count; i++)
        {
            var a = Sections[i]; var b = Sections[i + 1];
            double h = (b.Y - a.Y) * Math.Cos(a.Dihedral * Math.PI / 180), c0 = a.Chord, dc = b.Chord - a.Chord, dx = b.LeX - a.LeX;
            area += h * (c0 + dc / 2);
            mac += h * (c0 * c0 + c0 * dc + dc * dc / 3);
            xle += h * (c0 * a.LeX + (c0 * dx + dc * a.LeX) / 2 + dc * dx / 3);
        }
        mac /= area; xle /= area;
        double span = 2 * Lift(HalfSpan).X, s = 2 * area; // mm, mm2
        double q = 0.5 * Flight.Density * Flight.Speed * Flight.Speed;
        return new(span, s, span * span / s, mac, xle, xle + mac / 4, xle + mac * Flight.CgPercent / 100,
            Flight.MassG / (s / 1e4), Flight.MassG / 1000 * 9.80665 / (q * s / 1e6), Flight.Re(Sections[0].Chord), Flight.Re(Sections[^1].Chord));
    }

    /// <summary>Full-size plan of the half wing as one drawing: outline, ribs, spars and hinge lines.</summary>
    public Part Plan()
    {
        var ys = RibPositions(); var st = ys.Select(At).ToList(); var marks = new List<P[]>();
        P Q(Station r, double x) => new(r.Y, -(r.LeX + x));
        P[] outer = [.. st.Select(r => Q(r, r.Chord)), .. st.AsEnumerable().Reverse().Select(r => Q(r, 0))];
        foreach (var (r, i) in st.Select((r, i) => (r, i))) { marks.Add([Q(r, 0), Q(r, r.Chord)]); marks.AddRange(Stroke.Lines($"R{i + 1}", Q(r, r.Chord) + new P(1.5, 2), 4)); }
        void Along(double from, double to, Func<Station, double> x) { var on = st.Where(r => r.Y >= HalfSpan * from / 100 - 0.01 && r.Y <= HalfSpan * to / 100 + 0.01).Select(r => Q(r, x(r))).ToArray(); if (on.Length > 1) marks.Add(on); }
        foreach (var s in Structure.Spars) foreach (double e in new[] { -0.5, 0.5 }) Along(s.From, s.To, r => PartMaker.SparX(this, s, r) + e * s.Width);
        foreach (var s in Structure.Sheets.Where(s => s.End < 100)) Along(s.From, s.To, r => s.End / 100 * r.Chord);
        foreach (var s in Structure.Surfaces) Along(s.From, s.To, r => (s.HingeRoot + (s.HingeTip - s.HingeRoot) * (s.To <= s.From ? 0 : (r.Y / HalfSpan * 100 - s.From) / (s.To - s.From))) / 100 * r.Chord);
        if (Structure.LeadingEdge != LeKind.None) Along(0, 100, _ => Structure.LeadingEdgeSize);
        if (Structure.TrailingEdgeRoot > 0) Along(0, 100, r => r.Chord - (Structure.TrailingEdgeRoot + (Structure.TrailingEdgeTip - Structure.TrailingEdgeRoot) * r.Y / HalfSpan));
        return new("Plan", outer, [], marks, 0);
    }

    /// <summary>Replaces the planform with a true elliptical one of the same span and root chord.</summary>
    public void MakeElliptical(int panels = 8, double straightAt = 0.25)
    {
        var (root, half, tipFoil) = (Sections[0], HalfSpan, Sections[^1].Airfoil);
        double twist = Sections[^1].Twist, dihedral = root.Dihedral; int bays = Math.Max(1, (RibPositions().Count - 1) / panels);
        Sections = Enumerable.Range(0, panels + 1).Select(i =>
        {
            double f = i == panels ? 0.985 : Math.Sin(Math.PI / 2 * i / panels), c = Math.Round(root.Chord * Math.Sqrt(1 - f * f), 1);
            return new Section { Y = Math.Round(i == panels ? half : half * f, 1), Chord = c, LeX = Math.Round((root.Chord - c) * straightAt, 1), Twist = Math.Round(twist * f, 2), Airfoil = i == panels ? tipFoil : root.Airfoil, Dihedral = dihedral, Bays = bays };
        }).ToList();
    }
}
