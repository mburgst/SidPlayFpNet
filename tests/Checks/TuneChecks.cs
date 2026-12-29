// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2015 Leandro Nini
// Copyright (C) 2026 LouD
// 2026-12-29: Adapted cases from libsidplayfp 3.3.0 tests/TestPSID.cpp
// and tests/TestPSIDv5.cpp to C# with synthetic headers and boundary checks.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using SidPlayFp;

namespace Checks;

internal static class TuneChecks
{
    public static void Run()
    {
        HeadersAndBounds();
        RealC64AndRelocation();
        SongsAndMetadata();
        ChipAddresses();
        Panning();
        EmbeddedLengths();
    }

    // Two bytes of inert test data preceded by the little-endian load address.
    private static byte[] Header(int version = 5, bool rsid = false, ushort flags = 0,
        byte config = 0, byte start = 0, ushort songs = 1)
    {
        ushort size = version == 1 ? (ushort)118 : (ushort)124;
        var file = new byte[size + 4];
        (rsid ? "RSID"u8 : "PSID"u8).CopyTo(file);
        Word(file, 4, (ushort)version);
        Word(file, 6, size);
        Word(file, 14, songs);
        if (version >= 2)
        {
            Word(file, 118, flags);
            file[122] = config;
            file[123] = start;
        }
        file[size + 1] = 0x10;
        file[size + 2] = 0x02;
        file[size + 3] = 0x10;
        return file;
    }

    private static void Word(byte[] file, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(offset), value);

    private static void Check(bool valid, [CallerArgumentExpression(nameof(valid))] string? expression = null)
    {
        if (!valid)
            throw new InvalidOperationException($"SID loader check failed: {expression}");
    }

    private static void Reject(ReadOnlySpan<byte> file, [CallerLineNumber] int line = 0)
    {
        try { SidTune.Parse(file); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Expected rejection at TuneChecks.cs line {line}, length {file.Length}");
    }

    private static void HeadersAndBounds()
    {
        for (int version = 1; version <= 5; version++)
        {
            byte[] file = Header(version);
            for (int end = 0; end <= file.Length - 2; end++)
                Reject(file.AsSpan(0, end));
            Check(SidTune.Parse(file.AsSpan(0, file.Length - 1)).C64Data.Length == 1);
            SidTune tune = SidTune.Parse(file);
            Check(tune.Version == version && !tune.IsRsid && tune.FileLength == file.Length);
            Check(tune.Compatibility == (version == 1 ? SidCompatibility.Psid : SidCompatibility.C64));
            Check(tune.LoadAddress == 0x1000 && tune.InitAddress == 0x1000 && tune.FixLoad);
            Check(tune.DataOffset == file.Length - 2 && tune.HasPanning == (version == 5));
            file[^2] = 0xff;
            Check(tune.C64Data.Span.SequenceEqual(new byte[] { 0x02, 0x10 }));

            Word(file, 8, 0x2345);
            Word(file, 10, 0x2346);
            Word(file, 12, 0xffff);
            tune = SidTune.Parse(file);
            Check(tune.LoadAddress == 0x2345 && tune.InitAddress == 0x2346 && tune.PlayAddress == 0);
            Check(!tune.FixLoad && tune.C64Data.Length == 4);
            Word(file, 6, 12);
            Reject(file);
            Word(file, 6, 0xffff);
            Reject(file);
        }

        byte[] bad = Header();
        bad[0] = 0;
        Reject(bad);
        Reject(Header(0));
        Reject(Header(6));
        Reject(Header(1, rsid: true));
        Reject(Header(6, rsid: true));
        Reject(Header(flags: 1)); // Embedded MUS is unsupported in the reference implementation.
        Reject([.. Header(4), .. new byte[65535]]);
        Reject([.. Header(), .. new byte[65535]]); // Inside the v5 file limit, beyond C64 memory.
    }

    private static void RealC64AndRelocation()
    {
        for (int version = 2; version <= 5; version++)
        {
            SidTune tune = SidTune.Parse(Header(version, rsid: true));
            Check(tune.IsRsid && tune.Compatibility == SidCompatibility.R64);
            Check(tune.GetSongSpeed(1) == SidSpeed.Cia1A);
            foreach (int offset in new[] { 8, 12, 18, 21 })
            {
                byte[] reserved = Header(version, rsid: true);
                reserved[offset] = 1;
                Reject(reserved);
            }
        }

        byte[] basic = Header(rsid: true, flags: 2);
        Check(SidTune.Parse(basic) is { Compatibility: SidCompatibility.Basic, InitAddress: 0 });
        Word(basic, 10, 0x1000);
        Reject(basic);
        byte[] real = Header(rsid: true);
        Word(real, 10, 0x0fff);
        Reject(real);
        Word(real, 10, 0x1002);
        Reject(real);
        Word(real, 10, 0);
        foreach (ushort address in new ushort[] { 0x07e7, 0xa000, 0xb000, 0xd000, 0xe000, 0xf000 })
        {
            BinaryPrimitives.WriteUInt16LittleEndian(real.AsSpan(124), address);
            Reject(real);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(real.AsSpan(124), 0x07e8);
        Check(SidTune.Parse(real).InitAddress == 0x07e8);
        real = Header(rsid: true); // Relocation page $10 overlaps this payload.
        foreach (ushort pages in new ushort[] { 0x0301, 0x0f02, 0x1001, 0x9f02, 0xb001, 0xcf02, 0xc050 })
        {
            Word(real, 120, pages);
            Reject(real);
        }
        Word(real, 120, 0xc010);
        Check(SidTune.Parse(real) is { RelocStartPage: 0xc0, RelocPages: 16 });
        Word(real, 120, 0xff01);
        Check(SidTune.Parse(real) is { RelocStartPage: 0xff, RelocPages: 0 });
        Word(real, 120, 0x1000);
        Check(SidTune.Parse(real).RelocStartPage == 0);
    }

    private static void SongsAndMetadata()
    {
        byte[] file = Header(2, flags: 4, songs: 300);
        Word(file, 16, 2);
        file[18] = 0x80;
        file[21] = 2;
        SidTune tune = SidTune.Parse(file);
        Check(tune is { Songs: 256, StartSong: 2, Clock: SidClock.Pal });
        Check(tune.GetSongSpeed(1) == SidSpeed.Vbi && tune.GetSongSpeed(2) == SidSpeed.Cia1A);
        Check(tune.GetSongSpeed(32) == SidSpeed.Cia1A && tune.GetSongSpeed(33) == SidSpeed.Cia1A);
        Check(tune.GetSongSpeed(0) == SidSpeed.Cia1A && tune.GetSongSpeed(257) == SidSpeed.Cia1A);
        Word(file, 118, 10);
        tune = SidTune.Parse(file);
        Check(tune is { Clock: SidClock.Ntsc, Compatibility: SidCompatibility.Psid });
        Check(tune.GetSongSpeed(33) == SidSpeed.Vbi && tune.GetSongSpeed(34) == SidSpeed.Cia1A);
        Word(file, 14, 0);
        Check(SidTune.Parse(file) is { Songs: 1, StartSong: 1 });

        // Full-width fixed fields, variable-length v5 fields, padding and fallback.
        file = Header(4);
        file.AsSpan(22, 32).Fill((byte)'T');
        file[54] = 0xe4;
        Check(SidTune.Parse(file) is { Title.Length: 32, Author: "ä", Released: "" });
        file = Header();
        file.AsSpan(22, 40).Fill((byte)'T');
        "Author"u8.CopyTo(file.AsSpan(64));
        file.AsSpan(72, 46).Fill((byte)'R');
        Check(SidTune.Parse(file) is { Title.Length: 40, Author: "Author", Released.Length: 46 });
        file = Header();
        "Author"u8.CopyTo(file.AsSpan(54));
        "2026"u8.CopyTo(file.AsSpan(86));
        Check(SidTune.Parse(file) is { Title: "", Author: "Author", Released: "2026" });
    }

    private static void ChipAddresses()
    {
        SidTune v4 = SidTune.Parse(Header(4, flags: 0x0f90, config: 0x42, start: 0xe0));
        Check(!v4.HasPanning && !v4.FmOpl && v4.Chips.Count == 3);
        Check(v4.Chips[0].Model == SidModel.Mos6581 && v4.Chips[1].Model == SidModel.Mos8580);
        Check(v4.Chips[2] is { Model: SidModel.Any, Address: 0xde00 });
        Check(SidTune.Parse(Header(4, config: 0x42, start: 0x42)).Chips.Count == 2);
        Check(SidTune.Parse(Header(3, config: 0x42, start: 0x44)).Chips.Count == 2);
        foreach (byte value in new byte[] { 0x40, 0x43, 0x80, 0xde, 0xe1, 0xff })
        {
            Check(SidTune.Parse(Header(3, config: value)).Chips.Count == 1);
            Check(SidTune.Parse(Header(config: 2, start: value)).Chips[1].Address == 0xd420);
        }

        ReadOnlySpan<int> limits = [15, 15, 12, 6, 15, 12, 4];
        for (int mode = 0; mode < limits.Length; mode++)
        {
            byte config = (byte)((mode << 4) | limits[mode]);
            SidTune tune = SidTune.Parse(Header(flags: 0x20, config: config));
            Check(tune.Chips.Count == limits[mode] && tune.Chips.All(c => c.Model == SidModel.Mos8580));
            if (limits[mode] < 15)
                Reject(Header(config: (byte)(config + 1)));
        }
        Check(SidTune.Parse(Header(config: 0x23, start: 0x7e)).Chips[2].Address == 0xde60);
        Check(SidTune.Parse(Header(config: 0x45, start: 0x60)).Chips.Select(c => (int)c.Address)
            .SequenceEqual([0xd400, 0xd600, 0xd620, 0xd680, 0xd6a0]));
        Check(SidTune.Parse(Header(config: 0xf0)).Chips.Count == 1);
        Reject(Header(config: 0x72));
        Reject(Header(config: 3, start: 0xfe));
        Check(SidTune.Parse(Header(flags: 0x800, config: 0x35)).FmOpl);
        Reject(Header(flags: 0x800, config: 0x36));
        Reject(Header(flags: 0x800, config: 2, start: 0xf0));
    }

    private static void Panning()
    {
        (int Layout, int Mode, string Pattern)[] vectors =
        [
            (0, 0, "C"), (0, 0, "LRL"), (1, 0, "LCRL"), (2, 0, "CCCLRLR"), (3, 0, "CCCCC"),
            (0, 1, "RLR"), (1, 1, "RCLRC"), (2, 1, "RLRLCC"), (3, 1, "CCCC"),
            (0, 2, "LR"), (0, 2, "LLRRL"), (1, 2, "LLCCRRLCCR"), (2, 2, "CLR"),
            (2, 2, "CCCCLLRRLLRR"), (2, 2, "CCCCCLLLRRRLLRR"), (3, 2, "CCC"),
            (0, 3, "LLLRR"), (1, 3, "CC"), (1, 3, "LLCCRR"), (2, 3, "CCCCLLLLRRRR"), (3, 3, "CCCC")
        ];
        foreach (var (layout, mode, pattern) in vectors)
        {
            ushort flags = (ushort)((layout << 6) | (mode << 8));
            SidTune tune = SidTune.Parse(Header(flags: flags, config: (byte)pattern.Length));
            Check((int)tune.PanLayout == layout && (int)tune.PanMode == mode);
            string actual = string.Concat(tune.Chips.Select(c => c.Pan switch
            {
                SidPan.Center => 'C', SidPan.Left => 'L', SidPan.Right => 'R', _ => '?'
            }));
            if (actual != pattern)
                throw new InvalidOperationException($"Panning layout {layout}, mode {mode}: {actual} != {pattern}");
        }
    }

    private static void EmbeddedLengths()
    {
        byte[] file =
        [
            .. Header(flags: 0x400, songs: 5),
            0x01, 0x02, 0x03, 0x45, 0x99, 0x59, 0x09, 0x99,
            0x01, 0x60, 0, 0, 0x01, 0, 0x10, 0, 0x01, 0, 0, 0x0a
        ];
        SidTune tune = SidTune.Parse(file);
        Check(tune.GetSongLength(1) == 62_345 && tune.GetSongLength(2) == 5_999_999);
        foreach (int song in new[] { 0, 3, 4, 5, 6 })
            Check(tune.GetSongLength(song) == 0);
        Check(tune.C64Data.Length == 2 && tune.FileLength == file.Length);
        Word(file, 118, 0);
        Check(SidTune.Parse(file).C64Data.Length == 22);
        Reject(Header(flags: 0x400, songs: 2));
        Reject(Header(flags: 0x400)); // Table alone leaves no load address or data.
        byte[] max = [.. Header(flags: 0x400, songs: 256), .. new byte[65534 + 1024]];
        max[^1] = 0x42;
        tune = SidTune.Parse(max);
        Check(tune.C64Data.Length == 65536 && tune.GetSongLength(256) == 42);
        Reject([.. max, 0]);
    }
}
