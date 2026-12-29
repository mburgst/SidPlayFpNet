// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 1999, 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/resample/Resampler.h,
// SID.cpp (resampler selection) and residfp/residfp_defs.h (SamplingMethod).

namespace ReSidFp;

public enum SamplingMethod
{
    /// <summary>Linear interpolation at the requested sample rate.</summary>
    Decimate,
    /// <summary>Two-stage band-limited sinc interpolation.</summary>
    Resample,
    /// <summary>One output for each SID clock cycle, regardless of sample rate.</summary>
    None
}

internal abstract class Resampler
{
    public static Resampler Create(double clockFrequency, SamplingMethod method, double samplingFrequency) =>
        method switch
        {
            SamplingMethod.Decimate => new ZeroOrderResampler(clockFrequency, samplingFrequency),
            SamplingMethod.Resample => new TwoPassSincResampler(clockFrequency, samplingFrequency),
            SamplingMethod.None => new PassThrough(),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };

    public abstract bool Input(int sample);
    public abstract int Output();
    public abstract void Reset();
    internal abstract Resampler Copy();
    internal abstract void Transfer(NativeState state);

    /// <summary>Exact number of outputs for the next input block, without advancing state.</summary>
    public abstract int GetOutputCount(int cycles);

    // Both interpolators use the same truncated 10-bit fractional cycle clock.
    // Offset is the time to the next output measured from this input cycle.
    protected struct SamplePhase
    {
        private readonly int step;
        private int offset;

        public SamplePhase(double clockFrequency, double samplingFrequency)
        {
            if (!double.IsFinite(clockFrequency) || clockFrequency <= 0)
                throw new ArgumentOutOfRangeException(nameof(clockFrequency));
            double interval = clockFrequency / samplingFrequency * 1024.0;
            if (!double.IsFinite(interval) || interval < 1024 || interval > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(samplingFrequency),
                    "Each stage requires a positive rate at or below its input frequency and a representable interval.");
            step = (int)interval;
            offset = 0;
        }

        public bool Advance(out int subcycle)
        {
            subcycle = offset;
            offset -= 1024;
            if (offset >= 0)
                return false;
            offset += step;
            return true;
        }

        public readonly int Count(int cycles)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(cycles);
            // Count offset + k * step < 1024 * cycles. The phase is always in [0, step).
            return (int)((1024L * cycles + step - 1 - offset) / step);
        }

        public void Reset() => offset = 0;

        public void Transfer(NativeState state, int position)
        {
            state.Field(position, ref offset);
            if (state.Reading) NativeState.Require((uint)offset < step);
        }
    }
}
