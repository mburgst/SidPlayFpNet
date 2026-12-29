// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2025-2026 Leandro Nini
// Based on cRSID lightweight RealSID by Hermit (Mihaly Horvath).
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/builders/sidlite-builder/sidlite/SID.h and SID.cpp,
// sl_settings.h and sl_constants.h.

namespace SidPlayFp.SidLite;

/// <summary>
/// One SIDLite chip. Configure its clock and sample rate before the first
/// positive-length Clock call. Register addresses are relative to the SID base.
/// Use one thread per instance. The chip synthesizes mono PCM.
/// </summary>
public sealed class SidLiteChip
{
    internal const int WavePrescale = 8;
    private const int FractionBits = 4;
    private const int MaxStep = 7;

    private readonly byte[] registers = new byte[32];
    private readonly Adsr[] envelopes = new Adsr[3];
    private readonly WaveGenerator generator = new();
    private readonly Filter filter = new();
    private int sampleClockRatio;
    private int sampleCycleCount;

    public SidLiteChip() => Reset();

    public SidModel Model
    {
        get;
        set
        {
            if (value is not (SidModel.Mos6581 or SidModel.Mos8580))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = SidModel.Mos8580;

    /// <summary>Enable volume-register digi separation and SounDemon digi handling.</summary>
    public bool RealSidMode { get; set; } = true;

    /// <summary>Smoothed output level, updated once every 256 samples.</summary>
    public int Level => filter.Level;

    /// <summary>
    /// Select a C64 clock and an output rate of 8,000 to 48,000 Hz. The ratio is
    /// quantized to four fractional bits. Invalid parameters leave the chip unchanged.
    /// </summary>
    public bool SetSamplingParameters(int clockFrequency, int samplingFrequency)
    {
        if (clockFrequency <= 0 || samplingFrequency is < 8000 or > 48000)
            return false;

        long ratio = ((long)clockFrequency << FractionBits) / samplingFrequency;
        // A zero divisor or an overflowing signed sample counter cannot make progress.
        if (ratio is < 1 or > short.MaxValue - (MaxStep << FractionBits))
            return false;

        filter.RebuildCutoffTables(samplingFrequency);
        sampleClockRatio = (int)ratio;
        return true;
    }

    /// <summary>Clear the registers and synthesis state, retaining model and sampling settings.</summary>
    public void Reset()
    {
        sampleCycleCount = 0;
        Array.Clear(registers);
        Array.Clear(envelopes);
        filter.Reset();
        generator.Reset();
    }

    public byte Read(int reg) => reg switch
    {
        0x1b => generator.Osc3,
        0x1c => generator.Env3,
        _ => 0
    };

    public void Write(int reg, byte data)
    {
        if ((uint)reg >= registers.Length)
            throw new ArgumentOutOfRangeException(nameof(reg));
        registers[reg] = data;
    }

    /// <summary>Exact output count for the next block, including pending fractional cycles.</summary>
    public int GetOutputCount(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        if (cycles == 0)
            return 0;
        if (sampleClockRatio == 0)
            throw new InvalidOperationException("Set the SIDLite sampling parameters before clocking the chip.");

        // Upstream emits only when the accumulated clock is strictly greater
        // than the ratio. Use a wide intermediate even for an int.MaxValue block.
        long elapsed = sampleCycleCount + ((long)cycles << FractionBits) - 1;
        long count = elapsed / sampleClockRatio;
        if (sampleClockRatio < (MaxStep << FractionBits))
        {
            // At atypically low clocks the last seven-cycle step can cross
            // multiple boundaries. Only its first sample leaves in this call.
            int lastStep = (cycles - 1) % MaxStep + 1;
            long previous = Math.Max(0, elapsed - (lastStep << FractionBits)) / sampleClockRatio;
            count = Math.Min(count, previous + 1);
        }
        return checked((int)count);
    }

    /// <summary>
    /// Advance the chip and return the number of samples written. Match the upstream
    /// call boundaries when comparing audio, since each call can end with a shorter
    /// ADSR step. A short output span is rejected before the state changes.
    /// </summary>
    public int Clock(int cycles, Span<short> output)
    {
        if (output.Length < GetOutputCount(cycles))
            throw new ArgumentException("Output span is too short for the requested cycles.", nameof(output));

        int written = 0;
        bool is8580 = Model == SidModel.Mos8580;
        while (cycles > 0)
        {
            while (sampleCycleCount <= sampleClockRatio)
            {
                if (cycles == 0)
                    return written;
                int step = Math.Min(MaxStep, cycles);
                sampleCycleCount += step << FractionBits;
                cycles -= step;
                for (int i = 0; i < 3; i++)
                    envelopes[i].Clock(registers, i * 7, step);
            }
            sampleCycleCount -= sampleClockRatio;

            (int routed, int direct) = generator.Clock(registers, envelopes, is8580, RealSidMode, sampleClockRatio);
            int sample = filter.Clock(registers, routed, direct, is8580, RealSidMode);
            output[written++] = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
        }
        return written;
    }
}
