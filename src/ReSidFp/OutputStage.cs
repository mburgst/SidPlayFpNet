// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2026 Leandro Nini <drfiemost@users.sourceforge.net>
// 2026-12-29: C# port of libresidfp 1.3.1 src/Noise.h and Limiter.h.

namespace ReSidFp;

internal sealed class OutputStage
{
    private uint white = 34653463;
    private int low, mask = 31, middle = 16;

    internal OutputStage Copy() => (OutputStage)MemberwiseClone();

    internal void SetLevel(int level)
    {
        mask = (1 << level) - 1;
        middle = (1 << level) >> 1;
    }

    // Reset only the high-pass history. The upstream LCG continues across resets.
    internal void Reset() => low = 0;

    internal int Noise()
    {
        white = unchecked(white * 1664525u + 1013904223u);
        int n = ((int)(white >> 20) & mask) - middle;
        low += (n - low) / 8;
        return n - low;
    }

    internal static short SoftClip(int input)
    {
        const int threshold = 28000;
        if (input is > -threshold and < threshold)
            return (short)input;
        int maximum = input < 0 ? 32768 : 32767;
        double a = 1.0 - (double)threshold / maximum;
        double value = (Math.Abs(input) - threshold) * (1.0 / maximum);
        int limited = (int)(threshold + (a * Math.Tanh((1.0 / a) * value)) * maximum);
        return (short)(input < 0 ? -limited : limited);
    }
}
