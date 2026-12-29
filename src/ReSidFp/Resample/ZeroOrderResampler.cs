// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2013 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// 2026-12-29: C# port of libresidfp 1.3.1, src/resample/ZeroOrderResampler.h.

namespace ReSidFp;

internal sealed class ZeroOrderResampler(double clockFrequency, double samplingFrequency) : Resampler
{
    private SamplePhase phase = new(clockFrequency, samplingFrequency);
    private int cachedSample;
    private int outputValue;

    public override bool Input(int sample)
    {
        bool ready = phase.Advance(out int subcycle);
        if (ready)
            outputValue = unchecked(cachedSample + (subcycle * (sample - cachedSample) >> 10));
        cachedSample = sample;
        return ready;
    }

    public override int Output() => outputValue;
    public override int GetOutputCount(int cycles) => phase.Count(cycles);
    internal override Resampler Copy() => (ZeroOrderResampler)MemberwiseClone();

    internal override void Transfer(NativeState state)
    {
        state.Field(572, ref cachedSample);
        state.Field(576, ref outputValue);
        phase.Transfer(state, 580);
    }

    public override void Reset()
    {
        phase.Reset();
        cachedSample = 0;
        outputValue = 0;
    }
}
