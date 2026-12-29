// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2023 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004, 2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Integrator6581.h and .cpp.

namespace ReSidFp;

/// <summary>6581 voltage-controlled resistor in parallel with a fixed NMOS resistor.</summary>
internal sealed class Integrator6581(FilterModelConfig6581 config) : Integrator
{
    private FilterModelConfig6581 model = config;
    private readonly double wlSnake = config.WlSnake;
    private readonly ushort nVddt = config.GetNormalizedValue(config.Vddt);
    private readonly ushort nVt = config.GetNormalizedValue(config.Vth);
    private readonly ushort nVmin = config.NVmin;
    private uint halfCutoffSquare;

    internal override void Transfer(NativeState state, int model, int stage)
    {
        base.Transfer(state, model, stage);
        state.Field(516 + stage * 4, ref halfCutoffSquare);
    }

    internal override Integrator Copy(FilterModelConfig newModel)
    {
        var copy = (Integrator6581)MemberwiseClone();
        copy.model = (FilterModelConfig6581)newModel;
        return copy;
    }

    internal void SetVw(ushort vw)
    {
        int delta = nVddt - vw;
        halfCutoffSquare = unchecked((uint)((delta * delta) >> 1));
    }

    internal override int Solve(int vi)
    {
        unchecked
        {
            uint vgst = (uint)(nVddt - Vx);
            uint vgdt = (uint)(nVddt - vi);
            uint sourceSquare = vgst * vgst;
            uint drainSquare = vgdt * vgdt;

            // The difference is signed before the arithmetic shift. The
            // conductance can change when the filter range or capacitor changes.
            int snake = model.GetNormalizedCurrentFactor(13, wlSnake)
                * ((int)(sourceSquare - drainSquare) >> 15);

            // VCR gate voltage from the two half-squares. Use the same EKV
            // lookup in both directions, with the default slope factor disabled.
            int gateIndex = (int)((halfCutoffSquare + (drainSquare >> 1)) >> 16);
            int overdrive = model.GetVcrNVg(gateIndex) - nVt - nVmin;
            uint forward = (uint)model.GetVcrNIdsTerm(overdrive - Vx - short.MinValue) << 15;
            uint reverse = (uint)model.GetVcrNIdsTerm(overdrive - vi - short.MinValue) << 15;
            return Integrate(model, snake + (int)(forward - reverse));
        }
    }
}
