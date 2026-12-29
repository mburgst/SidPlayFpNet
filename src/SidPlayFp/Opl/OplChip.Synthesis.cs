// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

public sealed partial class OplChip
{
    private void AdvanceTimers()
    {
        byte[] regs = state.Registers;
        bool csm = (regs[8] & 128) != 0;
        if (csm && state.CsmPulse)
        {
            state.CsmPulse = false;
            UpdateKeys();
        }
        if ((regs[4] & 1) != 0 && ++state.Timer1 >= 1024)
        {
            state.Status |= 0x40;
            if (csm)
            {
                state.CsmPulse = true;
                UpdateKeys();
            }
            Timer1Overflow?.Invoke();
            state.Timer1 = regs[2] << 2;
        }
        if ((regs[4] & 2) != 0 && ++state.Timer2 >= 4096)
        {
            state.Status |= 0x20;
            Timer2Overflow?.Invoke();
            state.Timer2 = regs[3] << 4;
        }
    }

    private int AdvanceModulation(int flags)
    {
        if ((flags & 2) != 0)
        {
            state.PitchPhase = 0;
            state.AmplitudePhase = 0;
        }
        else
        {
            bool fast = (flags & 8) != 0;
            state.PitchPhase = (state.PitchPhase + (fast ? 512 << 10 : 512)) & 0x3fffff;
            state.AmplitudePhase += fast ? 64u : 1u;
        }
        // 210-step tremolo. Three steps at the peak and seven at the final zero.
        int i = (int)((state.AmplitudePhase >> 6) % 210);
        int level = (i <= 105 ? i : 210 - i) >> 3;
        return state.DeepAmplitude ? level : level >> 2;
    }

    private void AdvanceNoise(int cycles)
    {
        int value = state.Noise;
        for (int i = 0; i < cycles; i++)
        {
            if ((value & 1) != 0) value ^= 0x800200;
            value >>= 1;
        }
        state.Noise = value;
    }

    private int Fm(int channel, int amplitude, bool bassDrum = false)
    {
        int modulator = state.Slots[channel * 2].Output(0, amplitude);
        ref var carrier = ref state.Slots[channel * 2 + 1];
        if ((state.Registers[0xc0 + channel] & 1) == 0)
            return carrier.Output(modulator & ~1, amplitude);
        // In additive rhythm mode the bass drum modulator runs without reaching the mix.
        return carrier.Output(0, amplitude) + (bassDrum ? 0 : modulator);
    }

    private void Advance()
    {
        AdvanceTimers();
        int flags = state.Registers[1];
        int amplitude = AdvanceModulation(flags);
        var slots = state.Slots;
        int hat = slots[Hat].Phase, cymbal = slots[Cymbal].Phase;
        bool shortNoise = ((((hat >> 2) ^ (hat >> 7)) | ((hat >> 3) ^ (cymbal >> 5)) |
                           ((cymbal >> 3) ^ (cymbal >> 5))) & 1) != 0;

        state.EnvelopeCounter++;
        bool noteSelect = (state.Registers[8] & 64) != 0;
        foreach (ref var op in slots.AsSpan())
            op.Advance(state.EnvelopeCounter, state.PitchPhase, state.DeepPitch, noteSelect, flags);

        // Masked and inactive slots retain their last output in the reference mixer.
        short[] output = state.Output;
        uint mask = state.Mask;
        bool rhythm = (state.Registers[0xbd] & 32) != 0;
        for (int i = 0; i < (rhythm ? 6 : 9); i++)
            if ((mask & (1u << i)) == 0) output[i] = (short)(-Fm(i, amplitude) >> 1);

        if (rhythm && (mask & (1 << 13)) == 0) output[9] = (short)Fm(6, amplitude, true);
        AdvanceNoise(14);
        if (rhythm)
        {
            bool noise = (state.Noise & 1) != 0;
            if ((mask & (1 << 9)) == 0)
            {
                int angle = shortNoise ? (noise ? 0x2d0 : 0x234) : (noise ? 0x34 : 0xd0);
                output[10] = (short)slots[Hat].Linear(angle);
            }
            if ((mask & (1 << 12)) == 0)
            {
                int angle = (slots[Hat].Phase & 256) != 0 ? (noise ? 0x300 : 0x200) : (noise ? 0 : 0x100);
                output[11] = (short)slots[Snare].Linear(angle);
            }
        }
        AdvanceNoise(2);
        if (rhythm)
        {
            if ((mask & (1 << 11)) == 0) output[12] = (short)slots[Tom].Linear(slots[Tom].Phase);
            if ((mask & (1 << 10)) == 0) output[13] = (short)slots[Cymbal].Linear(shortNoise ? 0x300 : 0x100);
        }
        AdvanceNoise(2);
        if (adpcm != null && (mask & (1 << 14)) == 0) output[14] = adpcm.Calculate(state.Registers[0x12]);
    }

    /// <summary>Render the next mono sample. This is the path used by the C64 expansion.</summary>
    public short Calculate()
    {
        while (state.OutputTime < ClockFrequency)
        {
            state.OutputTime += inputStep;
            Advance();
            int sum = 0;
            foreach (short value in state.Output) sum += value;
            if (converter == null) state.Left = (short)sum;
            else converter.Push(0, (short)sum);
        }
        state.OutputTime -= (uint)ClockFrequency;
        if (converter != null) state.Left = converter.Sample(0, converter.Phase(state.OutputTime));
        return state.Left;
    }

    public void Render(Span<short> destination)
    {
        foreach (ref short sample in destination) sample = Calculate();
    }

    /// <summary>Use the standalone chip's per-channel pan and 4.12 fixed-point gains.</summary>
    public (short Left, short Right) CalculateStereo()
    {
        while (state.OutputTime < ClockFrequency)
        {
            state.OutputTime += inputStep;
            Advance();
            int left = 0, right = 0;
            for (int i = 0; i < state.Output.Length; i++)
            {
                int value = state.Output[i];
                if ((state.Pan[i] & 2) != 0) left += value * state.Gain[2 * i] / 4096;
                if ((state.Pan[i] & 1) != 0) right += value * state.Gain[2 * i + 1] / 4096;
            }
            state.Left = (short)left;
            state.Right = (short)right;
            converter?.Push(0, state.Left);
            converter?.Push(1, state.Right);
        }
        state.OutputTime -= (uint)ClockFrequency;
        if (converter == null) return (state.Left, state.Right);
        int phase = converter.Phase(state.OutputTime);
        return (converter.Sample(0, phase), converter.Sample(1, phase));
    }
}
