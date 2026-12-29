// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2025 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004,2010 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1 src/Dac.h and Dac.cpp.

namespace ReSidFp;

/// <summary>R-2R ladder used by the oscillators, envelopes and 6581 cutoff control.</summary>
internal sealed class Dac(int bits)
{
    private readonly double[] weights = new double[bits];
    private double leakage;

    internal void KinkedDac(ChipModel model, double leakLevel = 1.0)
    {
        const double open = 1e6;
        bool terminated = model == ChipModel.Csg8580;
        double twoR = terminated ? 2.0 : 2.2;
        leakage = leakLevel * (terminated ? 0.0035 : 0.0075);

        double sum = 0;
        for (int active = 0; active < weights.Length; active++)
        {
            double voltage = 1.0;
            double resistance = terminated ? twoR : open;

            // Collapse the tail on the low side of the active bit. Only
            // the 8580 has a termination resistor beyond bit zero.
            for (int i = 0; i < active; i++)
                resistance = 1.0 + (resistance == open ? twoR : Parallel(twoR, resistance));

            if (resistance == open)
                resistance = twoR;
            else
            {
                resistance = Parallel(twoR, resistance);
                voltage = voltage * resistance / twoR;
            }

            for (int i = active + 1; i < weights.Length; i++)
            {
                resistance += 1.0;
                double current = voltage / resistance;
                resistance = Parallel(twoR, resistance);
                voltage = resistance * current;
            }
            weights[active] = voltage;
            sum += voltage;
        }
        for (int i = 0; i < weights.Length; i++)
            weights[i] /= sum;

        static double Parallel(double a, double b) => a * b / (a + b);
    }

    internal double GetOutput(int input, bool saturate = false)
    {
        double value = 0;
        for (int i = 0; i < weights.Length; i++)
            value += (input & (1 << i)) != 0 ? weights[i] : weights[i] * leakage;

        // Only the waveform DAC of the 6581 uses this cubic approximation.
        const double gain = 1.1, saturation = 1.1;
        return saturate ? gain * value + (1.0 - gain) * saturation * value * value * value : value;
    }
}
