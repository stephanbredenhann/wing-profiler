namespace WingProfiler.Core;

/// <summary>
/// Potential flow around a section, for drawing streamlines: constant-strength sources on each panel plus one
/// shared vortex strength (Hess-Smith). The circulation is set from the viscous lift coefficient, so the picture
/// agrees with the predicted lift. It cannot show separated flow.
/// </summary>
public sealed class PanelFlow
{
    readonly P[] _node; readonly int _n;
    readonly double[] _qx, _qy, _qg; // source strengths for unit x-wind, unit y-wind and unit vortex strength
    readonly double _perimeter;

    public PanelFlow(Airfoil foil, int perSide = 50)
    {
        _node = foil.Sample(perSide); _n = _node.Length - 1;
        _perimeter = Geo.Length(_node);
        var a = new double[_n, _n + 3];
        for (int i = 0; i < _n; i++)
        {
            var c = P.Lerp(_node[i], _node[i + 1], 0.5); var t = (_node[i + 1] - _node[i]).Unit; var nrm = new P(t.Y, -t.X);
            double g = 0;
            for (int j = 0; j < _n; j++)
            {
                var (src, vor) = Influence(j, c, i == j);
                a[i, j] = src.Dot(nrm); g += vor.Dot(nrm);
            }
            a[i, _n] = -nrm.X; a[i, _n + 1] = -nrm.Y; a[i, _n + 2] = -g;
        }
        Eliminate(a);
        double[] Col(int c) => Enumerable.Range(0, _n).Select(i => a[i, _n + c]).ToArray();
        _qx = Col(0); _qy = Col(1); _qg = Col(2);
    }

    /// <summary>Gauss-Jordan on [A | B]; the solutions replace B.</summary>
    internal static void Eliminate(double[,] a)
    {
        int n = a.GetLength(0), m = a.GetLength(1);
        for (int k = 0; k < n; k++)
        {
            int p = k;
            for (int i = k + 1; i < n; i++) if (Math.Abs(a[i, k]) > Math.Abs(a[p, k])) p = i;
            if (p != k) for (int j = 0; j < m; j++) (a[k, j], a[p, j]) = (a[p, j], a[k, j]);
            for (int i = 0; i < n; i++)
            {
                if (i == k) continue;
                double f = a[i, k] / a[k, k];
                if (f != 0) for (int j = k; j < m; j++) a[i, j] -= f * a[k, j];
            }
            for (int j = m - 1; j >= k; j--) a[k, j] /= a[k, k];
        }
    }

    /// <summary>Velocity at q from unit source and unit vortex panels.</summary>
    (P Source, P Vortex) Influence(int j, P q, bool self)
    {
        P a = _node[j], b = _node[j + 1], t = (b - a).Unit, n = t.Left;
        double x = (q - a).Dot(t), y = (q - a).Dot(n), l = (b - a).Length;
        double u = Math.Log((x * x + y * y + 1e-12) / ((x - l) * (x - l) + y * y + 1e-12)) / (4 * Math.PI);
        // Points run counter-clockwise, so the outside of the section is on the right of each panel.
        double v = self ? -0.5 : (Math.Atan2(y, x - l) - Math.Atan2(y, x)) / (2 * Math.PI);
        var src = t * u + n * v;
        return (src, new P(-src.Y, src.X));
    }

    /// <summary>The three basis velocities at a point: for x-wind, y-wind and unit vortex strength.</summary>
    public (P X, P Y, P G) Basis(P q)
    {
        P x = new(1, 0), y = new(0, 1), g = default;
        for (int j = 0; j < _n; j++)
        {
            var (s, v) = Influence(j, q, false);
            x += s * _qx[j]; y += s * _qy[j]; g += s * _qg[j] + v;
        }
        return (x, y, g);
    }

    /// <summary>Weights that turn the basis velocities into the flow at an angle of attack and lift coefficient (freestream 1, chord 1).</summary>
    public (double X, double Y, double G) Weights(double alphaDeg, double cl)
    {
        var (s, c) = Math.SinCos(alphaDeg * Math.PI / 180);
        return (c, s, -cl / 2 / _perimeter); // lift = clockwise circulation; a vortex panel here is counter-clockwise
    }
}
