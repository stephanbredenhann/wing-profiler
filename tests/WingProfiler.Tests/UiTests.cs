using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WingProfiler.App;
using WingProfiler.Core;

namespace WingProfiler.Tests;

/// <summary>Drives the real window without a screen. Set WING_SHOTS to a folder to keep a picture of every page.</summary>
public class UiTests
{
    sealed class Entry { public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }); }

    static async Task Settle()
    {
        // Work is debounced by 15 ms, so look twice.
        for (int calm = 0, i = 0; calm < 4 && i < 1500; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); calm = Latest.Busy == 0 && Doc.Library.Count > 0 ? calm + 1 : 0; }
        Dispatcher.UIThread.RunJobs();
    }

    static async Task Shot(Window w, string name)
    {
        await Settle(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); using var f = w.CaptureRenderedFrame(); Assert.NotNull(f);
        if (Environment.GetEnvironmentVariable("WING_SHOTS") is { Length: > 0 } dir) {
#pragma warning disable CS0618
            f.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
        }
    }

    static void Click(Window w, string text)
    {
        var b = w.GetVisualDescendants().OfType<ContentControl>().First(c => c is Button or RadioButton && c.Content as string == text && c.IsEffectivelyVisible); var at = b.TranslatePoint(new(b.Bounds.Width / 2, b.Bounds.Height / 2), w)!.Value;
        w.MouseDown(at, MouseButton.Left); w.MouseUp(at, MouseButton.Left);
    }

    [Fact]
    public async Task Every_page_works()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(Entry));
        await session.Dispatch(async () =>
        {
            Doc.Settings = new(); var w = new MainWindow(); w.Show(); await Shot(w, "1-airfoil");
            Click(w, "Pin"); Click(w, "Pin at this Re"); Doc.SetFoil(Doc.Library.First(f => f.Foil.Name.StartsWith("SD7037")).Foil); await Shot(w, "1b-compare"); Click(w, "Pressure"); await Shot(w, "1c-pressure"); Click(w, "Table"); await Shot(w, "1d-table"); Click(w, "Polars");
            Click(w, "Best for my wing"); await Settle(); Click(w, "Rank library"); await Shot(w, "1e-rank");
            w.Go(1); await Shot(w, "2-tunnel"); w.GetVisualDescendants().OfType<Slider>().First().Value = 15; await Shot(w, "2b-stalled");
            w.Go(2); await Shot(w, "3-wing"); Click(w, "Structure"); // the page name comes first in the tree, so this leaves the wing page
            await Shot(w, "4-structure"); w.Go(2); w.GetVisualDescendants().OfType<RadioButton>().Last(b => b.Content as string == "Structure").IsChecked = true; await Shot(w, "3b-frame"); Click(w, "Plan"); await Shot(w, "3c-plan");
            w.Go(4); await Shot(w, "5-cut"); Click(w, "Foam, hot wire"); await Shot(w, "5b-wire"); w.GetVisualDescendants().OfType<Slider>().First().Value = 0.3; await Shot(w, "5c-replay");

            // Half of a full-HD screen, as a tiling window manager hands out.
            Doc.SetFoil(Doc.Library.First(f => f.Foil.Name.StartsWith("SD7037")).Foil); w.Width = 941; w.Height = 1030; for (int i = 0; i < 5; i++) { w.Go(i); await Shot(w, $"narrow-{i + 1}"); }
            Assert.All(w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible), b => Assert.InRange(b.TranslatePoint(new(b.Bounds.Width, 0), w)!.Value.X, 0, 941));

            // Typing in a field changes the project; undo and redo walk the change back and forth.
            w.Go(2); await Settle(); double was = Doc.Project.Sections[0].Chord; var box = w.GetVisualDescendants().OfType<NumberBox>().First(); box.Focus(); box.SelectAll(); w.KeyTextInput("260,5"); w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(260.5, Doc.Project.Sections[0].Chord); Assert.True(Doc.Dirty); Doc.Undo(); Assert.Equal(was, Doc.Project.Sections[0].Chord); Doc.Redo(); Assert.Equal(260.5, Doc.Project.Sections[0].Chord); Doc.Undo(); await Settle();

            var file = Path.Combine(Path.GetTempPath(), $"wing-{Guid.NewGuid():N}.wing");
            try
            {
                // Ctrl+S in the middle of typing saves what was typed.
                Doc.File = file; box = w.GetVisualDescendants().OfType<NumberBox>().First(); box.Focus(); box.SelectAll(); w.KeyTextInput("260.5"); w.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null); await Settle();
                Assert.True(File.Exists(file)); Assert.False(Doc.Dirty); Doc.Replace(Project.New(), null); Doc.Open(file); Assert.Equal(260.5, Doc.Project.Sections[0].Chord); await Settle();
            }
            finally { File.Delete(file); }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Inch_fields_take_fractions()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(Entry));
        await session.Dispatch(() =>
        {
            var was = Doc.Settings; Doc.Settings = new() { Inches = true }; double v = 0; var box = new NumberBox(() => v, x => v = x, Unit.Mm, -1000, 1000, 1); var w = new Window { Content = new StackPanel { Children = { box } } }; w.Show();
            foreach (var (text, inch) in new[] { ("1 3/16", 1.1875), ("-1 3/16", -1.1875), ("3/8", 0.375), ("-0 1/2", -0.5), ("2.5", 2.5) }) { box.Focus(); box.SelectAll(); w.KeyTextInput(text); w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Assert.Equal(inch * 25.4, v, 1e-6); }
            Doc.Settings = was; w.Close(); return true;
        }, CancellationToken.None);
    }

    [Theory] [InlineData("0%", 0.734, "73.4%")] [InlineData("0", 8.4, "8.4")] [InlineData("0.0#", 1.234, "1.234")]
    public void Hover_shows_one_more_decimal(string axis, double v, string text) => Assert.Equal(text, v.ToString(App.Controls.Chart.Finer(axis), System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Pdf_pages_cover_the_drawing()
    {
        var file = Path.GetTempFileName();
        try { var part = new Part("A", Geo.Rect(0, 0, 500, 120), [], [], 2); Assert.Equal(2, Pdf.Tiled(file, [new(part, 0, default, false)], "test", false)); Assert.StartsWith("%PDF", File.ReadAllText(file)); }
        finally { File.Delete(file); }
    }
}
