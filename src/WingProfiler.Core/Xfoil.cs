using System.Diagnostics;
using System.Globalization;

namespace WingProfiler.Core;

/// <summary>Runs an installed XFOIL as a separate program. The app works without it.</summary>
public static class Xfoil
{
    public static string? Find(string? configured = null)
    {
        var exe = OperatingSystem.IsWindows() ? "xfoil.exe" : "xfoil";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Prepend(AppContext.BaseDirectory);
        return new[] { configured }.Concat(dirs.Select(d => Path.Combine(d, exe))).FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f));
    }

    public static async Task<Polar> SweepAsync(string exe, Airfoil foil, double re, double nCrit = 9, double from = -6, double to = 14, double step = 0.5, double xtrTop = 1, CancellationToken ct = default)
    {
        var dir = Directory.CreateTempSubdirectory("wingprofiler-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "foil.dat"), new Airfoil("foil", foil.Points).ToDat(), ct);
            var inv = CultureInfo.InvariantCulture;
            string Seq(double a, double b, double s) => string.Create(inv, $"ASEQ {a} {b} {s}\n");
            // Both sweeps start near zero lift and restart the boundary layer: XFOIL loses fewer points that way.
            var script = "PLOP\nG F\n\nLOAD foil.dat\nPANE\nOPER\n" + string.Create(inv, $"VISC {re:F0}\nVPAR\nN {nCrit}\nXTR {xtrTop} 1\n\nITER 200\n") +
                "PACC\npolar.txt\n\n" + Seq(Math.Max(0, from), to, step) + (from < 0 ? "INIT\n" + Seq(-step, from, -step) : "") + "PACC\n\nQUIT\n";
            var info = new ProcessStartInfo(exe) { WorkingDirectory = dir, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            // Debian's xfoil traps harmless floating-point exceptions and dies. This shim (packaging/nofpe.c) turns the trap off.
            var shim = Path.Combine(AppContext.BaseDirectory, "libnofpe.so");
            if (OperatingSystem.IsLinux() && File.Exists(shim)) info.Environment["LD_PRELOAD"] = shim;
            using var p = Process.Start(info) ?? throw new InvalidOperationException("XFOIL did not start.");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(90));
            var sink = Task.WhenAll(p.StandardOutput.ReadToEndAsync(limit.Token), p.StandardError.ReadToEndAsync(limit.Token));
            try
            {
                try { await p.StandardInput.WriteAsync(script); p.StandardInput.Close(); } catch (IOException) { } // it quit early; the exit code below says why
                await p.WaitForExitAsync(limit.Token); await sink;
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); } // until it is gone, Windows keeps the polar file locked
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
                ct.ThrowIfCancellationRequested(); // otherwise it was the time limit: keep whatever points were saved
            }
            var file = Path.Combine(dir, "polar.txt");
            if (!File.Exists(file)) throw new InvalidOperationException(p.HasExited && p.ExitCode is (136 or 134 or -8)
                ? "XFOIL crashed with a floating-point error. The Debian and Ubuntu package has this fault."
                : "XFOIL wrote no polar.");
            try { return Polar.Parse(await File.ReadAllTextAsync(file, ct), foil.Name + " (XFOIL)") with { Re = re, NCrit = nCrit, Source = "XFOIL" }; }
            catch (FormatException) { throw new InvalidOperationException("XFOIL did not converge at any angle for this section and Reynolds number."); }
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}
