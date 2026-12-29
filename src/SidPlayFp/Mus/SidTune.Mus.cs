// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000-2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/sidtune/MUS.h and MUS.cpp.
// The two guest programs are provided by the caller.

using System.Buffers.Binary;

namespace SidPlayFp;

public sealed partial class SidTune
{
    private const ushort MusLoadAddress = 0x0900;
    private readonly int firstMusLength;
    private MusPlayerImages? musPlayers;

    /// <summary>Return a copy configured for playback using the supplied guest programs.</summary>
    public SidTune WithMusPlayers(MusPlayerImages players)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (FileType is not (SidFileType.Mus or SidFileType.MusStr))
            throw new InvalidOperationException("This tune is not a MUS or MUS/STR file.");
        var copy = (SidTune)MemberwiseClone();
        copy.musPlayers = players;
        return copy;
    }

    /// <summary>
    /// Parse a Compute's Gazette Sidplayer file, an already concatenated MUS+STR
    /// image, or two separate parts in MUS, STR order. Credits appear in Comments.
    /// </summary>
    public static SidTune ParseMus(ReadOnlySpan<byte> mus, ReadOnlySpan<byte> str = default)
    {
        if (!DetectMus(mus, out int end))
            throw new InvalidDataException("Invalid MUS voice lengths or end markers.");
        return new SidTune(mus, str, end);
    }

    internal static bool IsMus(ReadOnlySpan<byte> file) => DetectMus(file, out _);

    private static bool DetectMus(ReadOnlySpan<byte> file, out int end)
    {
        end = 0;
        if (file.Length < 8)
            return false;

        // Two load-address bytes precede the three little-endian lengths.
        // Each stream ends in a big-endian $014f halt command.
        int first = 8 + BinaryPrimitives.ReadUInt16LittleEndian(file[2..]);
        int second = first + BinaryPrimitives.ReadUInt16LittleEndian(file[4..]);
        end = second + BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        return end <= file.Length
            && BinaryPrimitives.ReadUInt16BigEndian(file[(first - 2)..]) == 0x014f
            && BinaryPrimitives.ReadUInt16BigEndian(file[(second - 2)..]) == 0x014f
            && BinaryPrimitives.ReadUInt16BigEndian(file[(end - 2)..]) == 0x014f;
    }

    private SidTune(ReadOnlySpan<byte> mus, ReadOnlySpan<byte> str, int end)
    {
        // Preserve the allowance for both load-address words in MUS::mergeParts.
        const int freeSpace = 0xe000 - MusLoadAddress;
        if ((long)mus.Length + str.Length - 4 > freeSpace)
            throw new InvalidDataException("Combined MUS and STR data exceed the player memory limit.");

        var comments = new List<string>();
        int next = ReadMusComments(mus, end, comments);
        firstMusLength = mus.Length;
        bool stereo = !str.IsEmpty;
        if (stereo)
        {
            if (!DetectMus(str, out int separateEnd))
                throw new InvalidDataException("Invalid STR voice lengths or end markers.");
            ReadMusComments(str, separateEnd, comments);
        }
        else if (DetectMus(mus[next..], out int secondEnd))
        {
            // The input contains both images. Keep the second image's load word.
            firstMusLength = next;
            stereo = true;
            ReadMusComments(mus[next..], secondEnd, comments);
        }

        // Empty lines between the two credit blocks are significant.
        while (comments.Count != 0 && comments[^1].Length == 0)
            comments.RemoveAt(comments.Count - 1);
        Comments = comments.AsReadOnly();

        FileType = stereo ? SidFileType.MusStr : SidFileType.Mus;
        Format = stereo ? "C64 Stereo Sidplayer format (MUS+STR)" : "C64 Sidplayer format (MUS)";
        Compatibility = SidCompatibility.C64;
        Clock = SidClock.Any;
        Songs = StartSong = 1;
        speed = 1; // CIA 1A
        LoadAddress = MusLoadAddress;
        InitAddress = stereo ? (ushort)0xfc90 : (ushort)0xec60;
        PlayAddress = stereo ? (ushort)0xfc96 : (ushort)0xec80;
        var firstChip = new SidChip(0xd400, SidModel.Unknown, SidPan.Center);
        Chips = Array.AsReadOnly<SidChip>(stereo
            ? [firstChip, new SidChip(0xd500, SidModel.Unknown, SidPan.Center)]
            : [firstChip]);

        // The guest players skip the two-byte prefixes themselves.
        FileLength = mus.Length + str.Length;
        DataOffset = 0;
        FixLoad = BinaryPrimitives.ReadUInt16LittleEndian(mus) == LoadAddress + 2;
        byte[] image = new byte[FileLength];
        mus.CopyTo(image);
        str.CopyTo(image.AsSpan(mus.Length));
        originalFile = image;
        C64Data = originalFile;
    }

    private static int ReadMusComments(ReadOnlySpan<byte> file, int end, List<string> comments)
    {
        // SmartPtr::operator+= leaves the cursor at the start if the requested
        // offset is exactly at EOF. Reproduce that edge case without reading past EOF.
        int cursor = end < file.Length ? end : 0;
        while (cursor < file.Length && file[cursor] != 0)
        {
            int start = cursor;
            while (cursor < file.Length && file[cursor] is not (0 or 0x0d))
                cursor++;
            comments.Add(Petscii.Decode(file[start..cursor]));
            if (cursor < file.Length)
                cursor++; // petsciiToAscii consumes the line terminator
        }
        return cursor < file.Length ? cursor + 1 : cursor;
    }

    /// <summary>Install the original 6510 players after placing the payload in C64 RAM.</summary>
    internal void InstallMusPlayer(Span<byte> ram)
    {
        if (FileType is not (SidFileType.Mus or SidFileType.MusStr))
            return;
        if (ram.Length < 65536)
            throw new ArgumentException("Expected 64 KiB of C64 memory.", nameof(ram));
        InstallPlayer(ram, musPlayers!.Player1, MusLoadAddress + 2);
        if (FileType == SidFileType.MusStr)
            InstallPlayer(ram, musPlayers.Player2, MusLoadAddress + firstMusLength + 2);
    }

    private static void InstallPlayer(Span<byte> ram, ReadOnlySpan<byte> image, int pointer)
    {
        int destination = BinaryPrimitives.ReadUInt16LittleEndian(image);
        Span<byte> code = ram.Slice(destination, image.Length - 2);
        image[2..].CopyTo(code);

        // Disable twelve redundant SID reads, then patch the immediate LDX/LDY
        // operands with the address of the first voice-length word.
        const int readOffset = 0x424 - 27 - 2;
        code.Slice(readOffset, 12).Fill(0xea);
        code[0xc6e] = (byte)pointer;
        code[0xc70] = (byte)(pointer >> 8);
    }
}
