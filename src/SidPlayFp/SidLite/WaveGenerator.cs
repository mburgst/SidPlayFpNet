// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2025-2026 Leandro Nini
// Based on cRSID lightweight RealSID by Hermit (Mihaly Horvath).
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/builders/sidlite-builder/sidlite/WavGen.h and WavGen.cpp.

namespace SidPlayFp.SidLite;

/// <summary>Three sample-rate oscillators with 24.4 fixed-point phases.</summary>
internal sealed class WaveGenerator
{
    private const int PhaseMask = 0x0fff_ffff;
    private const int PhaseMsb = 0x0800_0000;
    private const int NoiseClock = 0x0100_0000;
    private const int WaveMax = 0xffff;
    private const int NoiseMask = 0x100000 | 0x40000 | 0x4000 | 0x800 | 0x200 | 0x20 | 0x04 | 0x01;

    private struct Voice
    {
        internal int Phase;
        internal int Noise;
        internal int PreviousWave;
        internal int CombinedData;
        internal int SuppressCarrier;
    }

    private readonly Voice[] voices = new Voice[3];
    private int ringSourceMsb;
    private bool syncSourceRise;

    internal byte Osc3 { get; private set; }
    internal byte Env3 { get; private set; }

    internal void Reset()
    {
        // Upstream clears per-voice history, retaining the shared ring/sync
        // source and OSC3/ENV3 latches. They start at zero on a new chip.
        for (int i = 0; i < voices.Length; i++)
            voices[i] = new Voice { Noise = 0x7fffff };
    }

    internal (int Routed, int Direct) Clock(byte[] registers, Adsr[] envelopes, bool is8580, bool realSid, int ratio)
    {
        int routed = 0;
        int direct = 0;
        int routes = registers[0x17];
        int volumeBand = registers[0x18];
        for (int channel = 0; channel < 3; channel++)
        {
            ref Voice voice = ref voices[channel];
            int offset = channel * 7;
            int pitch = registers[offset + 1];
            int step = ((pitch << 8) | registers[offset]) * ratio;
            int width = ((registers[offset + 3] & 15) << 8) | registers[offset + 2];
            int control = registers[offset + 4];
            bool test = (control & 8) != 0;
            int previous = voice.Phase;
            int phase = test || ((control & 2) != 0 && syncSourceRise)
                ? 0 : (previous + step) & PhaseMask;
            voice.Phase = phase;
            int msb = phase & PhaseMsb;
            syncSourceRise = msb > (previous & PhaseMsb);

            int index = phase >> 16;
            int modulated = phase ^ ((control & 4) != 0 ? ringSourceMsb : 0);
            int wave;
            switch (control & 0xf0)
            {
                case 0x80:
                    if (ShiftNoise(phase, previous, step))
                    {
                        int feedback = ((voice.Noise >> 22) ^ (voice.Noise >> 17)) & 1;
                        voice.Noise = ((voice.Noise << 1) | feedback | (test ? 1 : 0)) & 0x7fffff;
                    }
                    wave = NoiseOutput(voice.Noise);
                    break;
                case 0x40:
                    wave = test ? WaveMax : Pulse(phase, step, width << 4);
                    break;
                case 0x70:
                    wave = index >= width || test
                        ? Combined(ref voice, Tables.PulseSawTriangle, index, pitch, is8580) : 0;
                    break;
                case 0x60:
                    // Pulse+saw does not bypass the pulse comparator on TEST.
                    wave = index >= width
                        ? Combined(ref voice, Tables.PulseSawtooth, index, pitch, is8580) : 0;
                    break;
                case 0x50:
                    // Pulse+triangle uses the entire modulated index on both models.
                    wave = index >= width || test
                        ? Combined(ref voice, Tables.PulseTriangle, modulated >> 16, pitch, fullRange: true) : 0;
                    break;
                case 0x30:
                    wave = Combined(ref voice, Tables.SawTriangle, index, pitch, is8580);
                    break;
                case 0x20:
                    wave = Saw(phase, step);
                    break;
                case 0x10:
                    if (realSid && voice.SuppressCarrier > 0)
                    {
                        wave = voice.PreviousWave;
                        voice.SuppressCarrier--;
                    }
                    else
                    {
                        wave = (modulated ^ ((modulated & PhaseMsb) != 0 ? PhaseMask : 0)) >> 11;
                    }
                    break;
                case 0:
                    // SounDemon digis use FREQ HI while seeking with control $01.
                    if (realSid && control == 1)
                    {
                        wave = pitch << 8;
                        voice.SuppressCarrier = 2;
                    }
                    else
                    {
                        wave = voice.PreviousWave;
                    }
                    break;
                default:
                    // Combined noise feeds zeros back into the tapped bits.
                    if (!ShiftNoise(phase, previous, step) && !test)
                        voice.Noise &= ~NoiseMask;
                    else
                        voice.Noise = ((voice.Noise << 1) | (test ? 1 : 0)) & 0x7fffff;
                    wave = 0;
                    break;
            }

            voice.PreviousWave = wave & WaveMax;
            ringSourceMsb = msb ^ PhaseMsb;

            byte level = envelopes[channel].Counter;
            int envelope = is8580 ? level : Tables.EnvelopeDac6581[level];
            int signal = (voice.PreviousWave - 0x8000) * envelope / (256 * SidLiteChip.WavePrescale);
            if ((routes & (1 << channel)) != 0)
                routed += signal;
            else if (channel != 2 || (volumeBand & 0x80) == 0)
                direct += signal;
        }

        Osc3 = (byte)(voices[2].PreviousWave >> 8);
        Env3 = envelopes[2].Counter;
        return (routed, direct);
    }

    private static bool ShiftNoise(int phase, int previous, int step) =>
        ((phase ^ previous) & NoiseClock) != 0 || step >= NoiseClock;

    private static int NoiseOutput(int state) =>
        ((state & 0x100000) >> 5) |
        ((state & 0x040000) >> 4) |
        ((state & 0x004000) >> 1) |
        ((state & 0x000800) << 1) |
        ((state & 0x000200) << 2) |
        ((state & 0x000020) << 5) |
        ((state & 0x000004) << 7) |
        ((state & 0x000001) << 8);

    private static int Combined(ref Voice voice, ReadOnlySpan<byte> table, int index, int pitch, bool fullRange)
    {
        if (!fullRange)
            index &= 0x7ff;
        int weight = 0x7777 + 0x8888 / Math.Max(1, pitch);
        voice.CombinedData = (table[index] * weight + voice.CombinedData * (0xffff - weight)) >> 16;
        return voice.CombinedData << 8;
    }

    private static int Pulse(int phase, int step, int width)
    {
        // Clamp very narrow pulses before interpolating each edge. The native
        // implementation tests the signed low 32 bits of each product.
        unchecked
        {
            int limit = step >> 13;
            if (width > 0 && width < limit)
                width = limit;
            width = Math.Min(width, limit ^ WaveMax);
            int position = phase >> 12;
            int steepness = step >= 4096 ? PhaseMask / step : WaveMax;
            if (position < width)
            {
                int peak = Math.Min(WaveMax, (WaveMax - width) * steepness);
                return Math.Max(0, peak - (width - position) * steepness);
            }
            else
            {
                int peak = Math.Min(WaveMax, width * steepness);
                int falling = (WaveMax - position) * steepness - peak;
                return falling >= 0 ? WaveMax : falling;
            }
        }
    }

    private static int Saw(int phase, int step)
    {
        // The native saw ramp uses unsigned 32-bit multiplication and shifts.
        uint output = (uint)phase >> 12;
        uint steepness = (uint)Math.Max(1, (step >> 4) / 288);
        output += (output * steepness) >> 16;
        if (output > WaveMax)
            output = WaveMax - (((output - 65536) << 16) / steepness);
        return (int)output;
    }
}
