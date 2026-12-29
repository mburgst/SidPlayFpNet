// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 reloc65.cpp, 2026-12-29.
// Copyright 2013-2016 Leandro Nini, 2001 Dag Lem and 1989-1997 André Fachat.

using static System.Buffers.Binary.BinaryPrimitives;

namespace SidPlayFp.C64;

/// <summary>Relocate a 16-bit o65 object in place, returning its text segment.
/// Only references to the text segment move, including those in data and exports.</summary>
internal static class Reloc65
{
    internal static Span<byte> Relocate(Span<byte> image, ushort address)
    {
        const int headerSize = 26;
        if (image.Length < headerSize || !image.StartsWith("\u0001\0o65"u8) ||
            (ReadUInt16LittleEndian(image[6..]) & 0x6000) != 0)
            throw new InvalidDataException("Unsupported o65 driver header.");

        int delta = address - ReadUInt16LittleEndian(image[8..]);
        var cursor = new Cursor(image[headerSize..]);
        int optionLength;
        while ((optionLength = cursor.Byte()) != 0)
            cursor.Take(optionLength - 1);
        Span<byte> text = cursor.Take(ReadUInt16LittleEndian(image[10..]));
        Span<byte> data = cursor.Take(ReadUInt16LittleEndian(image[14..]));

        // Keep reloc65::read_undef's exact scan (through the next nonzero
        // byte per entry). The stock driver has no unresolved references.
        for (int i = cursor.Word(); i > 0; --i)
            while (cursor.Byte() == 0) { }

        RelocateSegment(text, ref cursor, delta);
        RelocateSegment(data, ref cursor, delta);
        for (int i = cursor.Word(); i > 0; --i)
        {
            while (cursor.Byte() != 0) { }
            int segment = cursor.Byte();
            Span<byte> value = cursor.Take(2);
            if (segment == 2) AddWord(value, delta);
        }
        WriteUInt16LittleEndian(image[8..], address);
        return text;
    }

    private static void RelocateSegment(Span<byte> segment, ref Cursor cursor, int delta)
    {
        int offset = -1;
        int gap;
        while ((gap = cursor.Byte()) != 0)
        {
            offset += gap == 255 ? 254 : gap;
            if (offset >= segment.Length)
                throw new InvalidDataException("o65 relocation outside its segment.");
            if (gap == 255) continue;

            int entry = cursor.Byte();
            int target = entry & 7;
            int add = target == 2 ? delta : 0;
            switch (entry & 0xe0)
            {
                case 0x80:
                    if (offset + 1 >= segment.Length)
                        throw new InvalidDataException("Truncated o65 word relocation.");
                    AddWord(segment[offset..], add);
                    break;
                case 0x40:
                    // The saved low byte belongs to the relocation table itself.
                    Span<byte> low = cursor.Take(1);
                    int sum = (segment[offset] << 8) + low[0] + add;
                    segment[offset] = unchecked((byte)(sum >> 8));
                    low[0] = unchecked((byte)sum);
                    break;
                case 0x20:
                    segment[offset] = unchecked((byte)(segment[offset] + add));
                    break;
            }
            if (target == 0) cursor.Take(2); // external reference index
        }
    }

    private static void AddWord(Span<byte> value, int delta) =>
        WriteUInt16LittleEndian(value, unchecked((ushort)(ReadUInt16LittleEndian(value) + delta)));

    private ref struct Cursor(Span<byte> bytes)
    {
        private Span<byte> remaining = bytes;

        internal int Byte() => Take(1)[0];
        internal int Word() => ReadUInt16LittleEndian(Take(2));

        internal Span<byte> Take(int count)
        {
            if (count > remaining.Length)
                throw new InvalidDataException("Truncated o65 object.");
            Span<byte> part = remaining[..count];
            remaining = remaining[count..];
            return part;
        }
    }
}
