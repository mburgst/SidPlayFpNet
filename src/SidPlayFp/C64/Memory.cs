// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 c64/mmu.cpp and c64/Banks, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila, 2000 Simon White
// and 2009-2014 VICE Project.

namespace SidPlayFp.C64;

internal sealed partial class C64Machine
{
    private readonly byte[] ram = new byte[65536], color = new byte[1024];
    private readonly byte[] kernal = new byte[8192], basic = new byte[8192], chargen = new byte[4096];
    private readonly byte[] basicTrap = new byte[3], basicSubtune = new byte[11];
    private readonly SidDevice?[] sidMap = new SidDevice?[128]; // 32-byte pages at $D000
    private byte direction, data = 0x3f, pins = 0x3f, portRead = 0x1f;
    private byte banks, latched;
    private long expires6, expires7;
    private uint seed = 3686734;

    internal void InitMemory(PlaybackOptions options)
    {
        direction = banks = latched = 0;
        pins = data = 0x3f;
        portRead = 0x1f;
        expires6 = expires7 = 0;
        Array.Clear(color);
        byte initial = 0;
        for (int bank = 0; bank < ram.Length; bank += 0x4000)
        {
            ram.AsSpan(bank, 0x4000).Fill(initial);
            initial ^= 0xff;
            for (int i = 2; i < 0x4000; i += 8)
                ram.AsSpan(bank + i, 4).Fill(initial);
        }

        SetKernal(options.KernalRom.Span);
        if (options.BasicRom.IsEmpty)
        {
            basicTrap.CopyTo(basic, 0x7ae);
            basicSubtune.CopyTo(basic, 0x1f53);
        }
        else SetBasic(options.BasicRom.Span);
        SetChargen(options.CharacterRom.Span);

        if (Chips.Length == 0) return;
        Array.Fill(sidMap, Chips[0], 0x400 / 32, 0x400 / 32);
        foreach (var chip in Chips)
            sidMap[(chip.Address & 0xfff) >> 5] = chip;
    }

    internal void SetKernal(ReadOnlySpan<byte> rom)
    {
        if (rom.IsEmpty) InitKernal();
        else rom.CopyTo(kernal);
    }

    // romBank::set(nullptr) leaves the bytes in place. BASIC also saves the
    // current two patches so that MMU reset can undo later driver changes.
    internal void SetBasic(ReadOnlySpan<byte> rom)
    {
        rom.CopyTo(basic);
        basic.AsSpan(0x7ae, 3).CopyTo(basicTrap);
        basic.AsSpan(0x1f53, 11).CopyTo(basicSubtune);
    }

    internal void SetChargen(ReadOnlySpan<byte> rom) => rom.CopyTo(chargen);

    // libsidplayfp's minimal interrupt and return stubs when no KERNAL is supplied.
    private void InitKernal()
    {
        Array.Fill(kernal, (byte)0xea);
        void Patch(int address, ReadOnlySpan<byte> bytes) => bytes.CopyTo(kernal.AsSpan(address - 0xe000));
        ReadOnlySpan<byte> save = [0x48, 0x8a, 0x48, 0x98, 0x48];
        ReadOnlySpan<byte> restore = [0x68, 0xa8, 0x68, 0xaa, 0x68, 0x40];
        Patch(0xea31, [0x4c, 0x7e, 0xea]);
        Patch(0xea7e, [0x0c, 0x0d, 0xdc]);
        Patch(0xea81, restore);
        Patch(0xfce2, [0x02]);
        Patch(0xfe43, [0x78, 0x6c, 0x18, 3]);
        Patch(0xfe47, save);
        Patch(0xfebc, restore);
        Patch(0xff48, save);
        Patch(0xff4d, [0x6c, 0x14, 3]);
        Patch(0xfffa, [0x43, 0xfe, 0xe2, 0xfc, 0x48, 0xff]);
        ReadOnlySpan<ushort> targets =
        [
            0xff5b, 0xfda3, 0xfd50, 0xfd15, 0xfd1a, 0xfe18, 0xedb9, 0xedc7, 0xfe25, 0xfe34,
            0xea87, 0xfe21, 0xee13, 0xeddd, 0xedef, 0xedfe, 0xed0c, 0xed09, 0xfe07, 0xfe00,
            0xfdf9, 0xf34a, 0xf291, 0xf20e, 0xf250, 0xf333, 0xf157, 0xf1ca, 0xf49e, 0xf5dd,
            0xf6e4, 0xf6dd, 0xf6ed, 0xf13e, 0xf32f, 0xf69b, 0xe505, 0xe50a, 0xe500
        ];
        for (int i = 0; i < targets.Length; i++)
            kernal[0x1f81 + i * 3] = kernal[targets[i] - 0xe000] = 0x60;
    }

    public byte Read(ushort address)
    {
        if (address < 2) return address == 0 ? direction : ReadPort();
        if (address < 0xa000) return ram[address];
        if (address >= 0xe000 && (banks & 2) != 0) return kernal[address & 0x1fff];
        if (address < 0xc000 && (banks & 3) == 3) return basic[address & 0x1fff];
        if ((address & 0xf000) == 0xd000 && (banks & 3) != 0)
            return (banks & 4) != 0 ? ReadIo(address) : chargen[address & 0xfff];
        return ram[address];
    }

    public void Write(ushort address, byte value)
    {
        if (address < 2)
        {
            WritePort(address, value);
            value = FloatingBus();
        }
        else if ((address & 0xf000) == 0xd000 && banks > 4)
        {
            WriteIo(address, value);
            return;
        }
        ram[address] = value;
    }

    private byte FloatingBus()
    {
        seed = unchecked(seed * 1664525u + 1013904223u);
        return (byte)seed;
    }

    private byte ReadPort()
    {
        long time = scheduler.GetTime(Phase.Phi2);
        if (time > expires6) latched &= 0xbf;
        if (time > expires7) latched &= 0x7f;
        return (byte)((portRead & (direction | 0x3f)) | (latched & ~direction));
    }

    private void WritePort(ushort address, byte value)
    {
        int mask = direction & 0xc0;
        if (address == 0) mask &= ~value;
        if (mask != 0)
        {
            long until = scheduler.GetTime(Phase.Phi2) + 350000;
            if ((mask & 0x40) != 0) expires6 = until;
            if ((mask & 0x80) != 0) expires7 = until;
            latched = (byte)((latched & ~mask) | ((address == 0 ? data : value) & mask));
        }
        ref byte register = ref (address == 0 ? ref direction : ref data);
        if (register == value) return;
        register = value;
        pins = (byte)((pins & ~direction) | (data & direction));
        portRead = (byte)((data | ~direction) & (pins | 0x17));
        if ((direction & 0x20) == 0) portRead &= 0xdf;
        banks = (byte)((data | ~direction) & 7);
    }

    private byte ReadIo(ushort address) => address switch
    {
        < 0xd400 => vic.Read((byte)(address & 63)),
        < 0xd800 when Chips.Length == 0 => 0xff,
        >= 0xd800 and < 0xdc00 => color[address & 1023],
        >= 0xdc00 and < 0xdd00 => cia1.Read((byte)(address & 15)),
        >= 0xdd00 and < 0xde00 => cia2.Read((byte)(address & 15)),
        >= 0xdf00 when Opl != null && sidMap[(address & 4095) >> 5] == null => Opl.Read(Time, address),
        _ => sidMap[(address & 4095) >> 5]?.Read(Time, (byte)(address & 31)) ?? FloatingBus()
    };

    private void WriteIo(ushort address, byte value)
    {
        switch (address)
        {
            case < 0xd400: vic.Write((byte)(address & 63), value); break;
            case >= 0xd800 and < 0xdc00: color[address & 1023] = (byte)(value & 15); break;
            // CIA1 records only direct writes to $DC04/$DC05 for the timer query.
            case >= 0xdc00 and < 0xdd00: cia1.Write((byte)address, value); break;
            case >= 0xdd00 and < 0xde00: cia2.Write((byte)address, value); break;
            case >= 0xdf00 when Opl != null && sidMap[(address & 4095) >> 5] == null:
                Opl.Write(Time, address, value);
                break;
            default: sidMap[(address & 4095) >> 5]?.Write(Time, (byte)(address & 31), value); break;
        }
    }
}
