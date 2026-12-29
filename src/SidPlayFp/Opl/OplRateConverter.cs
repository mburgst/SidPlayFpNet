// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

/// <summary>emu8950's signed 16-bit, 16-tap Blackman-windowed sinc converter.
/// Standalone reads use the original shared 32-bit fractional timer.
/// OplChip derives its output phase from the chip clock instead.</summary>
public sealed class OplRateConverter
{
    private const int Taps = 16;
    private const int Phases = 256;
    private readonly short[] coefficients = new short[(Phases + 1) * Taps];
    private readonly short[][] history;
    private readonly int[] position;
    private readonly uint timerStep;
    private uint timer;
    private readonly uint reciprocal;
    private readonly int shift;
    private readonly uint inputStep;

    internal OplRateConverter(int clock, int rate) : this(clock / 72.0, rate, 2)
    {
        inputStep = (uint)rate * 72;
        // Largest shift with a 32-bit reciprocal. Match the fixed-point
        // rounding of the upstream phase calculation even on long streams.
        int bits = 32;
        while (((1UL << (bits + 1)) - 1) / inputStep < uint.MaxValue) bits++;
        reciprocal = (uint)(((1UL << bits) - 1) / inputStep + 1);
        shift = bits - 32;
    }

    /// <summary>Input and output rates are in Hz. All channels start at phase zero.</summary>
    public OplRateConverter(double inputRate, double outputRate, int channels)
    {
        if (!(inputRate > 0) || !double.IsFinite(inputRate)) throw new ArgumentOutOfRangeException(nameof(inputRate));
        if (!(outputRate > 0) || !double.IsFinite(outputRate)) throw new ArgumentOutOfRangeException(nameof(outputRate));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        double ratio = inputRate / outputRate;
        if (!double.IsFinite(ratio) || ratio == 0) throw new ArgumentOutOfRangeException(nameof(outputRate));
        timerStep = (uint)((ratio - Math.Floor(ratio)) * 4294967296.0);
        history = new short[channels][];
        position = new int[channels];
        for (int i = 0; i < channels; ++i) history[i] = new short[2 * Taps];
        double scale = Math.Max(1, ratio);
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

    public int Channels => history.Length;

    /// <summary>Clear the fractional timer and every channel's FIR delay line.</summary>
    public void Reset()
    {
        timer = 0;
        Array.Clear(position);
        foreach (var channel in history) Array.Clear(channel);
    }

    /// <summary>Append a single input sample to a zero-based channel.</summary>
    public void PutData(int channel, short value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)channel, (uint)Channels, nameof(channel));
        Push(channel, value);
    }

    /// <summary>Each read advances the shared timer once, even across channels.
    /// Schedule the number of reads in proportion to outputRate / inputRate.</summary>
    public short GetData(int channel)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)channel, (uint)Channels, nameof(channel));
        timer = unchecked(timer + timerStep);
        return Sample(channel, (int)(((ulong)timer + (1 << 23)) >> 24));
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
