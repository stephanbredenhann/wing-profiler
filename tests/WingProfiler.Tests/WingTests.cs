using WingProfiler.Core;

public class WingTests
{
    [Fact]
    public void Half_typed_and_damaged_projects_do_not_crash()
    {
        var p = Project.New(); p.Sections[2].Y = p.Sections[1].Y; Assert.NotEmpty(p.Problems()); Assert.True(double.IsFinite(p.At(p.HalfSpan).Chord));
        foreach (var json in new[] { "{\"Sections\":null}", "{\"Sections\":[{\"Airfoil\":null},{}]}", "{\"Airfoils\":null}", "{}" }) Assert.Throws<FormatException>(() => Project.FromJson(json));
    }

    [Fact] // the outline used to be turned back level once a flap tilted it by more than 3 degrees
    public void Large_flap_keeps_its_angle_and_survives_saving()
    {
        var a = Airfoil.Naca("2412")!; double Cl(double flap) => NeuralFoil.Accurate.Analyze(a.WithFlap(0.75, flap).Kulfan, 0, 3e5).CL; Assert.InRange(Cl(12) - Cl(11), 0, 0.12);
        var p = Project.New(); var f = a.WithFlap(0.75, 20).Rename("flapped"); var back = p.Foil(p.Use(f)); Assert.All(f.Points.Zip(back.Points), q => Assert.True((q.First - q.Second).Length < 1e-5));
    }

    [Fact]
    public void Planform_numbers_match_hand_calculation()
    {
        var p = Project.New();
        foreach (var s in p.Sections) s.Dihedral = 0;
        var w = p.Stats();
        Assert.Equal(1500, w.Span, 1e-6); Assert.Equal(2 * (400 * 200 + 350 * 170), w.Area, 1e-6);
        // MAC of the two panels by the textbook formula
        double t = 0.7, m2 = 2.0 / 3 * 200 * (1 + t + t * t) / (1 + t);
        Assert.Equal((200 * 80000 + m2 * 59500) / 139500, w.Mac, 1e-6);
        Assert.Equal(12 * 0.2 / 1.46e-5, w.ReRoot, 2000.0);
    }

    [Fact]
    public void Project_survives_saving()
    {
        var p = Project.New(); p.Structure.Spars.Add(new() { Kind = SparKind.Tube, Width = 8 }); p.HotWire.Axes = "XYZA";
        var q = Project.FromJson(p.ToJson());
        Assert.Equal(p.ToJson(), q.ToJson());
        Assert.Throws<FormatException>(() => Project.FromJson(p.ToJson().Replace("\"Version\": 1", "\"Version\": 9")));
        Assert.ThrowsAny<Exception>(() => Project.FromJson("{}"));
    }

    [Fact]
    public void Same_name_different_shape_gets_its_own_key()
    {
        var p = Project.New(); var a = Airfoil.Naca("2412")!;
        Assert.Equal("NACA 2412", p.Use(a));
        Assert.Equal("NACA 2412 (2)", p.Use(a.Reshape(thickness: 0.1)));
        Assert.Equal("NACA 2412 (2)", p.Use(a.Reshape(thickness: 0.1)));
    }

    [Fact]
    public void Rib_positions_follow_bays_or_the_list()
    {
        var p = Project.New(); Assert.Equal(13, p.RibPositions().Count);
        p.Sections[0].RibPositions = "0 20, 100;900 x";
        Assert.Equal([0, 20, 100, 400], p.RibPositions().Take(4));
    }

    [Fact]
    public void Elliptical_wing_is_close_to_ideal_and_a_plank_is_not()
    {
        var p = Project.New(); p.Sections.RemoveAt(1); p.Sections[0].Dihedral = 0; p.Sections[1].Twist = 0; p.Sections[1].Airfoil = p.Sections[0].Airfoil;
        p.Sections[1].Chord = 200; p.Sections[1].LeX = 0;
        double plank = LiftingLine.Solve(p).Efficiency(p.Stats().AspectRatio);
        p.MakeElliptical();
        double ell = LiftingLine.Solve(p).Efficiency(p.Stats().AspectRatio);
        Assert.InRange(ell, 0.96, 1.03); Assert.InRange(plank, 0.80, ell - 0.01);
    }

    [Fact]
    public void Washout_moves_the_stall_inboard()
    {
        var p = Project.New(); p.Sections[2].Chord = 80; p.Sections[2].Twist = 3; double washin = LiftingLine.Solve(p).StallAt;
        p.Sections[2].Twist = -5; double washout = LiftingLine.Solve(p).StallAt;
        Assert.True(washout < washin, $"{washout} {washin}"); Assert.True(washin > 0.6);
    }
}

public class PartTests
{
    static Project Plain(double chord = 200)
    {
        var p = Project.New(); var s = p.Structure;
        foreach (var c in p.Sections) { c.Chord = chord; c.LeX = 0; c.Twist = 0; c.Airfoil = p.Sections[0].Airfoil; }
        (s.Spars, s.Sheets, s.Holes, s.Tabs, s.LeadingEdge, s.TrailingEdgeRoot, s.TrailingEdgeTip) = ([], [], HoleKind.None, false, LeKind.None, 0, 0);
        return p;
    }

    /// <summary>Wing Helper users report 0.07 to 0.5 mm dents near the nose with sheeting, worst at 600 mm chord.</summary>
    [Theory] [InlineData(200, 1.5)] [InlineData(600, 2)] [InlineData(600, 3)]
    public void Sheeting_leaves_a_smooth_edge_at_the_right_depth(double chord, double t)
    {
        var p = Plain(chord); p.Structure.Sheets.Add(new() { Thickness = t, Start = 0, End = 40 });
        var (parts, ribs, warn) = PartMaker.Build(p); Assert.Empty(warn);
        var skin = ribs[0].Outline; var edge = parts[0].Outer; int seen = 0;
        for (int i = 0; i < edge.Length; i++)
        {
            P a = edge[(i + edge.Length - 1) % edge.Length], q = edge[i], b = edge[(i + 1) % edge.Length];
            if (q.X > 0.39 * chord) continue;
            seen++;
            Assert.Equal(t, Geo.Distance(q, skin, true), 0.012);
            Assert.Equal(t, Geo.Distance(P.Lerp(q, b, 0.5), skin, true), 0.02);
            if (q.X > 0.08 * chord) Assert.True((q - a).Unit.Dot((b - q).Unit) > Math.Cos(0.06), $"kink at {q}");
        }
        Assert.True(seen > 30);
    }

    [Fact]
    public void Spar_slot_has_the_right_size_and_place()
    {
        var p = Plain(); p.Structure.Clearance = 0.2; p.Structure.Spars.Add(new() { Kind = SparKind.TopStrip, Width = 6, Height = 4, Root = 30, Tip = 30 });
        var rib = PartMaker.Build(p).Parts[0]; var full = Geo.Area(PartMaker.Build(Plain()).Parts[0].Outer);
        Assert.Equal(6.2 * 4.1, full - rib.Area, 0.3);
        double top = p.At(0).Foil.At(0.3).Upper * 200;
        Assert.False(Geo.Contains(rib.Outer, new(60, top - 3.9))); Assert.True(Geo.Contains(rib.Outer, new(60, top - 4.3)));
        Assert.True(Geo.Contains(rib.Outer, new(56.8, top - 1))); Assert.False(Geo.Contains(rib.Outer, new(57.0, top - 1)));
    }

    [Fact]
    public void A_straight_spar_stays_straight_through_a_cranked_swept_wing()
    {
        var p = Plain(); p.Sections[1].LeX = 10; p.Sections[2].LeX = 90; p.Sections[2].Chord = 120;
        var s = new Spar { Root = 40, Tip = 20 };
        var pts = p.RibPositions().Select(y => new P(y, p.At(y).LeX + PartMaker.SparX(p, s, p.At(y)))).ToList();
        Assert.All(pts, q => Assert.True(Geo.DistanceToSegment(q, pts[0], pts[^1]) < 1e-9));
    }

    [Fact]
    public void Swept_spars_get_wider_slots()
    {
        double Slot(double sweep)
        {
            var p = Plain(); p.Structure.RibThickness = 3; p.Structure.Clearance = 0; p.Sections[1].LeX = sweep * 400 / 750; p.Sections[2].LeX = sweep;
            p.Structure.Spars.Add(new() { Kind = SparKind.TopStrip, Width = 6, Height = 4 });
            return (Geo.Area(PartMaker.Build(Plain()).Parts[0].Outer) - PartMaker.Build(p).Parts[0].Area) / 4;
        }
        Assert.Equal(6, Slot(0), 0.1); Assert.Equal(6 * Math.Sqrt(2) + 3, Slot(750), 0.15); // 45 degrees
    }

    [Fact]
    public void Tabs_of_a_twisted_wing_end_on_one_flat_board()
    {
        var p = Plain(); p.Structure.Tabs = true; p.Sections[2].Twist = -4; p.Sections[2].Chord = 150;
        var (_, ribs, _) = PartMaker.Build(p);
        var feet = ribs.Select(r => r.Parts[0].Outer.Select(r.Station.ToWing).Min(q => q.Y)).ToList();
        Assert.True(feet.Max() - feet.Min() < 0.01, string.Join(" ", feet));
    }

    [Theory] [InlineData(HoleKind.Shaped)] [InlineData(HoleKind.Round)] [InlineData(HoleKind.Truss)]
    public void Lightening_holes_keep_their_margin(HoleKind kind)
    {
        var p = Project.New(); p.Structure.Holes = kind; p.Structure.HoleMargin = 4;
        var (parts, _, _) = PartMaker.Build(p); var rib = parts[0];
        Assert.True(rib.Holes.Count >= 2);
        foreach (var h in rib.Holes) foreach (var q in h) Assert.True(Geo.Distance(q, rib.Outer, true) > 3.95);
    }

    [Fact]
    public void Aileron_splits_the_rib_and_web_slots_match_the_ribs()
    {
        var p = Project.New(); p.Structure.Surfaces.Add(new()); p.Structure.Spars = [new() { Kind = SparKind.SlottedWeb, Width = 2, Root = 35, Tip = 35 }];
        var (parts, ribs, warn) = PartMaker.Build(p); Assert.Empty(warn);
        Assert.Single(ribs[0].Parts); Assert.Equal(2, ribs[9].Parts.Count);
        var web = parts.Single(q => q.Name == "W1"); var len = p.Lift(750);
        Assert.Equal(len.Length, web.Bounds.W, 25.0);
        Assert.Equal(11, web.Outer.Zip(web.Outer.Skip(1)).Count(z => Math.Abs((z.Second - z.First).Length - 2.1) < 0.01)); // one slot floor per rib; the two end ribs only notch the corners
    }

    [Fact]
    public void Every_option_at_once_gives_valid_parts()
    {
        foreach (var le in Enum.GetValues<LeKind>()) foreach (var hole in Enum.GetValues<HoleKind>()) foreach (var kind in Enum.GetValues<SparKind>())
        {
            var p = Project.New(); var s = p.Structure; (s.LeadingEdge, s.Holes, s.HalfRibs, s.Gauges, s.TabsOnTop) = (le, hole, true, true, hole == HoleKind.Round);
            s.Spars = [new() { Kind = kind, Width = 5, Height = 3 }, new() { Kind = SparKind.Tube, Width = 6, Root = 60, Tip = 60 }]; s.Surfaces.Add(new());
            foreach (var q in PartMaker.Build(p).Parts)
            {
                Assert.True(Geo.Area(q.Outer) > 0); Assert.All(q.Holes, h => Assert.True(Geo.Area(h) < 0));
                Assert.All(q.Rings.SelectMany(r => r), v => Assert.True(double.IsFinite(v.X + v.Y)));
                Assert.Equal(q.Area, Geo.Area(Geo.Union([q.Outer, .. q.Holes], [])), 0.05); // no self-crossings
            }
        }
    }
}

public class CamTests
{
    static (List<Placed> Sheet, Project P) Sheet(CutterKind kind, double tool)
    {
        var p = Project.New(); p.Router.Kind = kind; p.Router.Tool = tool; p.Router.Gap = Math.Max(3, tool * 2);
        var (placed, big) = Nest.Pack(PartMaker.Build(p).Parts, 900, 100, p.Router.Gap, 4); Assert.Empty(big);
        return (placed.Where(q => q.Sheet == 0).ToList(), p);
    }

    [Fact]
    public void Nested_parts_keep_their_distance_and_stay_on_the_sheet()
    {
        var parts = PartMaker.Build(Project.New()).Parts; var (placed, _) = Nest.Pack(parts, 900, 100, 3, 4);
        Assert.Equal(parts.Sum(q => q.Quantity), placed.Count);
        foreach (var s in placed.GroupBy(q => q.Sheet))
        {
            var rings = s.Select(q => q.Map(q.Part.Outer)).ToList();
            foreach (var r in rings) { var b = Geo.Bounds(r); Assert.True(b.X0 >= 4 && b.Y0 >= 4 && b.X1 <= 896 && b.Y1 <= 96); }
            for (int i = 0; i < rings.Count; i++) for (int j = 0; j < i; j++) Assert.Empty(Geo.Intersect(Geo.Offset([rings[i]], 1.49), Geo.Offset([rings[j]], 1.49)));
        }
        Assert.Equal(["big"], Nest.Pack([new("big", Geo.Rect(0, 0, 2000, 5), [], [], 2)], 900, 100, 3, 4).TooBig);
    }

    [Theory] [InlineData(CutterKind.Laser, 0.15)] [InlineData(CutterKind.Router, 1)] [InlineData(CutterKind.Router, 2)]
    public void Flat_job_passes_its_own_replay(CutterKind kind, double tool)
    {
        var (sheet, p) = Sheet(kind, tool); var j = RouterCam.Generate(p.Router, sheet, 2, "test (sheet)");
        Assert.True(j.Check.Ok, string.Join("\n", j.Check.Errors)); Assert.True(j.Minutes > 0.5);
        if (kind == CutterKind.Router)
        {
            Assert.Equal(-2.2, j.Moves.Min(q => q.Z1), 1e-6);
            Assert.Contains(j.Moves, q => Math.Abs(q.Z1 + 1.4) < 1e-6); // over a holding tab
        }
    }

    [Fact]
    public void Compensation_puts_the_tool_one_radius_outside_and_inside()
    {
        var part = new Part("A", Geo.Rect(0, 0, 40, 30), [Geo.Rect(10, 10, 20, 20).Reverse().ToArray()], [], 2);
        var m = new Router { Kind = CutterKind.Router, Tool = 3, Dogbones = false, HoldTabs = 0, Gap = 0.001 };
        var j = RouterCam.Generate(m, [new(part, 0, new(10, 10), false)], 2, "t"); Assert.True(j.Check.Ok);
        var low = j.Moves.Where(q => q.Z1 < -2 && q.Z0 < -2).ToList(); var b = Geo.Bounds(low.Select(q => q.A1));
        Assert.Equal(8.5, b.X0, 0.01); Assert.Equal(51.5, b.X1, 0.01);
        var inner = Geo.Bounds(low.TakeWhile(q => q.A1.X > 20 && q.A1.X < 30).Select(q => q.A1)); // the hole comes first
        Assert.Equal(21.5, inner.X0, 0.01); Assert.Equal(28.5, inner.X1, 0.01);
    }

    [Fact]
    public void A_slot_narrower_than_the_tool_is_refused()
    {
        var (sheet, p) = Sheet(CutterKind.Router, 6);
        Assert.Contains(RouterCam.Generate(p.Router, sheet, 2, "t").Check.Errors, e => e.Contains("narrower"));
    }

    [Fact]
    public void Swept_web_is_as_long_as_the_spar_it_replaces()
    {
        var p = Project.New(); p.Sections = [new() { Chord = 200, Airfoil = p.Sections[0].Airfoil, Bays = 4 }, new() { Y = 400, Chord = 200, LeX = 300, Airfoil = p.Sections[0].Airfoil }]; p.Structure.Spars = [new() { Kind = SparKind.SlottedWeb, Width = 3, Root = 30, Tip = 30 }];
        var web = PartMaker.Build(p).Parts.Single(q => q.Name.StartsWith('W')); Assert.Equal(500, web.Bounds.W, 1);
    }

    [Fact]
    public void Hand_guides_are_larger_than_the_core()
    {
        var p = Project.New(); var r = p.At(0); var top = PartMaker.FoamTemplates(r, "ROOT", 1.2, 2)[0]; Assert.Equal(Geo.Bounds(r.Outline()).Y1 + 0.4, top.Bounds.Y1, 0.02);
    }

    [Fact]
    public void Sheeting_thicker_than_the_rib_warns_instead_of_failing()
    {
        var p = Project.New(); foreach (var s in p.Sections) s.Chord = 100; p.Structure.Sheets = [new() { Thickness = 8, Start = 0, End = 60 }]; Assert.Contains(PartMaker.Build(p).Warnings, w => w.Contains("no wood"));
    }

    [Fact] // the checker must catch damage it did not cause
    public void Replay_catches_a_shifted_line_a_small_bed_and_a_rapid_through_wood()
    {
        var (sheet, p) = Sheet(CutterKind.Router, 2); var good = RouterCam.Generate(p.Router, sheet, 2, "t");
        Check Try(string code) { var c = Check.New(); RouterCam.Verify(p.Router, sheet, 2, GCode.Read(code, "XY??"), [], c); return c; }
        var lines = good.GCode.Split('\n'); p.Router.Dogbones = false; var plain = RouterCam.Generate(p.Router, sheet, 2, "t").GCode; Assert.True(Try(plain).Ok);
        lines = plain.Split('\n'); int k = Array.FindIndex(lines, lines.ToList().FindIndex(l => l.StartsWith("G1 Z-2.2")), l => l.StartsWith("G1 X"));
        lines[k + 2] = "G1 X200 Y50"; Assert.False(Try(string.Join('\n', lines)).Ok);
        p.Router.BedW = 100; Assert.Contains(Try(plain).Errors, e => e.Contains("machine has")); p.Router.BedW = 1000;
        Assert.Contains(Try(plain.Replace("G0 Z5\n", "")).Errors, e => e.Contains("fast move"));
    }

    [Theory] [InlineData(FeedMode.InverseTime)] [InlineData(FeedMode.AllAxes)] [InlineData(FeedMode.XyDistance)]
    public void Hot_wire_job_matches_the_core_in_every_feed_mode(FeedMode mode)
    {
        var p = Project.New(); p.HotWire.FeedMode = mode; p.Structure.Spars.Add(new() { Kind = SparKind.Tube, Width = 8, Root = 50, Tip = 50 });
        foreach (int panel in new[] { 0, 1 }) foreach (bool mirror in new[] { false, true })
        {
            var j = HotWireCam.Generate(p, panel, mirror);
            Assert.True(j.Check.Ok, string.Join("\n", j.Check.Errors)); Assert.Equal(j.NearCore.Length, j.FarCore.Length);
            // No point of the wire inside the foam goes faster than asked.
            double z0 = p.HotWire.BlockGap / 1000, z1 = (p.HotWire.BlockGap + j.PanelLength) / 1000;
            foreach (var q in j.Moves.Skip(3).SkipLast(2).Where(q => q.Seconds > 0.02)) foreach (double z in new[] { z0, z1 })
                Assert.True((P.Lerp(q.A1, q.B1, z) - P.Lerp(q.A0, q.B0, z)).Length / q.Seconds * 60 < 300 * 1.03);
        }
    }

    [Fact]
    public void Smaller_end_gets_more_kerf_and_mirroring_swaps_ends()
    {
        var p = Project.New(); var a = HotWireCam.Generate(p, 1, false); var b = HotWireCam.Generate(p, 1, true);
        Assert.True(a.FarKerf > a.NearKerf); Assert.Equal(a.FarKerf, b.NearKerf, 1e-9); Assert.Equal(a.NearCore, b.FarCore);
        Assert.Equal(1.2 * Math.Sqrt(1 / 0.7), a.FarKerf, 0.02);
    }

    [Fact]
    public void Sheeting_and_edge_stock_make_the_core_smaller()
    {
        var p = Project.New(); p.Structure.Spars.Clear(); var a = HotWireCam.Generate(p, 0, false);
        (p.HotWire.SkinTop, p.HotWire.SkinBottom, p.HotWire.CutLe, p.HotWire.CutTe) = (1.5, 1.5, 8, 20); var b = HotWireCam.Generate(p, 0, false);
        Assert.True(b.Check.Ok, string.Join("|", b.Check.Errors));
        Assert.Equal(200, Geo.Bounds(a.NearCore).W, 0.1); Assert.Equal(172, Geo.Bounds(b.NearCore).W, 0.1);
        Assert.Equal(Geo.Bounds(a.NearCore).H - 3, Geo.Bounds(b.NearCore).H, 0.05);
    }

    [Fact]
    public void Hot_wire_faults_are_refused()
    {
        string Err(Action<Project> f) { var p = Project.New(); f(p); return string.Join("|", HotWireCam.Generate(p, 1, false).Check.Errors); }
        Assert.Equal("", Err(_ => { }));
        Assert.Contains("travel", Err(p => p.HotWire.TravelX = 150)); Assert.Contains("too thin", Err(p => p.HotWire.BlockThickness = 15));
        Assert.Contains("breaks through", Err(p => p.Structure.Spars = [new() { Kind = SparKind.Tube, Width = 14, Root = 60, Tip = 60 }])); Assert.Contains("slots meet", Err(p => p.Structure.Spars = [new() { Width = 5, Height = 7 }]));
        Assert.Contains("between the towers", Err(p => p.HotWire.Towers = 300)); Assert.Contains("Axis", Err(p => p.HotWire.Axes = "XXYZ"));
        Assert.Contains("backwards", Err(p => { p.Sections[2].Chord = 40; p.Sections[2].LeX = 80; p.HotWire.Towers = 1400; p.Structure.Spars.Clear(); }));
        Assert.Contains("cross", Err(p => p.Structure.Spars = [new() { Root = 30, Tip = 60 }, new() { Root = 60, Tip = 30 }]));
    }

    [Fact]
    public void Hot_wire_replay_catches_a_damaged_file()
    {
        var p = Project.New(); var j = HotWireCam.Generate(p, 0, false); var m = p.HotWire;
        Check Try(string code) { var c = Check.New(); HotWireCam.Verify(m, GCode.Read(code), j.NearCore, j.FarCore, [], [], m.BlockGap, m.BlockGap + j.PanelLength, j.Block, c); return c; }
        Assert.True(Try(j.GCode).Ok);
        var flipped = j with { NearCore = j.NearCore.Select(q => q with { Y = q.Y + 2 }).ToArray() };
        var c2 = Check.New(); HotWireCam.Verify(m, j.Moves, flipped.NearCore, j.FarCore, [], [], m.BlockGap, m.BlockGap + j.PanelLength, j.Block, c2); Assert.False(c2.Ok);
        Assert.False(Try(j.GCode.Replace(" U", " A")).Ok); // second tower's X never moves
        Assert.False(Try(string.Join('\n', j.GCode.Split('\n').Where((l, i) => i is < 60 or > 75))).Ok); // lost lines
    }

    [Theory] [InlineData("G92 X0")] [InlineData("G53 G0 X9")] [InlineData("M98 P1")] [InlineData("M2")]
    public void Own_lines_the_checker_cannot_follow_are_refused(string line)
    {
        var p = Project.New(); p.HotWire.Header = line; Assert.False(HotWireCam.Generate(p, 0, false).Check.Ok);
        var (sheet, q) = Sheet(CutterKind.Router, 2); q.Router.Header = line; Assert.False(RouterCam.Generate(q.Router, sheet, 2, "t").Check.Ok);
    }

    [Fact]
    public void Dangerous_router_and_laser_settings_are_refused()
    {
        bool Ok(CutterKind k, Action<Router> f) { var (sheet, p) = Sheet(k, 2); f(p.Router); return RouterCam.Generate(p.Router, sheet, 2, "t").Check.Ok; }
        Assert.True(Ok(CutterKind.Router, _ => { })); Assert.False(Ok(CutterKind.Router, m => m.Power = 0)); Assert.False(Ok(CutterKind.Router, m => m.Footer = "G0 Z-50"));
        Assert.False(Ok(CutterKind.Router, m => m.Footer = "G1 Z-50 F100")); Assert.False(Ok(CutterKind.Laser, m => m.EngravePower = m.Power)); Assert.False(Ok(CutterKind.Laser, m => m.Power = 0));
    }

    [Fact]
    public void Laser_power_is_a_share_of_the_controllers_maximum()
    {
        RouterJob Job(double max, double power = 800) { var (sheet, p) = Sheet(CutterKind.Laser, 2); (p.Router.MaxS, p.Router.Power) = (max, power); var j = RouterCam.Generate(p.Router, sheet, 2, "t"); Assert.True(j.Check.Ok, string.Join("|", j.Check.Errors)); return j; }
        string[] S(RouterJob j) => [.. j.GCode.Split('\n').Where(l => l.StartsWith("M3 ")).Distinct().Order()];
        Assert.Equal(["M3 S150", "M3 S800"], S(Job(1000))); Assert.Equal(["M3 S204", "M3 S38.25"], S(Job(255))); Assert.Equal(["M3 S0.15", "M3 S0.8"], S(Job(1))); Assert.Contains("M3 S84.992", S(Job(255, 333.3))); // rounded up in the file, and still seen as a cut
        var old = System.Text.Json.Nodes.JsonNode.Parse(Project.New().ToJson())!; Assert.True(old["Router"]!.AsObject().Remove("MaxS")); Assert.Equal(1000, Project.FromJson(old.ToJsonString()).Router.MaxS); // saved before there was a maximum: same S numbers
        Assert.Contains(Job(1000, 8000).Check.Warnings, w => w.Contains("above 100 %")); Assert.Contains("M3 S8000", S(Job(1000, 8000)));
        var (one, q) = Sheet(CutterKind.Router, 2); q.Router.MaxS = 255; Assert.Contains($"M3 S{q.Router.Power:0}\n", RouterCam.Generate(q.Router, one, 2, "t").GCode); // a spindle speed is never scaled
    }

    [Fact]
    public void Each_controller_gets_its_own_words()
    {
        var (sheet, p) = Sheet(CutterKind.Router, 2); p.HotWire.Heat = 500; p.HotWire.FeedMode = FeedMode.XyDistance; p.Router.Header = p.HotWire.Header = "; Fr\u00e4ser";
        foreach (var c in Enum.GetValues<Controller>())
        {
            p.Router.Controller = p.HotWire.Controller = c; var flat = RouterCam.Generate(p.Router, sheet, 2, "t"); var core = HotWireCam.Generate(p, 0, false); var test = HotWireCam.Coupon(p.HotWire); bool marlin = c == Controller.Marlin;
            foreach (var (code, chk, wait) in new[] { (flat.GCode, flat.Check, 2), (core.GCode, core.Check, 5), (test.GCode, test.Check, 5) })
            {
                Assert.True(chk.Ok, string.Join("|", chk.Errors)); Assert.All(code, q => Assert.True(q is '\n' or >= ' ' and <= '~')); var lines = code.TrimEnd().Split('\n');
                Assert.Contains($"G4 P{(marlin ? wait * 1000 : wait)}", lines); Assert.Equal(!marlin, lines[^1] == "M2"); Assert.Equal(!marlin, lines.Contains("G94")); Assert.Equal(marlin ? ';' : '(', lines[0][0]); Assert.Equal(c == Controller.LinuxCnc, lines.Contains("G64 P0.05"));
                Assert.Equal(c == Controller.Mach3, chk.Warnings.Any(w => w.Contains("milliseconds")));
            }
            Assert.Equal(marlin, flat.Check.Warnings.Any(w => w.Contains("0 to 255")));
        }
        p.HotWire.FeedMode = FeedMode.InverseTime; Assert.Contains(HotWireCam.Generate(p, 0, false).Check.Errors, e => e.Contains("no G93")); Assert.False(HotWireCam.Coupon(p.HotWire).Check.Ok);
    }

    [Fact]
    public void Strong_engraving_is_warned_about()
    {
        bool Warns(Action<Router> f, CutterKind k = CutterKind.Laser) { var (sheet, p) = Sheet(k, 2); f(p.Router); return RouterCam.Generate(p.Router, sheet, 2, "t").Check.Warnings.Any(w => w.StartsWith("Engraving is too strong")); }
        Assert.False(Warns(_ => { })); Assert.True(Warns(m => m.EngraveFeed = 400)); // the same power, but slower
        Assert.False(Warns(m => m.EngravePower = 600)); Assert.True(Warns(m => m.EngravePower = 700)); Assert.False(Warns(m => (m.EngravePower, m.Passes) = (700, 2))); // two passes to cut: one is not that deep
        Assert.False(Warns(m => m.EngraveFeed = 10, CutterKind.Router));
    }

    [Fact]
    public void Xy_feed_follows_the_axis_letters()
    {
        Assert.Equal(5, GCode.FeedLength("UVXY", 10, 0, 5, 0, 0, FeedMode.XyDistance), 1e-9); Assert.Equal(10, GCode.FeedLength("XYUV", 10, 0, 5, 0, 0, FeedMode.XyDistance), 1e-9); Assert.Equal(5, GCode.FeedLength("XYUV", 0, 0, 5, 0, 0, FeedMode.XyDistance), 1e-9);
    }

    [Fact] // both ends of a slot floor move at the same speed, so the narrow end must not get the skin's larger offset there
    public void Slot_floor_gets_its_own_kerf()
    {
        var p = Project.New(); p.HotWire.Towers = 700; p.HotWire.BlockGap = 50; p.Sections[2].Chord = 100; p.Sections[2].Twist = 0; p.Sections[1].Dihedral = 0; p.Structure.Spars = [new() { Kind = SparKind.TopStrip, Width = 10, Height = 4, Root = 30, Tip = 30, Straight = false }];
        var j = HotWireCam.Generate(p, 1, false); Assert.True(j.Check.Ok, string.Join("|", j.Check.Errors)); double z = (p.HotWire.BlockGap + j.PanelLength) / p.HotWire.Towers;
        // The floor is the pair of core points 10 mm (plus clearance) apart; the wire above it runs half a kerf higher.
        int i = Enumerable.Range(1, j.FarCore.Length - 1).Where(k => j.FarCore[k].X < j.Block.X1 - 5).MinBy(k => Math.Abs((j.FarCore[k] - j.FarCore[k - 1]).Length - 10 - p.Structure.Clearance)); var mid = P.Lerp(j.FarCore[i - 1], j.FarCore[i], 0.5);
        var wire = j.Moves.Select(q => P.Lerp(q.A1, q.B1, z)).ToArray(); Assert.Equal(0.6, Geo.Distance(mid, wire), 0.03);
        Assert.True(j.FarKerf > 1.5);
    }

    [Fact]
    public void Trailing_edge_stock_is_cut_free()
    {
        var p = Project.New(); p.HotWire.CutTe = 20; var j = HotWireCam.Generate(p, 0, false); Assert.True(j.Check.Ok); double z = p.HotWire.BlockGap / p.HotWire.Towers;
        double back = Geo.Bounds(j.NearCore).X0; var wire = j.Moves.Select(q => P.Lerp(q.A1, q.B1, z)).ToArray(); double low = j.NearCore.Where(q => q.X < back + 0.01).Min(q => q.Y), high = j.NearCore.Where(q => q.X < back + 0.01).Max(q => q.Y);
        Assert.True(high - low > 2); Assert.True(Geo.Distance(new P(back, (low + high) / 2), wire) < 0.7); // a cut runs up the back face
    }

    [Fact]
    public void Kerf_fit_recovers_known_foam()
    {
        var m = new HotWire(); var (code, feeds, ok) = HotWireCam.Coupon(m); Assert.True(ok.Ok); m.TravelX = 100; Assert.False(HotWireCam.Coupon(m).Check.Ok);
        var (k, n) = HotWireCam.FitKerf(m, feeds, feeds.Select(f => 10 - 1.4 * Math.Pow(300 / f, 0.7)).ToArray());
        Assert.Equal(1.4, k, 1e-6); Assert.Equal(0.7, n, 1e-6);
        Assert.Throws<FormatException>(() => HotWireCam.FitKerf(m, feeds, [10, 9, 8]));
    }

    [Fact]
    public void Reader_understands_units_relative_moves_and_comments()
    {
        var m = GCode.Read("G20 G90 (X9)\nG1 X1 Y0 F10 ; note\nG91\nX1\nG21 G90 G93\nG1X10Y-5F2\n", "XY??");
        Assert.Equal(25.4, m[0].A1.X); Assert.Equal(50.8, m[1].A1.X); Assert.Equal(new P(10, -5), m[2].A1); Assert.Equal(30, m[2].Seconds);
        Assert.Throws<FormatException>(() => GCode.Read("G93\nG1 X1 F1\nX2")); Assert.Throws<FormatException>(() => GCode.Read("G2 X1 I1 F5"));
    }
}

public class ExportTests
{
    [Fact]
    public void Dxf_has_closed_millimetre_outlines()
    {
        var parts = PartMaker.Build(Project.New()).Parts; var (placed, _) = Nest.Pack(parts, 900, 100, 3, 4); var f = Path.GetTempFileName();
        try
        {
            Export.Dxf(f, placed, 900, 100); var d = netDxf.DxfDocument.Load(f);
            Assert.Equal(netDxf.Units.DrawingUnits.Millimeters, d.DrawingVariables.InsUnits);
            var cut = d.Entities.Polylines2D.Where(l => l.Layer.Name == "CUT").ToList();
            Assert.Equal(placed.Sum(q => q.Part.Rings.Count()), cut.Count); Assert.All(cut, l => Assert.True(l.IsClosed));
            var a = Geo.Area(placed.SelectMany(q => q.Part.Rings.Select(q.Map)));
            Assert.Equal(a, cut.Sum(l => Geo.Area(l.Vertexes.Select(v => new P(v.Position.X, v.Position.Y)).ToArray())), 0.01);
            Assert.True(cut.Max(l => l.Vertexes.Count) < 400);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Airfoil_comes_back_from_dxf()
    {
        var a = Airfoil.Naca("4415")!; var f = Path.ChangeExtension(Path.GetTempFileName(), ".dxf");
        Export.Dxf(f, [new(new("x", a.Outline(180), [], [], 1), 0, new(), false)]);
        var b = Export.AirfoilFromDxf(f); File.Delete(f);
        Assert.Equal(0.15, b.Stats.Thickness, 0.001); Assert.Equal(0.04, b.Stats.Camber, 0.001);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Stl_is_watertight_and_has_the_right_volume(bool both)
    {
        var p = Project.New(); var d = Export.Stl(p, both); int n = BitConverter.ToInt32(d, 80); Assert.Equal(84 + 50 * n, d.Length);
        var edges = new Dictionary<(string, string), int>(); double vol = 0;
        for (int i = 0; i < n; i++)
        {
            double[][] v = Enumerable.Range(1, 3).Select(k => Enumerable.Range(0, 3).Select(c => (double)BitConverter.ToSingle(d, 84 + 50 * i + 12 * k + 4 * c)).ToArray()).ToArray();
            var key = v.Select(q => string.Join(",", q.Select(c => Math.Round(c, 3) + 0.0))).ToArray(); if (key.Distinct().Count() < 3) continue;
            for (int k = 0; k < 3; k++) { var e = (key[k], key[(k + 1) % 3]); edges[e] = edges.GetValueOrDefault(e) + 1; }
            vol += (v[0][0] * (v[1][1] * v[2][2] - v[1][2] * v[2][1]) - v[0][1] * (v[1][0] * v[2][2] - v[1][2] * v[2][0]) + v[0][2] * (v[1][0] * v[2][1] - v[1][1] * v[2][0])) / 6;
        }
        Assert.All(edges, e => Assert.True(edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == e.Value, $"open edge {e.Key}"));
        double A(double y) => Geo.Area(p.At(y).Outline()); double want = 400 * A(0) + 350 * (A(400) + 4 * A(575) + A(750)) / 6;
        Assert.Equal(1, vol / (want * (both ? 2 : 1)), 0.02);
    }
}

static class TestExtensions { public static P[] Outline(this Airfoil a, double chord) => a.Sample().Select(q => q * chord).ToArray(); }
