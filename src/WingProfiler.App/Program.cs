using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using WingProfiler.App.Pages;
using WingProfiler.Core;

namespace WingProfiler.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) => { MainWindow.Crashed(e.Exception); e.Handled = true; };
            var w = new MainWindow(); d.MainWindow = w;
            if (d.Args is { Length: > 0 } a && File.Exists(a[0])) w.Opened += (_, _) => w.OpenPath(a[0]);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--self-test"]) return SelfTest();
        return Build().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();

    /// <summary>Checks an installed copy without opening a window: data files, solver, and both cutting paths.</summary>
    static int SelfTest()
    {
        var p = Project.New(); int foils = Library.LoadBundled().Count; var cl = NeuralFoil.Accurate.Analyze(Airfoil.Naca("4412")!.Kulfan, 5, 1e6).CL;
        var parts = PartMaker.Build(p).Parts; var flat = RouterCam.Generate(p.Router, Nest.Pack(parts, 900, 100, 3, 4).Placed.Where(q => q.Sheet == 0).ToList(), 2, "self test"); var foam = HotWireCam.Generate(p, 0, false); var sim = new Sim(p); double glide = sim.Launch() is { Count: > 0 } path ? path[^1].X : 0;
        bool ok = foils > 1500 && Math.Abs(cl - 1.025) < 0.01 && flat.Check.Ok && foam.Check.Ok && glide > 5 && sim.Lattice.Margin > 0;
        Console.WriteLine($"{(ok ? "OK" : "FAILED")}: {foils} airfoils, CL {cl:0.000}, {parts.Count} parts, {flat.Moves.Count} flat moves, {foam.Moves.Count} wire moves, {glide:0.0} m glide"); return ok ? 0 : 1;
    }
}
