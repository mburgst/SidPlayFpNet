// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 SidTuneBase.cpp, CHR_tab and petsciiToAscii.
// Copyright 2011-2021 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.

namespace SidPlayFp;

// Sidplayer and PC64 use the lossy conversion in SidTuneBase, including
// graphics characters, the cursor-left control and a 32-character display limit.
internal static class Petscii
{
    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> graphics =
        [
            0x2d,0x23,0x7c,0x2d,0x2d,0x2d,0x2d,0x7c,0x7c,0x5c,0x5c,0x2f,0x5c,0x5c,0x2f,0x2f,
            0x5c,0x23,0x5f,0x23,0x7c,0x2f,0x58,0x4f,0x23,0x7c,0x23,0x2b,0x7c,0x7c,0x26,0x5c,
            0x20,0x7c,0x23,0x2d,0x2d,0x7c,0x23,0x7c,0x23,0x2f,0x7c,0x7c,0x2f,0x5c,0x5c,0x2d,
            0x2f,0x2d,0x2d,0x7c,0x7c,0x7c,0x7c,0x2d,0x2d,0x2d,0x2f,0x5c,0x5c,0x2f,0x2f,0x23
        ];
        Span<char> line = stackalloc char[32];
        int count = 0;
        foreach (byte value in bytes)
        {
            if (value is 0 or 13) break;
            if (value == 0x9d && count != 0) { count--; continue; }
            if (count == line.Length || value is < 32 or 0x22 or >= 0x80 and < 0xa0) continue;
            line[count++] = value switch
            {
                0x5c => '$',
                0x5e or 0x5f => ' ',
                < 0x60 => (char)value,
                < 0x80 or >= 0xc0 and < 0xe0 => (char)graphics[value & 31],
                _ => (char)graphics[32 + (value & 31)]
            };
        }
        return new string(line[..count]);
    }
}
