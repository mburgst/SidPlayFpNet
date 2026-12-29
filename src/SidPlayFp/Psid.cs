// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libsidplayfp v3.3.0 src/sidtune/PSID.cpp.
// Copyright 2012-2015 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2026 LouD
// Copyright 2007-2010 Antti Lankila
// Copyright 2000-2001 Simon White
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Text;

namespace SidPlayFp;

/// <summary>PSID and RSID metadata, chip layouts and version 5 extensions.</summary>
internal static class Psid
{
    internal static (string Title, string Author, string Released) ReadMetadata(ReadOnlySpan<byte> area, int version)
    {
        // V5 permits three variable-length strings sharing all 96 bytes.
        // If that fails, fall back to the original three fixed-size fields.
        if (version == 5 && area.IndexOf((byte)0) is > 0 and var titleEnd)
        {
            ReadOnlySpan<byte> author = area[(titleEnd + 1)..].TrimStart((byte)0);
            int authorEnd = author.IndexOf((byte)0);
            if (authorEnd > 0)
            {
                ReadOnlySpan<byte> released = author[(authorEnd + 1)..].TrimStart((byte)0);
                if (!released.IsEmpty)
                    return (Text(area[..titleEnd]), Text(author[..authorEnd]), Text(released));
            }
        }
        return (Text(area[..32]), Text(area[32..64]), Text(area[64..]));

        static string Text(ReadOnlySpan<byte> bytes)
        {
            int end = bytes.IndexOf((byte)0);
            return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]);
        }
    }

    internal static int[] ReadLengths(ReadOnlySpan<byte> trailer, int songs)
    {
        var lengths = new int[songs];
        for (int i = 0; i < songs; ++i)
            lengths[i] = DecodeSongLength(trailer.Slice(i * 4, 4));
        return lengths;
    }

    private static int DecodeSongLength(ReadOnlySpan<byte> entry)
    {
        // BCD MM SS 0m mm. A bad entry leaves the other song lengths intact.
        foreach (byte value in entry)
        {
            if ((value >> 4) > 9 || (value & 15) > 9)
                return 0;
        }
        if (entry[1] > 0x59 || entry[2] > 9)
            return 0;
        return (Bcd(entry[0]) * 60 + Bcd(entry[1])) * 1000 + entry[2] * 100 + Bcd(entry[3]);

        static int Bcd(byte value) => (value >> 4) * 10 + (value & 15);
    }

    internal static SidChip[] ReadChips(ReadOnlySpan<byte> file, int version, int flags,
        SidPanLayout layout, SidPanMode mode, bool fmOpl)
    {
        SidModel model = (SidModel)((flags >> 4) & 3);
        if (version == 5)
            return GenerateChips(file[122], file[123], model, layout, mode, fmOpl);

        // An invalid second SID does not prevent a valid third SID.
        bool second = version >= 3 && ValidAddress(file[122]);
        bool third = version >= 4 && file[123] != file[122] && ValidAddress(file[123]);
        var chips = new SidChip[1 + (second ? 1 : 0) + (third ? 1 : 0)];
        chips[0] = new SidChip(0xd400, model, SidPan.Center);
        if (second)
            chips[1] = new SidChip(Address(file[122]), (SidModel)((flags >> 6) & 3), SidPan.Center);
        if (third)
            chips[^1] = new SidChip(Address(file[123]), (SidModel)((flags >> 8) & 3), SidPan.Center);
        return chips;
    }

    private static bool ValidAddress(byte value) =>
        (value & 1) == 0 && value is >= 0x42 and < 0x80 or >= 0xe0;

    private static ushort Address(byte value) => (ushort)(0xd000 | value << 4);

    private static SidChip[] GenerateChips(byte config, byte start, SidModel model,
        SidPanLayout layout, SidPanMode mode, bool fmOpl)
    {
        int count = Math.Max(1, config & 15);
        if (count == 1)
            return [new SidChip(0xd400, model, SidPan.Center)];

        (int first, int second) = (config >> 4) switch
        {
            0 => (0x20, 0x20),
            1 => (0x40, 0x40),
            2 => (0x80, 0x80),
            3 => (0x100, 0x100),
            4 => (0x20, 0x60),
            5 => (0x20, 0xe0),
            6 => (0x100, 0x300),
            _ => throw new InvalidDataException("Reserved SID address configuration.")
        };

        var chips = new SidChip[count];
        int address = 0xd400;
        bool hasStart = ValidAddress(start);
        int step = 0;
        for (int i = 0; i < count; ++i)
        {
            if (i == 1 && hasStart)
                address = Address(start);
            else if (i > 0)
            {
                // A custom starting address does not consume the first step.
                address += (step++ & 1) == 0 ? first : second;
                if (address is >= 0xd800 and < 0xde00)
                    address += 0x600;
            }
            if (address > 0xdfe0)
                throw new InvalidDataException("SID count exceeds the generated SID addresses.");
            if (fmOpl && address >= 0xdf00)
                throw new InvalidDataException("SID address overlaps the FM OPL range.");

            chips[i] = new SidChip((ushort)address, model, ComputePanning(layout, mode, count, i));
        }
        return chips;
    }

    private static SidPan ComputePanning(SidPanLayout layout, SidPanMode mode, int count, int index)
    {
        if (layout == SidPanLayout.Centered || count < 2)
            return SidPan.Center;

        int sides = count / 3;
        int centers = count - 2 * sides;
        switch (mode)
        {
            case SidPanMode.Direct:
            case SidPanMode.Reverse:
                // Reverse swaps the sides. In the center-first layout it also
                // moves all centered assignments to the end of the sequence.
                bool reverse = mode == SidPanMode.Reverse;
                if (layout == SidPanLayout.Lcr)
                {
                    if (index % 3 == 1)
                        return SidPan.Center;
                    index = index % 3 == 0 ? 0 : 1;
                }
                else if (layout == SidPanLayout.CenterFirst)
                {
                    if (reverse ? index >= 2 * sides : index < centers)
                        return SidPan.Center;
                    if (!reverse)
                        index -= centers;
                }
                return ((index & 1) == 0) != reverse ? SidPan.Left : SidPan.Right;

            case SidPanMode.Group:
                if (layout == SidPanLayout.Standard)
                    return index / (count == 2 ? 1 : 2) % 2 == 0 ? SidPan.Left : SidPan.Right;
                if (layout == SidPanLayout.Lcr)
                {
                    // Above nine chips, the first six form a separate group.
                    if (count > 9)
                    {
                        count = index < 6 ? 6 : count - 6;
                        if (index >= 6)
                            index -= 6;
                    }
                    return LeftCenterRight(index, count, (count + 1) / 3);
                }
                if (index < centers)
                    return SidPan.Center;
                index -= centers;
                if (sides == 1)
                    return index == 0 ? SidPan.Left : SidPan.Right;
                if ((sides & 1) != 0)
                {
                    // Start with two triples, then alternate pairs.
                    if (index < 6)
                        return index < 3 ? SidPan.Left : SidPan.Right;
                    index -= 6;
                }
                return index % 4 < 2 ? SidPan.Left : SidPan.Right;

            default: // Spread
                if (layout == SidPanLayout.Standard)
                    return index < (count + 1) / 2 ? SidPan.Left : SidPan.Right;
                if (layout == SidPanLayout.Lcr)
                    return LeftCenterRight(index, count, sides);
                return index < centers ? SidPan.Center : index < centers + sides ? SidPan.Left : SidPan.Right;
        }

        static SidPan LeftCenterRight(int index, int count, int sides) =>
            index < sides ? SidPan.Left : index < count - sides ? SidPan.Center : SidPan.Right;
    }
}
