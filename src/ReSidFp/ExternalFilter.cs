// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2025 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1 src/ExternalFilter.h and .cpp.

namespace ReSidFp;

/// <summary>C64 output low-pass and DC blocker, with 11 fractional voltage bits.</summary>
internal sealed class ExternalFilter
{
    private int low, high, lowCoefficient, highCoefficient;

    internal ExternalFilter Copy() => (ExternalFilter)MemberwiseClone();

    internal void Configure(double frequency, double resistance)
    {
        double dt = 1.0 / frequency;
        double ohms = 1e3 + (1.0 - resistance) * 9e3;
        lowCoefficient = (int)(dt / (dt + 10e3 * 1000e-12) * (1 << 7) + 0.5);
        highCoefficient = (int)(dt / (dt + ohms * 10e-6) * (1 << 17) + 0.5);
    }

    internal void Reset() => low = high = 0;

    internal void Transfer(NativeState state)
    {
        state.Field(532, ref low);
        state.Field(536, ref high);
    }

    internal int Clock(int input)
    {
        // Both voltage changes use the previous low-pass voltage.
        unchecked
        {
            high += (highCoefficient * (low - high)) >> 17;
            low += (lowCoefficient * ((input << 11) - low)) >> 7;
            return (low - high) >> 11;
        }
    }
}
