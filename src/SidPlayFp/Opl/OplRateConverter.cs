// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

/// <summary>emu8950's signed 16-bit, 16-tap Blackman-windowed sinc converter.
/// The fractional phase is derived from the exact integer clock on every output.</summary>
internal sealed class OplRateConverter
{
    private const int Taps = 16;
    private const int Phases = 256;
    private readonly short[] coefficients = new short[(Phases + 1) * Taps];
    private readonly short[][] history = [new short[2 * Taps], new short[2 * Taps]];
    private readonly int[] position = new int[2];
    private readonly uint reciprocal;
    private readonly int shift;
    private readonly uint inputStep;

    internal OplRateConverter(int clock, int rate)
    {
        inputStep = (uint)rate * 72;
        // Largest shift with a 32-bit reciprocal. Match the fixed-point
        // rounding of the upstream phase calculation even on long streams.
        int bits = 32;
        while (((1UL << (bits + 1)) - 1) / inputStep < uint.MaxValue) bits++;
        reciprocal = (uint)(((1UL << bits) - 1) / inputStep + 1);
        shift = bits - 32;

        double inputRate = clock / 72.0;
        double scale = rate < inputRate ? inputRate / rate : 1;
        for (int p = 0; p <= Phases; p++)
        for (int i = 0; i < Taps; i++)
        {
            double x = Math.Abs(i - 7 - (double)p / Phases) / scale;
            double t = 0.5 + 0.5 * x / (Taps / 2);
            double window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * t) + 0.08 * Math.Cos(4 * Math.PI * t);
            double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            coefficients[p * Taps + i] = (short)(4096 * (window * sinc) / scale);
        }
    }

    internal int Phase(uint outputTime)
    {
        uint distance = outputTime == 0 ? 0 : inputStep - outputTime;
        uint fraction = (uint)(((ulong)distance * reciprocal) >> shift);
        return (int)(((ulong)fraction + (1 << 23)) >> 24);
    }

    internal void Push(int channel, short value)
    {
        int p = position[channel];
        short[] buffer = history[channel];
        buffer[p] = buffer[p + Taps] = value;
        position[channel] = (p + 1) & (Taps - 1);
    }

    internal short Sample(int channel, int phase)
    {
        ReadOnlySpan<short> input = history[channel].AsSpan(position[channel], Taps);
        ReadOnlySpan<short> kernel = coefficients.AsSpan(phase * Taps, Taps);
        int sum = 0;
        for (int i = 0; i < Taps; i++) sum += input[i] * kernel[i];
        return (short)(sum >> 12);
    }
}
