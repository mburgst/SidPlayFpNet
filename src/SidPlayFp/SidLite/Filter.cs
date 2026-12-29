// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2025-2026 Leandro Nini
// Based on cRSID lightweight RealSID by Hermit (Mihaly Horvath).
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/builders/sidlite-builder/sidlite/Filter.h and Filter.cpp.

using System.Collections.Concurrent;

namespace SidPlayFp.SidLite;

internal sealed class Filter
{
    private const int Magnitude = 1 << 12;
    private const int CutoffRange = 1 << 11;
    private const int Attenuation = ((4 * 15 + 26) * 20) / (16 * SidLiteChip.WavePrescale);

    // Cutoff tables depend only on sample rate. Filter state is local to each chip.
    private static readonly ConcurrentDictionary<int, CutoffTables> Cache = new();
    private CutoffTables tables = null!;
    private int previousVolume;
    private int lowPass;
    private int bandPass;
    private byte meterCounter;

    internal int Level { get; private set; }

    internal void Reset()
    {
        lowPass = bandPass = previousVolume = Level = 0;
        meterCounter = 0;
    }

    internal void RebuildCutoffTables(int sampleRate) =>
        tables = Cache.GetOrAdd(sampleRate, static rate => new CutoffTables(rate));

    internal int Clock(byte[] registers, int input, int direct, bool is8580, bool realSid)
    {
        int volumeBand = registers[0x18];
        int resonance = registers[0x17] >> 4;
        int cutoff = (registers[0x16] << 3) + (registers[0x15] & 7);
        if (is8580)
        {
            cutoff = tables.Mos8580[cutoff];
            resonance = Tables.Resonances8580[resonance];
        }
        else
        {
            // The input modulates the 6581's voltage-controlled resistance.
            cutoff = Math.Clamp(cutoff + ((input * 105) >> 16), 0, CutoffRange - 1);
            cutoff = tables.Mos6581[cutoff];
            resonance = Tables.Resonances6581[resonance];
        }

        // Keep signed division here. Right shifts would round negative values down.
        int highPass = input + (bandPass * resonance) / Magnitude + lowPass;
        bandPass -= (highPass * cutoff) / Magnitude;
        lowPass += (bandPass * cutoff) / Magnitude;
        int filtered = 0;
        if ((volumeBand & 0x40) != 0) filtered -= highPass;
        if ((volumeBand & 0x20) != 0) filtered -= bandPass;
        if ((volumeBand & 0x10) != 0) filtered += lowPass;

        int volume = volumeBand & 15;
        int digi = 0;
        if (realSid)
        {
            // Split $D418 into a fast digi signal and a slow master volume.
            int delta = (volume << 12) - previousVolume;
            digi = delta * (16 / SidLiteChip.WavePrescale);
            previousVolume += delta / 1024;
            volume = previousVolume >> 12;
        }

        int output = (direct + filtered) * volume + digi;
        if (++meterCounter == 0)
            Level += ((Math.Abs(output) >> 1) - Level) / 16;
        return output / Attenuation;
    }

    private sealed class CutoffTables
    {
        internal readonly ushort[] Mos8580 = new ushort[CutoffRange];
        internal readonly ushort[] Mos6581 = new ushort[CutoffRange];

        internal CutoffTables(int sampleRate)
        {
            // Both the short pi approximation and integer division are intentional.
            double ratio = -2 * 3.14159 * (12500 / 2048) / sampleRate;
            const double shunt = 1500.0;
            const int threshold = 192;
            const double steepness = 22.0 * (CutoffRange - threshold);
            const double inverseCapacitance = -1_000_000.0 / 0.470;
            for (int i = 0; i < CutoffRange; i++)
            {
                Mos8580[i] = (ushort)((1.0 - Math.Exp((i + 2) * ratio)) * Magnitude);
                double resistance = i <= threshold ? 100_000_000.0 : steepness / (i - threshold);
                double parallel = shunt * resistance / (shunt + resistance);
                Mos6581[i] = (ushort)((1.0 - Math.Exp(inverseCapacitance / parallel / sampleRate)) * Magnitude);
            }
        }
    }
}
