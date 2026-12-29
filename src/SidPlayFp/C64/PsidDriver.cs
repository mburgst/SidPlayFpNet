// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 psiddrv.cpp, reloc65.cpp and SidTuneBase.cpp, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila, 2000-2001 Simon White,
// 2001 Dag Lem and 1989-1997 André Fachat.

using static System.Buffers.Binary.BinaryPrimitives;

namespace SidPlayFp.C64;

internal static partial class PsidDriver
{
    internal static ushort Install(SidTune tune, int song, bool zeroXY, byte video,
        Span<byte> ram, Span<byte> kernal, Span<byte> basic, out ushort length)
    {
        bool isBasic = tune.Compatibility == SidCompatibility.Basic;
        ushort address = FindPage(tune);
        Span<byte> driver = stackalloc byte[266]; // ten bytes of vectors plus one free page
        driver = driver[..Relocate(driver, address - 10)];
        length = (ushort)((driver.Length - 10 + 255) & 0xff00);

        ram[..0x3ff].Clear();
        bool realC64 = isBasic || tune.Compatibility == SidCompatibility.R64;
        if (realC64) CopyPowerOn(ram);
        ram[0x2a6] = video;
        driver[..2].CopyTo(kernal[0x1ffc..]);
        basic[0x7ae] = 0x4c; // JMP
        WriteUInt16LittleEndian(basic[0x7af..], isBasic ? (ushort)0xbf53 : (ushort)0xffe1);
        byte index = (byte)(song - 1);
        if (isBasic)
        {
            ReadOnlySpan<byte> run = [0xa9, index, 0x8d, 0x0c, 3, 0x20, 0x2c, 0xa8, 0x4c, 0xb1, 0xa7];
            run.CopyTo(basic[0x1f53..]);
        }
        else
        {
            driver.Slice(2, tune.IsRsid ? 2 : 6).CopyTo(ram[0x314..]);
            driver[8..10].CopyTo(ram[0x328..]);
        }

        Span<byte> parameters = ram[address..];
        driver[10..].CopyTo(parameters);
        parameters[0] = index;
        parameters[1] = tune.GetSongSpeed(song) == SidSpeed.Vbi ? (byte)0 : (byte)1;
        ushort init = isBasic ? (ushort)0xbf55 : tune.InitAddress;
        if (zeroXY && !isBasic)
        {
            ReadOnlySpan<byte> stub = [0xa2, 0, 0xa0, 0, 0x4c]; // LDX #0 / LDY #0 / JMP init
            stub.CopyTo(ram[0x2f0..]);
            WriteUInt16LittleEndian(ram[0x2f5..], init);
            init = 0x2f0;
        }
        WriteUInt16LittleEndian(parameters[2..], init);
        WriteUInt16LittleEndian(parameters[4..], tune.PlayAddress);
        parameters[6] = Map(realC64, tune.InitAddress);
        parameters[7] = Map(realC64, tune.PlayAddress);
        parameters[8] = video;
        parameters[9] = tune.Clock switch { SidClock.Pal => 1, SidClock.Ntsc => 0, _ => video };
        parameters[10] = realC64 ? (byte)0 : (byte)(1 << Mos6510.InterruptBit);
        tune.PlaceInMemory(ram);
        return address;
    }

    private static byte Map(bool realC64, ushort address) => (byte)(realC64 ? 0 : address switch
    {
        0 => 0, < 0xa000 => 0x37, < 0xd000 => 0x36, < 0xe000 => 0x34, _ => 0x35
    });

    private static ushort FindPage(SidTune tune)
    {
        if (tune.Compatibility == SidCompatibility.Basic) return 0x0400;
        if (tune.RelocStartPage == 0)
        {
            int first = tune.LoadAddress >> 8;
            int last = (tune.LoadAddress + tune.C64Data.Length - 1) >> 8;
            for (int page = 4; page < 0xd0; ++page)
                if ((page < first || page > last) && page is not (>= 0xa0 and <= 0xbf))
                    return (ushort)(page << 8);
        }
        else if (tune.RelocPages != 0 && tune.RelocStartPage != 0xff)
            return (ushort)(tune.RelocStartPage << 8);
        throw new InvalidDataException("ERROR: No space to install psid driver in C64 ram");
    }

    // Only the embedded driver's o65 text is loaded. It has no external symbols.
    private static int Relocate(Span<byte> text, int baseAddress)
    {
        ReadOnlySpan<byte> data = ObjectCode;
        if (!data[..5].SequenceEqual("\u0001\0o65"u8) ||
            (ReadUInt16LittleEndian(data[6..]) & 0x6000) != 0)
            throw new InvalidDataException("Unsupported o65 driver header.");
        int delta = baseAddress - ReadUInt16LittleEndian(data[8..]);
        int size = ReadUInt16LittleEndian(data[10..]);
        int pos = 26;
        while (data[pos] != 0) pos += data[pos];
        data.Slice(++pos, size).CopyTo(text);
        pos += size + ReadUInt16LittleEndian(data[14..]);
        if (ReadUInt16LittleEndian(data[pos..]) != 0)
            throw new InvalidDataException("Unexpected external driver symbols.");
        pos += 2;
        int offset = -1;
        while (data[pos] != 0)
        {
            int gap = data[pos++];
            if (gap == 255) { offset += 254; continue; }
            offset += gap;
            switch (data[pos++])
            {
                case 0x82:
                    int value = ReadUInt16LittleEndian(text[offset..]) + delta;
                    WriteUInt16LittleEndian(text[offset..], (ushort)value);
                    break;
                case 0x42:
                    text[offset] = (byte)(((text[offset] << 8) + data[pos++] + delta) >> 8);
                    break;
                case 0x22:
                    text[offset] += (byte)delta;
                    break;
                default:
                    throw new InvalidDataException("Unsupported driver relocation.");
            }
        }
        return size;
    }

    private static void CopyPowerOn(Span<byte> ram)
    {
        ReadOnlySpan<byte> data = PowerOn;
        int address = 0;
        for (int i = 0; i < data.Length;)
        {
            int skip = data[i++];
            address += skip & 0x7f;
            int code = skip < 128 ? 0 : data[i++];
            int count = 1 + (code & 0x7f);
            if (code >= 128)
                ram.Slice(address, count).Fill(data[i++]);
            else
            {
                data.Slice(i, count).CopyTo(ram[address..]);
                i += count;
            }
            address += count;
        }
    }
}
