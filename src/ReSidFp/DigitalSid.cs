// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 1999, 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: Managed port of the digital path of libresidfp 1.3.1, SID.h/.cpp,
// Voice.h and residfp/residfp_defs.h. No analog filter or sampling stage here.

namespace ReSidFp;

public enum ChipModel { Mos6581, Csg8580 }
public enum CombinedWaveforms { Average, Weak, Strong }

/// <summary>
/// A single digital SID. Use offsets 0x00–0x1f relative to the chip base.
/// Advance by SID clock cycles between register accesses. Keep each instance
/// on one thread. Independent chips may be clocked in parallel.
/// </summary>
public sealed class DigitalSid
{
    private WaveformGenerator[] waves = [new(), new(), new()];
    private EnvelopeGenerator[] envelopes = [new(), new(), new()];
    private int nextSync;
    private byte bus;
    private int busTtl;
    private byte paddleX = 0xff;
    private byte paddleY = 0xff;

    private int BusLifetime => Model == ChipModel.Mos6581 ? 0x1d00 : 0xa2000;

    public DigitalSid(ChipModel model = ChipModel.Csg8580)
    {
        ConnectVoices();
        Model = model;
        Reset();
    }

    private void ConnectVoices()
    {
        for (int i = 0; i < 3; i++)
            waves[i].SetOtherWaveforms(waves[(i + 2) % 3], waves[(i + 1) % 3]);
    }

    internal DigitalSid Copy()
    {
        // Preserve the remaining sync countdown, bus lifetime and latched register values.
        // Reapplying settings or resetting the chip would disturb the running pipelines.
        var copy = (DigitalSid)MemberwiseClone();
        copy.waves = Array.ConvertAll(waves, static wave => wave.CopyDetached());
        copy.envelopes = Array.ConvertAll(envelopes, static envelope => envelope.Copy());
        copy.ConnectVoices();
        return copy;
    }

    /// <summary>Switch the waveform model without resetting the running oscillators.</summary>
    public ChipModel Model
    {
        get;
        set
        {
            short[][] pulldown = WaveformCalculator.GetPulldownTable(value, WaveformStrength);
            foreach (var wave in waves)
            {
                wave.SetModel(value == ChipModel.Mos6581);
                wave.SetWaveformModels(WaveformCalculator.WaveTable);
                wave.SetPulldownModels(pulldown);
            }
            field = value;
        }
    }

    public CombinedWaveforms WaveformStrength
    {
        get;
        set
        {
            short[][] pulldown = WaveformCalculator.GetPulldownTable(Model, value);
            foreach (var wave in waves)
                wave.SetPulldownModels(pulldown);
            field = value;
        }
    }

    /// <summary>Use the stronger 6581 pulse+saw response. Reset clears this switch.</summary>
    public bool StrongPulseSaw
    {
        get;
        set
        {
            foreach (var wave in waves)
                wave.SetStrongPS(value);
            field = value;
        }
    }

    /// <summary>Hardware reset preserves oscillator phase. Construct a new chip for power-on state.</summary>
    public void Reset()
    {
        for (int i = 0; i < 3; i++)
        {
            waves[i].Reset();
            envelopes[i].Reset();
        }
        StrongPulseSaw = false;
        bus = 0;
        busTtl = 0;
        ScheduleSync();
    }

    public void SetPaddle(byte x, byte y) => (paddleX, paddleY) = (x, y);

    internal void Transfer(NativeState state)
    {
        state.Field(0, ref busTtl);
        state.Field(4, ref nextSync);
        state.Field(32, ref bus);
        state.Field(33, ref paddleX);
        state.Field(34, ref paddleY);
        if (state.Reading) NativeState.Require(nextSync > 0 && busTtl is >= 0 and <= 0xa2000);
        for (int i = 0; i < 3; i++)
        {
            bool strong = waves[i].Transfer(state, i);
            if (state.Reading)
            {
                if (i == 0) StrongPulseSaw = strong;
                else NativeState.Require(strong == StrongPulseSaw);
            }
            envelopes[i].Transfer(state, i);
        }
    }

    /// <summary>Observe a register without driving the data bus.</summary>
    public byte Peek(int offset) => offset switch
    {
        0x19 => paddleX,
        0x1a => paddleY,
        0x1b => waves[2].ReadOsc(),
        0x1c => envelopes[2].ReadEnv(),
        _ => bus
    };

    /// <summary>Read the chip. Reads of write-only registers shorten the bus lifetime.</summary>
    public byte Read(int offset)
    {
        if (offset is >= 0x19 and <= 0x1c)
        {
            bus = Peek(offset);
            busTtl = BusLifetime;
        }
        else
        {
            busTtl /= 2;
        }
        return bus;
    }

    /// <summary>Filter and volume writes affect only the bus in the digital path.</summary>
    public void Write(int offset, byte value)
    {
        bus = value;
        busTtl = BusLifetime;
        if ((uint)offset < 21)
        {
            int voice = offset / 7;
            var wave = waves[voice];
            var env = envelopes[voice];
            switch (offset % 7)
            {
                case 0: wave.WriteFreqLo(value); break;
                case 1: wave.WriteFreqHi(value); break;
                case 2: wave.WritePwLo(value); break;
                case 3: wave.WritePwHi(value); break;
                case 4:
                    wave.WriteControlReg(value);
                    env.WriteControlReg(value);
                    break;
                case 5: env.WriteAttackDecay(value); break;
                case 6: env.WriteSustainRelease(value); break;
            }
        }
        ScheduleSync();
    }

    private void ScheduleSync()
    {
        nextSync = int.MaxValue;
        foreach (var wave in waves)
        {
            uint frequency = wave.ReadFreq();
            if (frequency == 0 || wave.ReadTest() || !wave.ReadFollowingVoiceSync())
                continue;
            uint remaining = unchecked(0x7f_ffffu - wave.ReadAccumulator()) & 0xff_ffff;
            nextSync = Math.Min(nextSync, (int)(remaining / frequency) + 1);
        }
    }

    /// <summary>Advance all three oscillators and envelopes without producing audio.</summary>
    public void ClockDigital(int cycles) => Advance(cycles, false, null, default, false, out _);

    /// <summary>Advance only state needed by OSC3 and ENV3. Skips envelopes 1 and 2.</summary>
    public void ClockSilent(int cycles) => Advance(cycles, true, null, default, false, out _);

    // Both clock overloads share the same sync boundaries. No bus access occurs
    // inside a block, so bus aging can use the actual number of elapsed cycles.
    internal int Advance(int cycles, bool silent, Sid? audio, Span<short> samples, bool fill, out int produced)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        int elapsed = 0;
        produced = 0;

        // All three oscillators advance before any output is evaluated. Sampling
        // changes internal state even if the caller never reads the waveform.
        var w0 = waves[0];
        var w1 = waves[1];
        var w2 = waves[2];
        var e0 = envelopes[0];
        var e1 = envelopes[1];
        var e2 = envelopes[2];
        while (elapsed < cycles)
        {
            int block = Math.Min(nextSync, cycles - elapsed);
            for (int i = 0; i < block; i++)
            {
                w0.Clock();
                w1.Clock();
                w2.Clock();
                if (!silent)
                {
                    e0.Clock();
                    e1.Clock();
                }
                e2.Clock();
                uint wav0 = w0.Output();
                uint wav1 = w1.Output();
                uint wav2 = w2.Output();
                if (audio is not null && audio.Sample(wav0, wav1, wav2,
                    e0.Output(), e1.Output(), e2.Output(), out short sample))
                {
                    samples[produced++] = sample;
                    if (fill && produced == samples.Length)
                    {
                        block = i + 1;
                        break;
                    }
                }
            }
            elapsed += block;
            nextSync -= block;
            if (nextSync == 0)
            {
                w0.Synchronize();
                w1.Synchronize();
                w2.Synchronize();
                ScheduleSync();
            }
            if (fill && produced == samples.Length)
                break;
        }
        if (busTtl != 0 && (busTtl -= elapsed) <= 0)
        {
            busTtl = 0;
            bus = 0;
        }
        return elapsed;
    }
}
