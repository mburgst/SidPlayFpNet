// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2024 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004, 2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Integrator.h.

namespace ReSidFp;

/// <summary>One of the two inverting stages of the SID filter.</summary>
internal abstract class Integrator
{
    protected int Vx { get; private set; }
    private int vc;

    internal abstract int Solve(int vi);
    internal abstract Integrator Copy(FilterModelConfig newModel);

    internal virtual void Transfer(NativeState state, int model, int stage)
    {
        int vx = Vx;
        int offset = model * 8 + stage * 4;
        state.Field(484 + offset, ref vx);
        state.Field(500 + offset, ref vc);
        if (state.Reading)
        {
            NativeState.Require((uint)vx <= ushort.MaxValue && (vc >> 15) is >= short.MinValue and <= short.MaxValue);
            Vx = vx;
        }
    }

    internal void Restart()
    {
        Vx = 16384;
        vc = 16384;
    }

    // Both models integrate the signed current in the same fixed-point units.
    protected int Integrate(FilterModelConfig model, int current)
    {
        vc = unchecked(vc + current);
        Vx = model.GetOpampRev((vc >> 15) - short.MinValue);
        return Vx - (vc >> 14);
    }
}
