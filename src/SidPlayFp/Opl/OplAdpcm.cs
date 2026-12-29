// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

/// <summary>Y8950 Delta-T decoder. Addresses in the playback pipeline count nibbles.</summary>
internal sealed class OplAdpcm
{
    private const int Capacity = 256 * 1024;
    private readonly byte[][] memory = [new byte[Capacity], new byte[Capacity]];
    internal struct State
    {
        internal int Start, Stop, Position, Fraction, Delta, Difference;
        internal int Current, Previous;
        internal int Status;
        internal byte Control, Mode, Data, Level;
        internal ushort StartRegister, StopRegister;
        internal bool Playing;
        internal readonly int AddressMask => (Mode & 2) != 0 ? 0x1ffff : 0x7ffff;
    }

    internal State Decoder;
    internal int Status => Decoder.Status | 8;
    private byte[] Wave => memory[Decoder.Mode & 1];

    internal void Load(bool rom, int start, ReadOnlySpan<byte> data)
    {
        if ((uint)start >= Capacity) return;
        data[..Math.Min(Capacity - start, data.Length)].CopyTo(memory[rom ? 1 : 0].AsSpan(start));
    }

    // Re-selecting Y8950 resets the decoder registers independently of the OPL.
    private static int WriteByte(int word, int index, byte value) =>
        index == 0 ? (word & 0xff00) | value : (word & 0xff) | (value << 8);

    internal void Write(int reg, byte value)
    {
        ref var state = ref Decoder;
        int shift = (state.Mode & 3) == 0 ? 2 : 5;
        switch (reg)
        {
            case 7:
                // Busy follows the written START bit, even on reset and end-of-sample.
                state.Status = (state.Status & ~1) | (value >> 7);
                state.Playing = (value & 0x81) == 0x80;
                if ((value & 1) != 0) break;
                if (state.Playing)
                {
                    state.Position = state.Start & state.AddressMask;
                    state.Fraction = state.Current = state.Previous = 0;
                    state.Difference = 127;
                }
                state.Control = value;
                break;
            case 8: state.Mode = value; break;
            case 9 or 10:
                state.StartRegister = (ushort)WriteByte(state.StartRegister, reg - 9, value);
                state.Start = state.StartRegister << (shift + 1);
                break;
            case 11 or 12:
                state.StopRegister = (ushort)WriteByte(state.StopRegister, reg - 11, value);
                state.Stop = (((state.StopRegister + 1) << shift) - 1) << 1;
                break;
            case 15:
                state.Data = value;
                if ((state.Control & 0x60) == 0x60)
                {
                    Wave[state.Position >> 1] = value;
                    state.Position = (state.Position + 2) & state.AddressMask;
                }
                break;
            case 16 or 17:
                state.Delta = WriteByte(state.Delta, reg - 16, value);
                break;
            case 18: state.Level = value; break;
        }
    }

    internal short Calculate()
    {
        ref var state = ref Decoder;
        if (!state.Playing || (state.Control & 8) != 0) return 0;
        state.Fraction += state.Delta;
        if (state.Fraction >= 65536)
        {
            state.Fraction &= 65535;
            state.Position = (state.Position + 1) & state.AddressMask;
            if (state.Position == (state.Stop & state.AddressMask))
            {
                if ((state.Control & 16) != 0) state.Position = state.Start & state.AddressMask;
                else
                {
                    state.Playing = false;
                    state.Status |= 16;
                }
            }
            else state.Data = Wave[state.Position >> 1];

            // Scaling factors from Tatsuyuki Satoh's ymdelta.c, via emuadpcm.c.
            ReadOnlySpan<byte> factor = [57, 57, 57, 57, 77, 102, 128, 153];
            int value = (state.Position & 1) != 0 ? state.Data & 15 : state.Data >> 4;
            int increment = (state.Difference * (2 * (value & 7) + 1)) >> 3;
            state.Previous = state.Current;
            state.Current = Math.Clamp(state.Current + ((value & 8) != 0 ? -increment : increment),
                short.MinValue, short.MaxValue);
            state.Difference = Math.Clamp((state.Difference * factor[value & 7]) >> 6, 127, 0x5fff);
        }
        return (short)(((state.Current + state.Previous) * state.Level) >> 13);
    }
}
