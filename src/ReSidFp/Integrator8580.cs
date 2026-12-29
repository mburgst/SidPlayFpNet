// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2023 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004, 2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Integrator8580.h and .cpp.

namespace ReSidFp;

internal sealed class Integrator8580 : Integrator
{
    private FilterModelConfig8580 model;
    private ushort nVgt;
    private ushort nDac;

    internal override void Transfer(NativeState state, int model, int stage)
    {
        base.Transfer(state, model, stage);
        state.Field(524 + stage * 2, ref nVgt);
        state.Field(528 + stage * 2, ref nDac);
    }

    internal Integrator8580(FilterModelConfig8580 model)
    {
        this.model = model;
        SetV(1.5);
    }

    internal override Integrator Copy(FilterModelConfig newModel)
    {
        var copy = (Integrator8580)MemberwiseClone();
        copy.model = (FilterModelConfig8580)newModel;
        return copy;
    }

    internal void SetFc(double wl) => nDac = model.GetNormalizedCurrentFactor(17, wl);

    internal void SetV(double multiplier) =>
        nVgt = model.GetNormalizedValue(FilterModelConfig8580.Vref * multiplier - model.Vth);

    internal override int Solve(int vi)
    {
        unchecked
        {
            uint vgst = (uint)(nVgt - Vx);
            uint vgdt = vi < nVgt ? (uint)(nVgt - vi) : 0u; // Zero in saturation.
            int difference = (int)(vgst * vgst - vgdt * vgdt);
            int current = (nDac * (difference >> 15)) >> 4;
            return Integrate(model, current);
        }
    }
}
