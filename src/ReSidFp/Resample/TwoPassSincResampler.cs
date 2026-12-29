// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2015 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// 2026-12-29: C# port of libresidfp 1.3.1, src/resample/TwoPassSincResampler.h.

namespace ReSidFp;

internal sealed class TwoPassSincResampler : Resampler
{
    private readonly SincResampler first;
    private readonly SincResampler second;

    public TwoPassSincResampler(double clockFrequency, double samplingFrequency)
    {
        // Laurent Ganier's intermediate frequency balances work across the two FIR stages.
        double passband = samplingFrequency > 44_000.0 ? 20_000.0 : samplingFrequency * 0.45;
        double intermediate = 2.0 * passband + Math.Sqrt(
            2.0 * passband * clockFrequency * (samplingFrequency - 2.0 * passband) / samplingFrequency);
        first = new SincResampler(clockFrequency, intermediate, passband);
        second = new SincResampler(intermediate, samplingFrequency, passband);
    }

    private TwoPassSincResampler(TwoPassSincResampler source)
    {
        first = source.first.Copy();
        second = source.second.Copy();
    }

    internal override Resampler Copy() => new TwoPassSincResampler(this);

    internal override void Transfer(NativeState state)
    {
        first.Transfer(state, 0);
        second.Transfer(state, 1);
    }

    public override bool Input(int sample) => first.Input(sample) && second.Input(first.Output());
    public override int Output() => second.Output();
    public override int GetOutputCount(int cycles) => second.GetOutputCount(first.GetOutputCount(cycles));

    public override void Reset()
    {
        first.Reset();
        second.Reset();
    }
}
