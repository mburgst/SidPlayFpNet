// SPDX-License-Identifier: GPL-2.0-or-later
// Adapted from libsidplayfp 3.3.0 src/sidtune/{SidTuneBase,prg,p00}.cpp
// and src/sidplayfp/SidTune.cpp. Copyright 2011-2021 Leandro Nini,
// 2007-2010 Antti Lankila and 2000-2001 Simon White.
// Path handling based on SidTuneTools.cpp, copyright Michael Schwendt.
using static System.Buffers.Binary.BinaryPrimitives;

namespace SidPlayFp;

public sealed partial class SidTune
{
    private static readonly string[] DefaultExtensions =
        [".sid", ".SID", ".c64", ".prg", ".p00", ".C64", ".PRG", ".P00", ".str", ".STR", ".mus", ".MUS"];

    public string DirectoryPath { get; private set; } = string.Empty;
    public string DataFileName { get; private set; } = "-";
    public string? InfoFileName { get; private set; } = "-";

    private static bool HasSidHeader(ReadOnlySpan<byte> file) =>
        file.StartsWith("PSID"u8) || file.StartsWith("RSID"u8);

    /// <summary>Parse one named file without any file system access or companion search.</summary>
    public static SidTune Parse(ReadOnlySpan<byte> file, string fileName, bool separatorIsSlash = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        // Named files can have padding before the payload or additional v5
        // trailer entries. The shorter getFromBuffer cap is for memory reads.
        if (HasSidHeader(file)) return new SidTune(file).Named(fileName, null, separatorIsSlash);
        if (IsMus(file)) return ParseMus(file).Named(fileName, null, separatorIsSlash);

        int dot = fileName.LastIndexOf('.');
        if (dot >= 0 && fileName.Length - dot == 4)
        {
            ReadOnlySpan<char> ext = fileName.AsSpan(dot + 1);
            if (ext.Equals("prg", StringComparison.OrdinalIgnoreCase) || ext.Equals("c64", StringComparison.OrdinalIgnoreCase))
                return ParsePrg(file).Named(fileName, null, separatorIsSlash);
            if (char.IsAsciiDigit(ext[1]) && char.IsAsciiDigit(ext[2]) && file.StartsWith("C64File\0"u8))
            {
                char kind = char.ToUpperInvariant(ext[0]);
                if (kind == 'P') return ParseP00(file).Named(fileName, null, separatorIsSlash);
                if (kind is 'D' or 'S' or 'U' or 'R') throw new InvalidDataException("Not a PRG inside X00");
            }
        }
        throw new InvalidDataException(UnknownFormat);
    }

    /// <summary>Load a file, or read standard input for "-". A custom loader may return
    /// null for missing files. Companion extensions include their leading period.</summary>
    public static SidTune Load(string path, Func<string, byte[]?>? loader = null,
        IEnumerable<string>? fileNameExtensions = null, bool separatorIsSlash = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path == "-" && loader is null) return Parse(ReadBounded(Console.OpenStandardInput(), MaxFileLength + MaxSongs * 4));
        loader ??= ReadFile;
        byte[] file = loader(path) ?? throw new FileNotFoundException("Tune not found.", path);
        if (HasSidHeader(file) || !IsMus(file)) return Parse(file, path, separatorIsSlash);

        // Start from either part. libsidplayfp tries companions in order
        // and keeps the original mono image when none of them work.
        int dot = path.LastIndexOf('.');
        string stem = dot >= NameStart(path, separatorIsSlash) ? path[..dot] : path;
        foreach (string extension in fileNameExtensions ?? DefaultExtensions)
        {
            string candidate = stem + extension;
            if (candidate.Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                byte[]? other = loader(candidate);
                if (other is null || !IsMus(other)) continue;
                return extension.Equals(".mus", StringComparison.OrdinalIgnoreCase)
                    ? ParseMus(other, file).Named(candidate, path, separatorIsSlash)
                    : ParseMus(file, other).Named(path, candidate, separatorIsSlash);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Optional companion cannot be read or does not fit.
            }
        }
        return ParseMus(file).Named(path, null, separatorIsSlash);
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        // Maximum representable header offset, load address, C64 data and v5 trailer.
        if (stream.Length == 0) throw new InvalidDataException(Empty);
        return ReadBounded(stream, ushort.MaxValue + 2 + MaxMemory + ushort.MaxValue * 4);
    }

    private static byte[] ReadBounded(Stream stream, int limit)
    {
        long size = stream.CanSeek ? stream.Length : limit;
        if (size > limit) throw new InvalidDataException(TooLong);
        byte[] data = new byte[(int)size];
        int n = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        if (stream.ReadByte() != -1) throw new InvalidDataException(TooLong);
        return n == data.Length ? data : data[..n];
    }

    private static int NameStart(string path, bool slashOnly) =>
        (slashOnly ? path.LastIndexOf('/') : path.AsSpan().LastIndexOfAny('/', '\\', ':')) + 1;

    private SidTune Named(string data, string? info, bool slashOnly)
    {
        int start = NameStart(data, slashOnly);
        DirectoryPath = data[..start];
        DataFileName = data[start..];
        InfoFileName = info is null ? null : info[NameStart(info, slashOnly)..];
        return this;
    }

    /// <summary>Load a raw C64 program including its little-endian load address.</summary>
    public static SidTune ParsePrg(ReadOnlySpan<byte> file) => new(file, SidFileType.Prg);

    /// <summary>Load a PC64 program container including its C64File header.</summary>
    public static SidTune ParseP00(ReadOnlySpan<byte> file) => new(file, SidFileType.P00);

    private SidTune(ReadOnlySpan<byte> file, SidFileType type)
    {
        int header = type == SidFileType.P00 ? 26 : 0;
        if (file.Length < header + 2) throw new InvalidDataException(Truncated);
        if (file.Length == header + 2) throw new InvalidDataException(Empty);
        if (file.Length - header - 2 > MaxMemory) throw new InvalidDataException(DataTooLong);
        if (type == SidFileType.P00)
        {
            if (!file.StartsWith("C64File\0"u8)) throw new InvalidDataException("Invalid PC64 program header.");
            Title = Petscii.Decode(file.Slice(8, 17));
            InfoStrings = Array.AsReadOnly(new[] { Title });
        }

        FileType = type;
        Format = "Tape image file (PRG)";
        Songs = StartSong = 1;
        Compatibility = SidCompatibility.Basic;
        speed = uint.MaxValue;
        Chips = Array.AsReadOnly(new[] { new SidChip(0xd400, SidModel.Unknown, SidPan.Center) });
        FileLength = file.Length;
        LoadAddress = ReadUInt16LittleEndian(file[header..]);
        DataOffset = header + 2;
        originalFile = file.ToArray();
        C64Data = originalFile[DataOffset..];
        FixLoad = C64Data.Length >= 2 && ReadUInt16LittleEndian(C64Data.Span) == LoadAddress + 2;
    }

    /// <summary>Set BASIC pointers, copy the payload and install any required MUS players.</summary>
    public void PlaceInMemory(Span<byte> ram)
    {
        if (ram.Length < MaxMemory) throw new ArgumentException("Expected 64 KiB of C64 memory.", nameof(ram));
        if (FileType is SidFileType.Mus or SidFileType.MusStr && musPlayers == null)
            throw new InvalidOperationException("MUS playback requires local 6510 programs. Use SidTune.WithMusPlayers.");
        if (LoadAddress + C64Data.Length > MaxMemory)
            throw new InvalidDataException("The program extends beyond C64 memory.");
        ushort end = (ushort)(LoadAddress + C64Data.Length);
        WriteUInt16LittleEndian(ram[0x2d..], end);
        WriteUInt16LittleEndian(ram[0x2f..], end);
        WriteUInt16LittleEndian(ram[0x31..], end);
        WriteUInt16LittleEndian(ram[0xac..], LoadAddress);
        WriteUInt16LittleEndian(ram[0xae..], end);
        C64Data.Span.CopyTo(ram[LoadAddress..]);
        InstallMusPlayer(ram);
    }
}
