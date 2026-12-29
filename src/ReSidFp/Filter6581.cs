// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004, 2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Filter6581.h and .cpp.

namespace ReSidFp;

internal sealed class Filter6581 : Filter
{
    // Snapshots share this immutable curve. SetFilterCurve replaces it in full.
    private ushort[] cutoffDac;

    // Both stages share the same range and capacitor settings within one chip.
    internal Filter6581() : this(new FilterModelConfig6581()) { }

    private Filter6581(FilterModelConfig6581 model)
        : base(model, new Integrator6581(model), new Integrator6581(model), (float)FilterModelConfig6581.VfTrRatio)
    {
        cutoffDac = model.GetDac(0.5);
    }

    protected override void UpdateCenterFrequency()
    {
        ushort vw = cutoffDac[Fc];
        ((Integrator6581)HighPassIntegrator).SetVw(vw);
        ((Integrator6581)BandPassIntegrator).SetVw(vw);
    }

    internal override void SetFilterCurve(double curvePosition)
    {
        cutoffDac = ((FilterModelConfig6581)Model).GetDac(curvePosition);
        UpdateCenterFrequency();
    }

    internal void SetFilterRange(double adjustment) => ((FilterModelConfig6581)Model).SetFilterRange(adjustment);
    internal void SetCaps(CapsType type) => ((FilterModelConfig6581)Model).SetCaps(type);
}
