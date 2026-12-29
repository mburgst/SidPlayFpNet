// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004, 2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Filter8580.h and .cpp.

namespace ReSidFp;

internal sealed class Filter8580 : Filter
{
    internal Filter8580() : this(new FilterModelConfig8580()) { }

    private Filter8580(FilterModelConfig8580 model)
        : base(model, new Integrator8580(model), new Integrator8580(model), 1f)
    {
        SetFilterCurve(0.5);
    }

    protected override void UpdateCenterFrequency()
    {
        // The extra half-width switch conducts when all eleven bits are low.
        // Preserve the addition order of the physical DAC ladder model.
        const double bitZero = 0.00615;
        double wl = Fc == 0 ? bitZero / 2.0 : 0.0;
        double weight = bitZero;
        for (int i = 0; i < 11; i++)
        {
            if ((Fc & (1 << i)) != 0)
                wl += weight;
            weight *= 2.0;
        }
        ((Integrator8580)HighPassIntegrator).SetFc(wl);
        ((Integrator8580)BandPassIntegrator).SetFc(wl);
    }

    internal override void SetFilterCurve(double curvePosition)
    {
        double cp = 1.8 - curvePosition * 3.0 / 5.0;
        ((Integrator8580)HighPassIntegrator).SetV(cp);
        ((Integrator8580)BandPassIntegrator).SetV(cp);
    }
}
