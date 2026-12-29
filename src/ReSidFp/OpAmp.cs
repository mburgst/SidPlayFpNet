// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/OpAmp.h and .cpp.
// Copyright 2011-2024 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Runtime.CompilerServices;

namespace ReSidFp;

/// <summary>Solves the inverting op-amp circuit for one gain or summer table.</summary>
internal sealed class OpAmp
{
    private readonly Spline opamp;
    private readonly double vddt, vmin, vmax;
    private double x;

    internal OpAmp(ReadOnlySpan<Spline.Point> voltages, double vddt, double vmin, double vmax)
    {
        opamp = new Spline(voltages);
        this.vddt = vddt;
        this.vmin = vmin;
        this.vmax = vmax;
    }

    internal void Reset() => x = vmin;

    // Consecutive input voltages use the previous root as the initial guess.
    // Keep the upstream evaluation order at boundaries between 16-bit steps.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal double Solve(double n, double vi)
    {
        double lower = vmin, upper = vmax;
        double a = n + 1.0;
        double bVi = vddt > vi ? vddt - vi : 0.0;
        double c = n * (bVi * bVi);

        while (true)
        {
            double previous = x;
            Spline.Point output = opamp.Evaluate(x);
            double bVx = vddt > x ? vddt - x : 0.0;
            double bVo = vddt > output.X ? vddt - output.X : 0.0;
            double f = a * (bVx * bVx) - c - (bVo * bVo);
            double df = 2.0 * (bVo * output.Y - a * bVx);

            x -= f / df;
            if (Math.Abs(x - previous) < 1e-8)
                return opamp.Evaluate(x).X;

            if (f < 0.0)
                upper = previous;
            else
                lower = previous;

            // Fall back to bisection if Newton's step left the current bracket.
            if (x <= lower || x >= upper)
                x = (lower + upper) * 0.5;
        }
    }
}
