// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libresidfp v1.3.1 src/Spline.h and .cpp.
// Copyright 2011-2015 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Runtime.CompilerServices;

namespace ReSidFp;

/// <summary>Fritsch-Carlson monotone cubic interpolation, with a per-solver segment cache.</summary>
internal sealed class Spline
{
    internal readonly record struct Point(double X, double Y);

    private struct Segment
    {
        internal double X1, X2, A, B, C, D;
    }

    private readonly Segment[] segments;
    private int current;

    internal Spline(ReadOnlySpan<Point> input)
    {
        if (input.Length < 3)
            throw new ArgumentException("At least three points are required.", nameof(input));

        int count = input.Length - 1;
        segments = new Segment[count];
        var widths = new double[count];
        var slopes = new double[count];
        for (int i = 0; i < count; ++i)
        {
            double dx = input[i + 1].X - input[i].X;
            if (dx <= 0)
                throw new ArgumentException("Coordinates must be strictly increasing.", nameof(input));
            widths[i] = dx;
            slopes[i] = (input[i + 1].Y - input[i].Y) / dx;
        }

        var tangents = new double[count + 1];
        tangents[0] = slopes[0];
        tangents[count] = slopes[^1];
        for (int i = 1; i < count; ++i)
        {
            double m = slopes[i - 1], next = slopes[i];
            if (m * next <= 0)
                continue;

            double dx = widths[i - 1], dxNext = widths[i];
            double sum = dx + dxNext;
            tangents[i] = 3.0 * sum / ((sum + dxNext) / m + (sum + dx) / next);
        }

        for (int i = 0; i < count; ++i)
        {
            ref Segment s = ref segments[i];
            s.X1 = input[i].X;
            s.X2 = input[i + 1].X;
            s.D = input[i].Y;
            s.C = tangents[i];
            double m = slopes[i];
            double invDx = 1.0 / widths[i];
            double common = s.C + tangents[i + 1] - m - m;
            s.B = (m - s.C - common) * invDx;
            s.A = common * invDx * invDx;
        }
        segments[^1].X2 = double.MaxValue;
    }

    /// <summary>Returns the interpolated value in X and its derivative in Y.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Point Evaluate(double x)
    {
        ref Segment s = ref segments[current];
        if (x < s.X1 || x > s.X2)
            s = ref FindSegment(x);

        double diff = x - s.X1;
        return new Point(
            ((s.A * diff + s.B) * diff + s.C) * diff + s.D,
            (3.0 * s.A * diff + 2.0 * s.B) * diff + s.C);
    }

    private ref Segment FindSegment(double x)
    {
        int index = 0;
        while (index < segments.Length - 1 && x > segments[index].X2)
            ++index;
        current = index;
        return ref segments[index];
    }
}
