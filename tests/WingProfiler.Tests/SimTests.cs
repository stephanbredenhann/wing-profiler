using WingProfiler.Core;

namespace WingProfiler.Tests;

public class SimTests
{
    static Project Plain(double span, double chord, double sweep = 0, bool tail = false)
    {
        var p = Project.New(); var foil = p.Use(Airfoil.Naca("0012")!); double half = span / 2;
        p.Sections = [new() { Y = 0, Chord = chord, Airfoil = foil }, new() { Y = half, Chord = chord, LeX = half * Math.Tan(sweep * Math.PI / 180), Airfoil = foil }];
        p.Structure.Sheets.Clear(); if (!tail) p.Model.TailSpan = 0; return p;
    }

    [Theory] // Bertin and Smith's worked example (45 degrees of sweep, 1 x 4 panels), then finer grids worked out by a separate program.
    [InlineData(1000, 45, 1, 4, 3.44)] [InlineData(1000, 45, 6, 18, 3.24)] [InlineData(1600, 0, 6, 18, 4.65)] [InlineData(800, 0, 6, 18, 3.683)]
    public void Lattice_lift_slope_matches_the_textbook(double span, double sweep, int nx, int ny, double slope)
    {
        var l = new Lattice(Plain(span, 200, sweep), nx, ny); Assert.InRange(l.Alpha.Lift / slope, 0.99, 1.01); Assert.InRange(l.Zero.Lift, -0.03, 0.03);
        if (sweep == 0) Assert.InRange(l.Neutral / 0.2, 0.21, 0.26); else Assert.InRange(l.Neutral / 0.2, 1.4, 1.65); // the quarter point of the mean chord is 1.5 chords back
    }

    [Fact]
    public void Tail_moves_the_neutral_point_back_as_the_hand_formula_says()
    {
        var p = Plain(1500, 200, tail: true); var with = new Lattice(p); p.Model.TailSpan = 0; var without = new Lattice(p);
        // Tail volume x slope ratio x (1 - downwash slope), with the usual 2a / (pi AR) for the downwash far behind.
        double a = without.Alpha.Lift, tailAr = 450 / 110.0, at = 2 * Math.PI * tailAr / (2 + Math.Sqrt(tailAr * tailAr + 4)), arm = (650 + 27.5 - without.Neutral * 1000) / 200, share = 450 * 110 / 3e5, down = 2 * a / (Math.PI * 7.5);
        double tail = at / a * share * (1 - down), expect = arm * tail / (1 + tail);
        Assert.InRange((with.Neutral - without.Neutral) / 0.2 / expect, 0.85, 1.15);
    }

    [Fact]
    public void Spar_stress_and_deflection_match_a_hand_calculation()
    {
        var p = Plain(2000, 200); p.Structure.Spars = [new() { Kind = SparKind.Tube, Width = 10, Wall = 1, Root = 30, Tip = 30, Material = Material.Carbon }]; p.Flight.MassG = 1000; p.Model.DesignG = 5;
        var sim = new Sim(p); var s = sim.Strength(); double inertia = Math.PI / 64 * (1e4 - 4096), half = 5 * 9.80665 / 2;
        Assert.InRange(s.Shear[0], half * 0.999, half * 1.001); Assert.InRange(s.Moment[0], half * 0.42, half * 0.5); // between an elliptical and an even spread of lift
        Assert.Equal(s.Moment[0] * 1000 * 5 / inertia / 600, s.Use[0], 1e-6); Assert.Equal(0, s.WorstAt, 1e-9);
        double even = half * 1e9 / (8 * 120000 * inertia); Assert.InRange(s.Bend[^1], even * 0.7, even); // an evenly loaded cantilever: W L^3 / 8EI
        Assert.InRange(sim.GustG(8, 1), 1.2, 3); Assert.True(sim.GustG(12, 5) <= 169 / (sim.StallSpeed * sim.StallSpeed) + 1e-9); // the wing stalls first
        p.Structure.Spars[0].To = 50; Assert.True(double.IsInfinity(new Sim(p).Strength().Worst));
        p.Structure.Spars = [new() { Width = 5, Height = 3, Material = Material.Spruce }]; var beam = Sim.Beam(p, p.At(0)); double gap = 24 - 3; // 12 % of 200 mm deep, strips 5 x 3
        Assert.InRange(beam.EI / (10800 * 2 * (15 * gap * gap / 4 + 5 * 27 / 12.0)), 0.97, 1.03);
    }

    [Fact]
    public void Trimmed_launch_settles_at_the_trim_speed_and_glide_ratio()
    {
        var p = Project.New(); var sim = new Sim(p); var t = sim.TrimAt(12)!.Value; Assert.InRange(sim.Lattice.Margin, 0.02, 0.6);
        p.Model.LaunchHeight = 60; p.Model.LaunchSpeed = 12; p.Model.LaunchAngle = -4; sim = new(p); var path = sim.Launch(); var late = path.Where(f => f.T > path[^1].T * 0.6).ToList();
        Assert.InRange(late.Average(f => f.Speed), 11.3, 12.7); Assert.InRange(late.Average(f => f.Alpha), t.Alpha - 0.5, t.Alpha + 0.5);
        var q = sim.DragPower().MinBy(v => Math.Abs(v.X - 12)); double ratio = p.Flight.MassG / 1000 * 9.80665 * q.X / q.Y; Assert.InRange((late[^1].X - late[0].X) / (late[0].H - late[^1].H), ratio * 0.85, ratio * 1.15);
        var need = sim.DragPower(); double top = sim.TopSpeed(need, 100); int at = need.FindLastIndex(v => v.X <= top); Assert.InRange(100, need[at].Y, need[at + 1].Y); Assert.Equal(0, sim.TopSpeed(need, 1));
        p.Flight.CgPercent = 100; sim = new(p); Assert.True(sim.Lattice.Margin < 0); Assert.All(sim.Launch(), f => Assert.True(double.IsFinite(f.Speed)));
    }

    [Fact]
    public void Ailerons_roll_the_model_and_a_flying_wing_trims_only_when_stable()
    {
        var p = Project.New(); Assert.Equal(0, new Lattice(p).RollPerSpeed); p.Structure.Surfaces.Add(new()); double r = new Lattice(p).RollPerSpeed * p.Stats().Span / 2000; Assert.InRange(r, 0.04, 0.2); // pb/2V: 0.07 to 0.09 is brisk
        p.Model.AileronThrow = 7.5; Assert.InRange(new Lattice(p).RollPerSpeed * p.Stats().Span / 2000 / r, 0.4, 0.65);
        var w = Plain(1200, 200, 25); w.Sections[1].Twist = -4; w.Flight.CgPercent = 15; var sim = new Sim(w); Assert.NotNull(sim.TrimAt(12)); w.Flight.CgPercent = 60; Assert.Null(new Sim(w).TrimAt(12)); Assert.Empty(new Sim(w).Launch());
    }

    [Fact] // a sheet that ends on the middle of the spar used to be counted or not by rounding, so slot depths jumped from rib to rib
    public void Spar_slots_are_equally_deep_when_the_sheet_ends_on_the_spar()
    {
        var p = Project.New(); p.Structure.Tabs = false; Assert.Equal(p.Structure.Sheets[0].End, p.Structure.Spars[0].Root); Assert.All(p.Sections[..2], s => Assert.Equal(200, s.Chord));
        double Floor(RibResult r) => r.Parts[0].Outer.Where(v => Math.Abs(v.X - 60) < 3 && v.Y > 0).Min(v => v.Y); var ribs = PartMaker.Build(p).Ribs.Where(r => r.Station.Y <= 400).ToList();
        double top = Airfoil.Side(ribs[0].Outline, 60, true); Assert.All(ribs, r => Assert.InRange(top - Floor(r), 1.5 + 3, 1.5 + 3 + 0.1));
        var use = new Sim(p).Strength().Use; Assert.InRange(use[0] / use[1], 1, 1.06);
    }

    [Fact]
    public void Half_ribs_get_lightening_holes_clear_of_their_edges()
    {
        var p = Project.New(); p.Structure.HalfRibs = true; p.Structure.HalfRibEnd = 40;
        foreach (var kind in new[] { HoleKind.Shaped, HoleKind.Round, HoleKind.Truss })
        {
            p.Structure.Holes = kind; var half = PartMaker.Build(p).Parts.Where(q => q.Name.StartsWith('H')).ToList(); Assert.NotEmpty(half);
            Assert.True(half.Count(q => q.Holes.Count > 0) > half.Count / 2, $"{kind}: few half ribs have holes");
            foreach (var q in half) foreach (var v in q.Holes.SelectMany(h => h)) Assert.True(Geo.Distance(v, q.Outer, true) > p.Structure.HoleMargin - 0.1);
        }
        p.Structure.Holes = HoleKind.None; Assert.All(PartMaker.Build(p).Parts, q => Assert.Empty(q.Holes));
    }
}
