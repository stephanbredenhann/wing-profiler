using WingProfiler.Core;

namespace WingProfiler.Tests;

/// <summary>Workshop functions: special ribs, shear webs, fit test, divided foam, and results at the real flying speed.</summary>
public class ShopTests
{
    [Fact]
    public void Special_ribs_take_their_own_wood_and_slots_follow()
    {
        var p = Project.New(); p.Structure.Spars.Add(new() { Kind = SparKind.SlottedWeb, Width = 2, Root = 55, Tip = 55 }); Part Web() => PartMaker.Build(p).Parts.Single(q => q.Name == "W1"); double before = Web().Area;
        p.Structure.Special.Add(new() { Ribs = "r1-R2, 5", Thickness = 4, Copies = 3 }); var b = PartMaker.Build(p); Assert.Empty(b.Warnings.Where(w => w.Contains("Special")));
        foreach (var q in b.Parts.Where(q => q.Name[0] == 'R')) { bool own = q.Name is "R1" or "R2" or "R5"; Assert.Equal(own ? 4 : 2, q.Thickness); Assert.Equal(own ? 3 : 2, q.Quantity); Assert.Equal(own ? "plywood" : "", q.Material); if (own || q.Name == "R3") Assert.Equal(own, q.Holes.Count == 0); }
        Assert.InRange(before - Web().Area, 3 * 2 * 5, 3 * 2 * 14); // three slots, 2 mm wider, about half the rib high
        Assert.True(PartMaker.MassG(b.Parts, 160) > PartMaker.MassG(PartMaker.Build(Project.New()).Parts, 160) + 3);
        p.Structure.Special[0].Ribs = "R40"; Assert.Contains(PartMaker.Build(p).Warnings, w => w.Contains("no rib R40")); p.Structure.Special[0].Ribs = "root"; Assert.Contains(PartMaker.Build(p).Warnings, w => w.Contains("write names"));
        Assert.Equal(p.ToJson(), Project.FromJson(p.ToJson()).ToJson());
    }

    [Fact]
    public void Shear_webs_fill_every_bay_between_the_strips()
    {
        var p = Project.New(); p.Structure.Sheets.Clear(); p.Structure.Spars[0].ShearWeb = 1.5; p.Structure.Spars[0].Straight = false; var webs = PartMaker.Build(p).Parts.Where(q => q.Name[0] == 'B').ToList(); Assert.Equal(p.RibPositions().Count - 1, webs.Count);
        var b = webs[0].Bounds; Assert.Equal(400 / 6.0 - 2 - 0.1, b.H, 0.05); Assert.Equal(1.5, webs[0].Thickness); // on its side: the bay runs up the sheet
        var o = p.At(0).Outline(); Assert.Equal(Airfoil.Side(o, 60, true) - Airfoil.Side(o, 60, false) - 2 * 3 - 0.1, b.W, 0.05); Assert.True(webs[^1].Bounds.W < b.W);
        p.Structure.Spars[0].To = 50; Assert.True(PartMaker.Build(p).Parts.Count(q => q.Name[0] == 'B') < webs.Count);
    }

    [Fact]
    public void Fit_test_has_every_clearance_and_can_be_cut()
    {
        var p = Project.New(); p.Structure.Spars.Add(new() { Kind = SparKind.Tube, Width = 8, Root = 60, Tip = 60 }); var comb = PartMaker.FitTest(p); Assert.Equal(2, comb.Count); Assert.Equal(10, comb[1].Holes.Count); Assert.Equal(-0.15, PartMaker.FitSteps[0]); Assert.Equal(0.3, PartMaker.FitSteps[^1]);
        for (int i = 0; i < 10; i++) Assert.Equal(8 + PartMaker.FitSteps[i], Geo.Bounds(comb[1].Holes.OrderBy(h => h[0].X).ElementAt(i)).W, 0.02);
        var top = comb[0].Bounds.Y1; var x = comb[0].Outer.Where(q => q.Y > top - 1e-6).Select(q => q.X).Order().ToArray(); for (int i = 0; i < 10; i++) Assert.Equal(5 + PartMaker.FitSteps[i], x[2 * i + 2] - x[2 * i + 1], 1e-3);
        foreach (var kind in new[] { CutterKind.Laser, CutterKind.Router }) { p.Router.Kind = kind; if (kind == CutterKind.Router) p.Router.Tool = 1; var (placed, big) = Nest.Pack(comb, 900, 100, 3, 4); Assert.Empty(big); var j = RouterCam.Generate(p.Router, placed, 2, "fit"); Assert.True(j.Check.Ok, string.Join("|", j.Check.Errors)); }
    }

    [Fact]
    public void Foam_can_be_divided_without_changing_the_wing()
    {
        var p = Project.New(); p.HotWire.Cuts = "200 5 402 900 x"; Assert.Equal([(0.0, 200.0), (200, 400), (400, 750)], p.FoamPanels()); // too near an end, off the wing and nonsense are ignored
        for (int i = 0; i < 3; i++) foreach (bool m in new[] { false, true }) { var j = HotWireCam.Generate(p, i, m); Assert.True(j.Check.Ok, string.Join("|", j.Check.Errors)); Assert.Equal(p.FoamPanels()[i].To - p.FoamPanels()[i].From, j.PanelLength, 1e-9); var d = HotWireCam.Setup(p, j, m); Assert.Contains(d.Labels, l => l.Text == "INNER END" && l.Align == (m ? 1 : 0)); }
        Assert.Equal((2.0, 0.0), HotWireCam.Bevels(p, 0)); Assert.Equal((0.0, 1.5), HotWireCam.Bevels(p, 1)); Assert.Equal((1.5, 0.0), HotWireCam.Bevels(p, 2));
    }

    [Fact]
    public void Shape_between_the_ends_is_checked_and_cuts_are_suggested()
    {
        var p = Project.New(); p.HotWire.CutSpars = false; Assert.InRange(HotWireCam.Generate(p, 0, false).Shape!.Off, 0, 0.02); // same section at both ends: a straight wire is exact
        p.Sections[2].Twist = -12; p.Sections[2].Chord = 90; p.Sections[2].Airfoil = p.Use(Airfoil.Naca("0008")!); p.Sections[1].Airfoil = p.Use(Airfoil.Naca("4415")!);
        var j = HotWireCam.Generate(p, 1, false); double off = j.Shape!.Off; Assert.True(off > HotWireCam.ShapeLimit); Assert.Contains(j.Check.Warnings, w => w.Contains("Split the panel"));
        p.HotWire.BlockGap = 20; p.HotWire.Towers = 1000; var cuts = HotWireCam.SuggestCuts(p); Assert.NotNull(cuts); p.HotWire.Cuts = cuts; Assert.True(p.FoamPanels().Count > 2);
        for (int i = 0; i < p.FoamPanels().Count; i++) Assert.InRange(HotWireCam.Generate(p, i, false).Shape!.Off, 0, HotWireCam.ShapeLimit);
        p = Project.New(); p.Sections[1].Y = 1400; p.Sections[2].Y = 1800; Assert.False(HotWireCam.Generate(p, 0, false).Check.Ok); p.HotWire.Cuts = HotWireCam.SuggestCuts(p)!; Assert.True(HotWireCam.Generate(p, 0, false).Check.Ok); // too long for the machine
        p.HotWire.Towers = 200; Assert.Null(HotWireCam.SuggestCuts(p));
    }

    [Fact]
    public void Section_data_follow_the_flying_speed()
    {
        var p = Project.New(); var w = LiftingLine.Solve(p); var slow = w.AtCL(1.0);
        // The same lift with the model flown at a fixed speed: at CL 1 it really flies slower, so drag is higher than at the cruise Reynolds number.
        double k = LiftingLine.LevelSpeed(p, 1); var at = LiftingLine.Local(p, w, slow, 0.3); Assert.InRange(at.Speed, k - 0.05, k + 0.05); Assert.InRange(at.Re, p.Flight.Re(200, k) - 500, p.Flight.Re(200, k) + 500);
        var real = NeuralFoil.Fast.Analyze(at.Station.Foil.Kulfan, at.Alpha, at.Re); Assert.InRange(real.CL, at.CL - 0.02, at.CL + 0.02); Assert.InRange(real.CD, slow.CDp * 0.8, slow.CDp * 1.25);
        p.Flight.Speed = 30; var again = LiftingLine.Solve(p); Assert.Equal(w.Stall.CL, again.Stall.CL, 1e-9); Assert.Equal(w.AtCL(0.8).CD, again.AtCL(0.8).CD, 1e-9); // the cruise setting no longer leaks in
        p.Flight.MassG = 3600; Assert.True(LiftingLine.Solve(p).Stall.CL > w.Stall.CL + 0.01); // heavier flies faster, and stalls at a higher lift
    }
}
