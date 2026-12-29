// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/CPU/mos6510.cpp.

using static SidPlayFp.C64.CpuCycle;

namespace SidPlayFp.C64;

internal sealed partial class Mos6510
{
    private void Compare(byte value)
    {
        flags.SetNZ((byte)(value - data));
        flags.C = value >= data;
    }

    private void AddWithCarry()
    {
        int carry = flags.C ? 1 : 0;
        int sum = a + data + carry;
        if (!flags.D)
        {
            flags.C = sum > 0xff;
            flags.V = ((sum ^ a) & ~(a ^ data) & 0x80) != 0;
            flags.SetNZ(a = (byte)sum);
            return;
        }

        // The NMOS decimal path tests Z on the binary sum. N and V see the
        // carry from the corrected low digit, before high-digit correction.
        int low = (a & 0x0f) + (data & 0x0f) + carry;
        int high = (a & 0xf0) + (data & 0xf0);
        if (low > 9)
            low += 6;
        if (low > 0x0f)
            high += 0x10;
        flags.Z = (byte)sum == 0;
        flags.N = (high & 0x80) != 0;
        flags.V = ((high ^ a) & ~(a ^ data) & 0x80) != 0;
        if (high > 0x90)
            high += 0x60;
        flags.C = high > 0xff;
        a = (byte)(high | (low & 0x0f));
    }

    private void SubtractWithCarry()
    {
        int borrow = flags.C ? 0 : 1;
        int difference = a - data - borrow;
        flags.C = difference >= 0;
        flags.V = ((difference ^ a) & (a ^ data) & 0x80) != 0;
        flags.SetNZ((byte)difference);
        if (!flags.D)
        {
            a = (byte)difference;
            return;
        }

        // SBC derives every flag from the uncorrected binary operation.
        int low = (a & 0x0f) - (data & 0x0f) - borrow;
        int high = (a & 0xf0) - (data & 0xf0);
        if ((low & 0x10) != 0)
        {
            low -= 6;
            high -= 0x10;
        }
        if ((high & 0x100) != 0)
            high -= 0x60;
        a = (byte)(high | (low & 0x0f));
    }

    private byte ShiftLeft(byte value)
    {
        flags.C = (value & 0x80) != 0;
        return (byte)(value << 1);
    }

    private byte ShiftRight(byte value)
    {
        flags.C = (value & 1) != 0;
        return (byte)(value >> 1);
    }

    private byte RotateLeft(byte value)
    {
        int carry = flags.C ? 1 : 0;
        return (byte)(ShiftLeft(value) | carry);
    }

    private byte RotateRight(byte value)
    {
        int carry = flags.C ? 0x80 : 0;
        return (byte)(ShiftRight(value) | carry);
    }

    private void AndRotateRight()
    {
        // ARR has its own carry and decimal correction rules.
        int masked = data & a;
        a = (byte)((masked >> 1) | (flags.C ? 0x80 : 0));
        flags.SetNZ(a);
        if (flags.D)
        {
            flags.V = ((masked ^ a) & 0x40) != 0;
            if ((masked & 0x0f) + (masked & 1) > 5)
                a = (byte)((a & 0xf0) | ((a + 6) & 0x0f));
            flags.C = ((masked + (masked & 0x10)) & 0x1f0) > 0x50;
            if (flags.C)
                a += 0x60;
        }
        else
        {
            flags.C = (a & 0x40) != 0;
            flags.V = ((a ^ (a << 1)) & 0x40) != 0;
        }
    }

    private void Modify(CpuCycle step)
    {
        bus.Write(address, data);
        switch (step)
        {
            case Asl: flags.SetNZ(data = ShiftLeft(data)); break;
            case Lsr: flags.SetNZ(data = ShiftRight(data)); break;
            case Rol: flags.SetNZ(data = RotateLeft(data)); break;
            case Ror: flags.SetNZ(data = RotateRight(data)); break;
            case Inc: flags.SetNZ(++data); break;
            case Dec: flags.SetNZ(--data); break;
            case Slo: flags.SetNZ(a |= data = ShiftLeft(data)); break;
            case Sre: flags.SetNZ(a ^= data = ShiftRight(data)); break;
            case Rla: flags.SetNZ(a &= data = RotateLeft(data)); break;
            case Rra:
                data = RotateRight(data);
                AddWithCarry();
                break;
            case Isb:
                data++;
                SubtractWithCarry();
                break;
            case Dcp:
                data--;
                Compare(a);
                break;
        }
    }
}
