// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

/// <summary>libsidplayfp uses YM3526 or YM3812. The standalone chip also supports Y8950.</summary>
public enum OplModel { Y8950, Ym3526, Ym3812 }

/// <summary>Managed emu8950 synthesis engine. One instance per chip or stream.</summary>
public sealed partial class OplChip
{
    private const int Hat = 14, Snare = 15, Tom = 16, Cymbal = 17;
    private static ReadOnlySpan<sbyte> SlotIndex =>
    [
        0, 2, 4, 1, 3, 5, -1, -1, 6, 8, 10, 7, 9, 11, -1, -1,
        12, 14, 16, 13, 15, 17, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1
    ];

    private OplState state = new();
    private OplRateConverter? converter;
    private OplAdpcm? adpcm;
    private uint inputStep;

    public OplModel Model => state.Model;
    public int SampleRate => state.SampleRate;
    public int ClockFrequency => state.ClockFrequency;
    public Action? Timer1Overflow { get; set; }
    public Action? Timer2Overflow { get; set; }

    public OplChip(OplModel model = OplModel.Ym3812, int sampleRate = 48000, int clockFrequency = 3579545)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(clockFrequency);
        ValidateRate(sampleRate);
        state.ClockFrequency = clockFrequency;
        state.SampleRate = sampleRate;
        SetChipType(model);
        Reset();
    }

    /// <summary>Reset registers, timers and synthesis state. Retain the ADPCM memory.</summary>
    public void Reset()
    {
        // emu8950 resets rhythm mode but preserves the previous AM/PM depth bits.
        state = new OplState
        {
            Model = Model, SampleRate = SampleRate, ClockFrequency = ClockFrequency,
            DeepAmplitude = state.DeepAmplitude, DeepPitch = state.DeepPitch
        };
        state.Registers[4] = 0x18;
        state.Noise = 1;
        foreach (ref var op in state.Slots.AsSpan()) op.Reset();
        Array.Fill(state.Pan, (byte)3);
        Array.Fill(state.Gain, 4096);
        if (adpcm != null) adpcm.Decoder = default;
        ConfigureConverter();
    }

    public void SetChipType(OplModel model)
    {
        if (!Enum.IsDefined(model)) throw new ArgumentOutOfRangeException(nameof(model));
        state.Model = model;
        if (model == OplModel.Y8950)
        {
            adpcm ??= new OplAdpcm();
            adpcm.Decoder = default;
        }
        else adpcm = null;
    }

    private static void ValidateRate(int rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rate, int.MaxValue / 72);
    }

    public void SetRate(int sampleRate)
    {
        ValidateRate(sampleRate);
        state.SampleRate = sampleRate;
        state.OutputTime = 0;
        ConfigureConverter();
    }

    /// <summary>Compatibility with emu8950 1.2.5. OPL_setQuality ignores its argument.</summary>
    public void SetQuality(byte quality) { }

    private void ConfigureConverter()
    {
        inputStep = (uint)SampleRate * 72;
        double inputRate = ClockFrequency / 72.0;
        converter = SampleRate == Math.Floor(inputRate) || SampleRate == Math.Floor(inputRate + 0.5)
            ? null : new OplRateConverter(ClockFrequency, SampleRate);
    }

    /// <summary>Capture the portable chip state. As in emu8950 the FIR history and
    /// external RAM/ROM contents do not form part of a snapshot.</summary>
    public OplState SaveState()
    {
        var copy = state.Copy();
        copy.Decoder = adpcm?.Decoder ?? default;
        return copy;
    }

    /// <summary>Restore on this or another chip. Retain destination memory and reset the FIR history.</summary>
    public void RestoreState(OplState snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        state = snapshot.Copy();
        SetChipType(state.Model);
        if (adpcm != null) adpcm.Decoder = state.Decoder;
        ConfigureConverter();
    }

    /// <summary>Load bytes into the Y8950's 256 KiB RAM or ROM, truncating at the end.</summary>
    public void WriteAdpcmData(bool rom, int start, ReadOnlySpan<byte> data) =>
        adpcm?.Load(rom, start, data);

    /// <summary>Set muted channel bits. Returns the previous mask. Bits 0–8 select
    /// melodic voices, 9–13 hi-hat, cymbal, tom, snare and bass drum, 14 ADPCM.</summary>
    public uint SetMask(uint mask)
    {
        uint old = state.Mask;
        state.Mask = mask;
        return old;
    }

    public uint ToggleMask(uint mask) => SetMask(state.Mask ^ mask);

    /// <summary>Bit 0 enables right and bit 1 enables left in stereo synthesis.</summary>
    public void SetPan(int channel, byte pan) => state.Pan[channel & 15] = pan;

    public void SetPanFine(int channel, float left, float right)
    {
        int i = (channel & 15) * 2;
        state.Gain[i] = (int)Math.Floor(left * 4096.0 + 0.5);
        state.Gain[i + 1] = (int)Math.Floor(right * 4096.0 + 0.5);
    }

    /// <summary>Even ports select the address, odd ports write the selected register.</summary>
    public void WriteIO(int port, byte data)
    {
        if ((port & 1) == 0) state.Address = data;
        else WriteRegister(state.Address, data);
    }

    public byte ReadIO() => state.Registers[state.Address];

    public byte ReadStatus()
    {
        int status = (state.Status | (adpcm?.Status ?? 0)) & ~(state.Registers[4] & 0x78);
        return (byte)((status & 0x78) != 0 ? status | 0x80 : status & 0x7f);
    }

    public void WriteRegister(int reg, byte data)
    {
        reg &= 255;
        byte[] regs = state.Registers;
        if (reg == 4 && (data & 0x80) != 0)
        {
            state.Status = 0;
            regs[4] &= 0x7f;
            if (adpcm != null) adpcm.Decoder.Status = 0;
            return;
        }

        regs[reg] = data;
        switch (reg)
        {
            case 4:
                if ((data & 1) != 0) state.Timer1 = regs[2] << 2;
                if ((data & 2) != 0) state.Timer2 = regs[3] << 4;
                break;
            case >= 7 and <= 0x12:
                adpcm?.Write(reg, data);
                break;
            case >= 0x20 and < 0xa0 or >= 0xe0:
                if (reg >= 0xe0 && (Model != OplModel.Ym3812 || (regs[1] & 32) == 0)) break;
                int index = SlotIndex[reg & 31];
                if (index >= 0) state.Slots[index].Write(reg & 0xe0, data);
                break;
            case >= 0xa0 and <= 0xa8 or >= 0xb0 and <= 0xb8:
                int ch = reg & 15;
                int high = regs[0xb0 + ch];
                int fnum = regs[0xa0 + ch] | ((high & 3) << 8);
                int block = (high >> 2) & 7;
                state.Slots[2 * ch].SetPitch(fnum, block);
                state.Slots[2 * ch + 1].SetPitch(fnum, block);
                if (reg >= 0xb0) UpdateKeys();
                break;
            case 0xbd:
                state.Slots[Hat].KeepPhase = state.Slots[Cymbal].KeepPhase = (data & 32) != 0;
                UpdateKeys();
                state.DeepAmplitude = (data & 128) != 0;
                state.DeepPitch = (data & 64) != 0;
                break;
            case >= 0xc0 and <= 0xc8:
                state.Slots[(reg & 15) * 2].Feedback = (data >> 1) & 7;
                break;
        }
    }

    private void UpdateKeys()
    {
        byte[] regs = state.Registers;
        int keys = (regs[8] & 128) != 0 && state.CsmPulse ? 0x3ffff : 0;
        for (int ch = 0; ch < 9; ch++)
            if ((regs[0xb0 + ch] & 32) != 0) keys |= 3 << (ch * 2);

        int rhythm = regs[0xbd];
        if ((rhythm & 32) != 0)
        {
            if ((rhythm & 16) != 0) keys |= 3 << 12;
            if ((rhythm & 1) != 0) keys |= 1 << Hat;
            if ((rhythm & 8) != 0) keys |= 1 << Snare;
            if ((rhythm & 4) != 0) keys |= 1 << Tom;
            if ((rhythm & 2) != 0) keys |= 1 << Cymbal;
        }
        int changed = keys ^ state.Keys;
        for (int index = 0; changed != 0; changed >>= 1, index++)
            if ((changed & 1) != 0)
                state.Slots[index].Key((keys & (1 << index)) != 0, (regs[8] & 64) != 0);
        state.Keys = keys;
    }
}

/// <summary>Opaque, reusable OPL snapshot. See OplChip.SaveState.</summary>
public sealed class OplState
{
    internal OplState() { }

    internal OplModel Model;
    internal int SampleRate, ClockFrequency;
    internal uint OutputTime, Mask;
    internal int Address, Timer1, Timer2, Status, Keys, Noise, PitchPhase;
    internal uint AmplitudePhase;
    internal ushort EnvelopeCounter;
    internal bool CsmPulse, DeepAmplitude, DeepPitch;
    internal short Left, Right;
    internal OplAdpcm.State Decoder;
    internal byte[] Registers = new byte[256], Pan = new byte[16];
    internal int[] Gain = new int[32];
    internal short[] Output = new short[15];
    internal OplOperator[] Slots = new OplOperator[18];

    internal OplState Copy()
    {
        var result = (OplState)MemberwiseClone();
        result.Registers = (byte[])Registers.Clone();
        result.Pan = (byte[])Pan.Clone();
        result.Gain = (int[])Gain.Clone();
        result.Output = (short[])Output.Clone();
        result.Slots = (OplOperator[])Slots.Clone();
        return result;
    }
}
