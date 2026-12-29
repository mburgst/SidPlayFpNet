// SPDX-License-Identifier: GPL-2.0-or-later
// Adapted from libsidplayfp src/sidtune/PSID.cpp
// Copyright 2000-2001 Simon White, 2007-2010 Antti Lankila,
// 2012-2015 Leandro Nini, 2026 LouD.
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SidPlayFp;

public sealed partial class SidTune
{
    // These are HVSC database identifiers. Their input layout and algorithm
    // are part of the file format and are not used to verify authenticity.
    /// <summary>Legacy Songlengths.txt key for PSID and RSID, otherwise null.
    /// All songs in these formats share a clock, so the selected song does not change the key.</summary>
    public string? CreateMd5(int song = 0)
    {
        if (FileType is not (SidFileType.Psid or SidFileType.Rsid)) return null;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hash.AppendData(C64Data.Span);
        Span<byte> suffix = stackalloc byte[6 + 256 + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(suffix, InitAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(suffix[2..], PlayAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(suffix[4..], (ushort)Songs);
        int n = 6;
        for (int i = 1; i <= Songs; i++) suffix[n++] = (byte)GetSongSpeed(i);
        // All songs share the header clock. With zero declared songs the
        // native speed/clock tables stay at their default values.
        if (Clock == SidClock.Ntsc) suffix[n++] = 2;
        hash.AppendData(suffix[..n]);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Whole-file Songlengths.md5 key (HVSC #68 onward) for PSID and RSID.</summary>
    public string? CreateMd5New() => FileType is SidFileType.Psid or SidFileType.Rsid
        ? Convert.ToHexStringLower(MD5.HashData(originalFile.Span))
        : null;
}
