// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/resample/SincResampler.h and .cpp.

using System.Numerics;

namespace ReSidFp;

/// <summary>One stage of the shifted, Kaiser-windowed sinc filter.</summary>
internal sealed class SincResampler : Resampler
{
    private const int RingSize = 2048;
    private const double Attenuation = 96.3295986125;
    private const double Beta = 0.1102 * (Attenuation - 8.7);
    private static readonly double I0Beta = I0(Beta);

    private int[] samples = new int[2 * RingSize];
    private readonly int[][] firTable;
    private readonly int firLength;
    private SamplePhase phase;
    private int sampleIndex;
    private int outputValue;

    public SincResampler(double clockFrequency, double samplingFrequency, double highestAccurateFrequency)
    {
        phase = new SamplePhase(clockFrequency, samplingFrequency);
        double cyclesPerSample = clockFrequency / samplingFrequency;
        double inverse = samplingFrequency / clockFrequency;
        double dw = (1.0 - 2.0 * highestAccurateFrequency / samplingFrequency) * Math.PI * 2.0;

        // Even filter order, odd tap count. Leave room for the extra sample on phase wrap.
        double estimate = (Attenuation - 7.95) / (2.285 * dw) + 0.5;
        if (!(estimate >= 1.0 && estimate < RingSize))
            throw new ArgumentOutOfRangeException(nameof(highestAccurateFrequency));
        int order = (int)estimate;
        order += order & 1;
        if (order * cyclesPerSample >= RingSize - 1)
            throw new ArgumentOutOfRangeException(nameof(samplingFrequency), "The sinc filter exceeds the sample ring.");
        firLength = ((int)(order * cyclesPerSample) + 1) | 1;

        int resolution = (int)Math.Ceiling(Math.Sqrt(1.234 * (1 << 16)) * inverse);
        firTable = new int[resolution][];
        double scale = 32768.0 * Math.PI * inverse / Math.PI;
        int centre = firLength / 2;
        for (int i = 0; i < resolution; i++)
        {
            double position = (double)i / resolution + centre;
            int[] row = firTable[i] = new int[firLength];
            for (int j = 0; j < firLength; j++)
            {
                double x = j - position;
                double xt = x / centre;
                double kaiser = Math.Abs(xt) < 1.0 ? I0(Beta * Math.Sqrt(1.0 - xt * xt)) / I0Beta : 0.0;
                double wt = Math.PI * x * inverse;
                double sinc = Math.Abs(wt) >= 1e-8 ? Math.Sin(wt) / wt : 1.0;

                // Match int16_t truncation, then sign-extend once for the 32-bit dot product.
                row[j] = unchecked((short)(int)(scale * sinc * kaiser));
            }
        }
    }

    // Modified Bessel function of order zero, following J. O. Smith's filterkit.c.
    private static double I0(double x)
    {
        double sum = 1.0;
        double term = 1.0;
        double n = 1.0;
        double half = x / 2.0;
        do
        {
            double temp = half / n;
            term *= temp * temp;
            sum += term;
            n += 1.0;
        }
        while (term >= 1e-6 * sum);
        return sum;
    }

    public override bool Input(int sample)
    {
        // Mirrored writes keep the entire convolution window contiguous at wraparound.
        samples[sampleIndex] = samples[sampleIndex + RingSize] = sample;
        sampleIndex = (sampleIndex + 1) & (RingSize - 1);
        if (!phase.Advance(out int subcycle))
            return false;
        outputValue = Fir(subcycle);
        return true;
    }

    public override int Output() => outputValue;
    internal override void Transfer(NativeState state) => Transfer(state, 0);

    internal void Transfer(NativeState state, int stage)
    {
        state.Field(588 + stage * 4, ref sampleIndex);
        phase.Transfer(state, 596 + stage * 4);
        state.Field(604 + stage * 4, ref outputValue);
        if (state.Reading) NativeState.Require((uint)sampleIndex < RingSize);
        state.History(stage, samples);
    }
    public override int GetOutputCount(int cycles) => phase.Count(cycles);

    internal override SincResampler Copy()
    {
        // Keep the immutable FIR table. Each stream owns its complete mirrored ring.
        var copy = (SincResampler)MemberwiseClone();
        copy.samples = (int[])samples.Clone();
        return copy;
    }

    public override void Reset()
    {
        Array.Clear(samples);
        phase.Reset();
        outputValue = 0;
        // Upstream keeps the ring cursor. All history at that position is now zero.
    }

    private int Fir(int subcycle)
    {
        int index = subcycle * firTable.Length;
        int row = index >> 10;
        int fraction = index & 0x3ff;
        int start = sampleIndex - firLength + RingSize - 1;
        int first = Convolve(start, firTable[row]);
        if (++row == firTable.Length)
        {
            row = 0;
            ++start;
        }
        int second = Convolve(start, firTable[row]);
        return first + (fraction * (second - first) >> 10);
    }

    private int Convolve(int start, int[] taps)
    {
        // SidMe initializes the upstream accumulator to zero. Products and sums wrap
        // modulo 2^32, so grouping the terms into SIMD lanes preserves every bit.
        unchecked
        {
            int sum = 0;
            int i = 0;
            if (Vector.IsHardwareAccelerated)
            {
                Vector<int> sums = Vector<int>.Zero;
                for (; i <= taps.Length - Vector<int>.Count; i += Vector<int>.Count)
                    sums += new Vector<int>(samples, start + i) * new Vector<int>(taps, i);
                sum = Vector.Sum(sums);
            }
            for (; i < taps.Length; i++)
                sum += samples[start + i] * taps[i];
            return (sum + (1 << 14)) >> 15;
        }
    }
}
